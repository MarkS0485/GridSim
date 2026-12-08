# 12. Performance and memory

GridSim solves a case300 power flow in 6.1 ms and a 1,354-bus PEGASE case in 36 ms on an eight-core Intel Core `i3-N305`, in
process, with 0.05 MB to 17 MB of working memory per solve. This chapter gives the measured numbers, the machine they
come from, how to reproduce them, and what they mean for the thread pool, the garbage collector and large cases.

## The machine

Intel Core `i3-N305` (8 cores, 8 threads), 7.7 GiB of RAM, Windows 11 Home, .NET 10.0.15 x64, GridSim 2.1.174 built in
Release from this repository, CPU tier `Avx256`. Timings differ between machines and between runs; the shape of the
table (what grows with what) is the part that carries over.

## Measured

`bench/GridSimSample.Bench` parses each case once, warms up, then times 50 solves (15 for the 1,354-bus case) in process
with the sample's options (the CLI `pf` solver: sparse Newton-Raphson, at most 100 iterations, reactive limits
enforced), and the same solve through `gridsim rpc --listen` with the case held by handle:

```text
dotnet run -c Release --project samples/AspNetCore/bench/GridSimSample.Bench -- <repository root> <repository root>/src/GridSim.Cli/bin/Release/net10.0/gridsim.dll
```

Workstation GC (the default for a console program):

| Case | Buses | Parse ms | Solve median ms | Allocated per solve MB | rpc solve median ms | Same hash |
|---|---|---|---|---|---|---|
| case9 | 9 | 35.6 | 0.21 | 0.05 | 0.47 | yes |
| case118 | 118 | 3.1 | 2.17 | 0.88 | 3.18 | yes |
| case300 | 300 | 9.3 | 6.06 | 2.84 | 7.91 | yes |
| case1354pegase | 1354 | 16.2 | 36.22 | 16.90 | 40.25 | yes |

Server GC (`DOTNET_gcServer=1`, the ASP.NET Core default):

| Case | Buses | Parse ms | Solve median ms | Allocated per solve MB | rpc solve median ms | Same hash |
|---|---|---|---|---|---|---|
| case9 | 9 | 47.3 | 0.20 | 0.05 | 0.51 | yes |
| case118 | 118 | 4.1 | 2.42 | 0.88 | 3.77 | yes |
| case300 | 300 | 10.1 | 6.55 | 2.84 | 8.42 | yes |
| case1354pegase | 1354 | 17.3 | 37.76 | 16.90 | 29.50 | yes |

Reading the tables:

- **Parse** is a one-off per case; the first row includes the JIT compiling the reader. Cache models (chapter 6).
- **Solve** grows a little faster than the bus count: the sparse factorisation dominates on the larger cases.
- **Allocated per solve** is the working memory of one solve, all of it released when the solve ends. It is the number to
  multiply by `MaxConcurrentSolves` for the peak.
- **rpc** adds the socket round trip and the JSON of the answer: 0.3 ms on case9, 1 to 2 ms on case300. On the 1,354-bus
  case the two are within the run-to-run spread of each other; the rpc host is a separately warmed process.
- **Same hash** is the result hash of the last rpc answer against the in-process answer: identical on every case.
- Workstation and server GC give the same solve times within the spread: a solve's allocations are short-lived and few.

The 2,869-bus and 9,241-bus PEGASE cases were parsed (63 ms and 230 ms) and not solved: they are over the free tier's
1,500-bus limit, and the benchmark applies the licence gate before it solves, as every host must (chapter 13).

## The thread pool

A solve is CPU-bound and synchronous. The sample runs it with `Task.Run` inside the gate, so the request thread returns
to the pool while the solve runs on another, and the gate caps how many pool threads solves can hold. Do not call a
solve on the request thread of a busy server, and do not raise the concurrency cap past the core count: the pool grows
slowly when its threads are blocked in CPU work, and every other request waits behind it.

## Server and workstation GC

ASP.NET Core uses server GC; leave it. It keeps one heap per core, which suits many concurrent requests; GridSim's solve
times do not depend on the choice (tables above). On a small container (one or two cores, a tight memory limit), set
`DOTNET_GCHeapHardLimit` or the container's memory limit and let the runtime size its heaps from it.

## Large cases

- **Parse once, solve many.** A case is parsed in tens to hundreds of milliseconds and solved in a fraction of that
  again; caching the model is the largest single saving.
- **Hold the case, not the result.** A 1,354-bus result is a few hundred kilobytes of arrays plus its line flows; keep
  what the client needs, not the result object.
- **Cap concurrency by memory as well as cores.** The peak is the cached models plus `MaxConcurrentSolves` times the
  per-solve allocation.
- **The licence gate.** A case over the licence's bus limit is refused before any solve.

## See also

- [Chapter 8, Long-running studies](<0008 Long-running studies.md>)
- [Chapter 22, Choosing in-process or out of process](<0022 Choosing in-process or out of process.md>)
- [User manual ch. 28, Benchmarking and GPU](<../manual/0028 Benchmarking and GPU.md>)
- [Performance optimisations](../developer/performance-optimisations.md)
