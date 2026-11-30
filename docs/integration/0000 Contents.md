# The GridSim Core + ASP.NET Core integration guide

GridSim.Core is the whole GridSim engine in one .NET 10 assembly with no package dependencies: power flow, OPF,
contingency, short circuit, protection, dynamics, harmonics, estimation and the evidence that makes every answer
reproducible to the bit. This guide shows a .NET developer how to put that engine behind an ASP.NET Core service, and how
to drive GridSim from outside the process when the caller is not .NET or wants a process boundary. Every listing comes
from a real application in the repository, [`samples/AspNetCore`](../../samples/AspNetCore/README.md), which builds with
no warnings and has its own tests; every answer shown is a real answer of that application. Where GridSim's evidence comes
from and where it stops is on one page, [How GridSim is verified](../validation/how-gridsim-is-verified.md).

Two integration paths run through the guide, side by side:

- **In process.** Reference GridSim.Core and call it. Parts I to IV.
- **Out of process.** Start `gridsim rpc` and speak its line protocol over a socket or a pipe, or stream a simulation
  from the GridSim web host's WebSocket. Part V.

Both give the same bits: chapter 22 proves it with a test that solves the same cases both ways and compares the result
hashes.

## I. Starting

| Ch | Chapter | What it covers |
|---|---|---|
| 1 | [Introduction](<0001 Introduction.md>) | What GridSim.Core is, what embedding gives you, the two paths, and when to use the built-in web host or the CLI instead. |
| 2 | [Getting started](<0002 Getting started.md>) | A minimal API that solves case9 and returns JSON, then the full sample running in minutes. |
| 3 | [Runtimes, packages and licences](<0003 Runtimes, packages and licences.md>) | Supported runtimes, how to reference the library (project, package, binary), verifying downloads, which licence covers embedding. |

## II. The library

| Ch | Chapter | What it covers |
|---|---|---|
| 4 | [The object model](<0004 The object model.md>) | Cases, studies, options, results and the evidence types an integrator uses, with their thread-safety and mutability. |
| 5 | [The error contract](<0005 The error contract.md>) | What returns a status and what throws, the exception types, non-convergence, refusals, cancellation. |
| 6 | [Dependency injection and lifetimes](<0006 Dependency injection and lifetimes.md>) | Singletons, per-solve objects, caching cases, configuration with IOptions. |

## III. Serving requests

| Ch | Chapter | What it covers |
|---|---|---|
| 7 | [Requests, JSON and problem details](<0007 Requests, JSON and problem details.md>) | Minimal APIs and controllers, binding and validation, numbers that keep their bits, the error contract as RFC 9457 problems. |
| 8 | [Long-running studies](<0008 Long-running studies.md>) | Background services, Channels, cancellation and deadlines, Server-Sent Events progress, concurrency and cores. |
| 9 | [Uploads and imports](<0009 Uploads and imports.md>) | Accepting MATPOWER, PSS/E RAW and CGMES files safely: size limits, parse deadlines, validation, storage. |
| 10 | [Determinism in a web host](<0010 Determinism in a web host.md>) | The same answer on every server: runtimes, architectures, CPU tiers, containers and the environment variables. |
| 11 | [Provenance and reproducing a result](<0011 Provenance and reproducing a result.md>) | Build identity, case and result hashes, the evidence block, a hash-chained log, and re-running a request later. |

## IV. Running it

| Ch | Chapter | What it covers |
|---|---|---|
| 12 | [Performance and memory](<0012 Performance and memory.md>) | Measured solve times and allocation per case on a named machine, the thread pool, server and workstation GC, large cases. |
| 13 | [Security](<0013 Security.md>) | Authentication, tenants, rate limits, untrusted input, paths, secrets and the licence gate. |
| 14 | [Testing](<0014 Testing.md>) | WebApplicationFactory, golden result hashes, the CPU-tier legs, cross-path and cross-language tests. |
| 15 | [Deployment](<0015 Deployment.md>) | Kestrel, IIS, Linux, the sample's Dockerfile, health checks, logging and metrics. |

## V. Out of process

| Ch | Chapter | What it covers |
|---|---|---|
| 16 | [Out of process - the two socket interfaces](<0016 Out of process - the two socket interfaces.md>) | `gridsim rpc` over a socket or a pipe, and the web host's `/ws/sim` WebSocket: what each is for, connecting, authentication. |
| 17 | [The rpc protocol reference](<0017 The rpc protocol reference.md>) | Framing, every operation, the response envelope, errors, limits, versions. |
| 18 | [Driving studies and streaming](<0018 Driving studies and streaming.md>) | Running any study through `run-verb` and `study`, the object model at level 2, and streaming frames from `/ws/sim`. |
| 19 | [A broker in ASP.NET Core](<0019 A broker in ASP.NET Core.md>) | A hosted service that owns an rpc host and serves its answers over HTTP. |
| 20 | [Clients in other languages and older stacks](<0020 Clients in other languages and older stacks.md>) | A tested Python client, and integrating from .NET Framework or any stack that can open a socket or a pipe. |
| 21 | [How the MCP server uses GridSim](<0021 How the MCP server uses GridSim.md>) | The GridSim plugin for AI tools: the rpc session it holds, its record and hashes. |
| 22 | [Choosing in-process or out of process](<0022 Choosing in-process or out of process.md>) | Latency, isolation, languages, scaling and the proof that both paths give the same bits. |

## VI. Change and extension

| Ch | Chapter | What it covers |
|---|---|---|
| 23 | [Versioning and breaking changes](<0023 Versioning and breaking changes.md>) | Version numbers, release candidates, what a BREAKING CHANGE covers, and checking stored results against a new build. |
| 24 | [Extending the core](<0024 Extending the core.md>) | Adding numerics without losing determinism: DetMath, no fused multiply-add, the IL guard, user models and plug-ins pinned by hash. |
| 25 | [The GPU assembly](<0025 The GPU assembly.md>) | What GridSim.Gpu adds, how to reference it, and how its results relate to the CPU contract. |

## VII. Reference

| Ch | Chapter | What it covers |
|---|---|---|
| 26 | [Reference](<0026 Reference.md>) | Endpoint recipes for each study area, the sample's configuration, troubleshooting and the FAQ. |
