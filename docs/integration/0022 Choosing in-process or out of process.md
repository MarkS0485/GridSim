# 22. Choosing in-process or out of process

Both paths run the same engines and give the same bits; they differ in latency, isolation, the languages they serve and
how they scale. This chapter compares them with measured numbers and shows the test that proves the bits are the same.

## Same bits either way

`RpcParityTests` runs the sample with its broker on, solves each case through `POST /api/pf` (in process) and
`POST /api/rpc/pf` (through `gridsim rpc --listen`), and compares:

```csharp
public async Task In_process_and_socket_give_the_same_result_hash(string caseId)
{
    HttpClient client = _rpc.Factory.CreateClient();
    PowerFlowResponse? inProcess = await (await client.PostAsJsonAsync("/api/pf", new PowerFlowRequest(caseId), Repo.Json))
        .Content.ReadFromJsonAsync<PowerFlowResponse>(Repo.Json);
    RpcSolveResult? socket = await (await client.PostAsJsonAsync("/api/rpc/pf", new PowerFlowRequest(caseId), Repo.Json))
        .Content.ReadFromJsonAsync<RpcSolveResult>(Repo.Json);
    Assert.NotNull(inProcess);
    Assert.NotNull(socket);

    Assert.Equal(inProcess.Evidence.ResultSha256, socket.ResultSha256);
    Assert.Equal(inProcess.Evidence.CaseSha256, socket.CaseSha256);
    Assert.Equal(inProcess.Iterations, socket.Iterations);
    for (int i = 0; i < socket.BusIds.Count; i++)
        Assert.Equal(BitConverter.DoubleToInt64Bits(inProcess.Buses[i].VmPu), BitConverter.DoubleToInt64Bits(socket.VmPu[i]));
    Assert.Equal("gridsim " + GridSim.Core.BuildInfo.InformationalVersion, socket.Tool);
```

It passes for case9, case14, case30, case118 and case300, and for an uploaded case57 file, whose case identity is also the
same on both paths. It passes in the normal, `DOTNET_EnableAVX2=0` and `DOTNET_EnableHWIntrinsic=0` modes. The Python
client gets the same pinned hashes from the same socket (chapter 20), and the benchmark reports "same hash: yes" for every
case it solved (chapter 12).

Why it holds: `gridsim rpc solve` runs the solver the `pf` verb runs (the shared engine rule, at most 100 iterations,
reactive limits enforced), and the sample's in-process solve uses the same rule and the same options; the rpc host writes
every number in round-trip form, and the sample parses it correctly rounded. The build is the same build: the test
asserts that the host's `tool` is this assembly's `InformationalVersion`.

## The comparison

| | In process | Out of process (`gridsim rpc`) |
|---|---|---|
| Latency added per solve | none | 0.3 ms (case9) to 2 ms (case300) on the benchmark machine: the socket round trip and the JSON |
| Concurrency | One engine per solve; as many solves as cores | One request at a time per host; one host per core for parallel work |
| Isolation | A crash or a runaway solve is in your process | The solver is its own process: kill it, restart it, limit its memory |
| Languages | .NET 10 | Any language with a pipe or a socket |
| Reach | Every public Core type, in your own shapes | `load` and `solve`, every CLI verb's result document, the level 2 object model |
| Progress and cancellation | Per outage, per Newton iteration (chapter 8) | None in the protocol; `timeout_s` kills a verb |
| Deployment | One application | The application plus the `gridsim` program (a release archive or a build) |
| Evidence | Your evidence block | `case_sha256`, `build_status`, `tool`, and the CLI's result documents |
| Licence gate | The host applies it | The CLI applies it |

## Choosing

- **A .NET 10 service that needs the lowest latency, progress events or fine-grained cancellation:** in process.
- **A service in another language, or on .NET Framework:** out of process (chapter 20).
- **A service that must survive anything the solver does,** or that runs long studies on separate machines: out of
  process, one host per tenant or per job.
- **A product that ships the CLI's result documents to its users,** or compares them with `gridsim result-diff` across
  releases: out of process, through `run-verb`.
- **Both:** the sample does both from one host. Solve in process for interactive work and send long or risky studies to
  an rpc host.

## See also

- [Chapter 12, Performance and memory](<0012 Performance and memory.md>)
- [Chapter 19, A broker in ASP.NET Core](<0019 A broker in ASP.NET Core.md>)
