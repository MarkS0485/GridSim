# 14. Testing

GridSim's answers are exact, so a GridSim host can be tested exactly: pin a result hash and any change to any bit of a
solved state fails the build. This chapter shows the sample's tests: hosting with WebApplicationFactory, golden hashes,
the CPU-tier legs, and the tests that compare the two integration paths and two languages.

## Hosting the app in a test

`WebApplicationFactory<Program>` runs the whole host in memory. The sample's factory is the xUnit class fixture;
`ConfiguredFactory` lays test settings over `appsettings.json`:

```csharp
public class SampleFactory : WebApplicationFactory<Program>
{
    /// <summary>Settings laid over the sample's appsettings.json; none for the plain fixture.</summary>
    protected virtual IReadOnlyDictionary<string, string?>? Settings => null;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Development");
        if (Settings is { } settings)
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
    }
}

/// <summary>The sample with <paramref name="settings"/> laid over its configuration.</summary>
public sealed class ConfiguredFactory(IReadOnlyDictionary<string, string?> settings) : SampleFactory
{
    protected override IReadOnlyDictionary<string, string?>? Settings => settings;
```

A setting is then one line in the test, for example a deadline no solve can meet:

```csharp
public async Task A_solve_past_its_deadline_is_cancelled_and_answered_504()
{
    using var factory = new ConfiguredFactory(new Dictionary<string, string?> { ["GridSim:SolveTimeout"] = "00:00:00.0000001" });
    (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(factory.CreateClient(), "/api/pf", new PowerFlowRequest("case300"));
    using (body)
    {
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
```

## Golden results and hash pinning

Four result hashes are pinned as constants, one test case each:

```csharp
public static class GoldenHashes
{
    public const string Case9 = "676958852c6964873e3a93acdef33ec53d9e0065d05ba6d8151020d085fd797c";
    public const string Case14 = "fb66687d763ccc45306789d899360e14aeb2e10c009bb1f7372321452d939357";
    public const string Case118 = "bbbb94967eca9c55620333d6dd843cf7df6b152a1aa204586d646e9c658acd62";
    public const string Case300 = "46693f6f51dd963a213f52252ac9dc7d1669b0869f3bea7fa5ff00a811e36277";
```

```csharp
public async Task Power_flow_answers_the_pinned_result_hash(string caseId, string expected)
{
    HttpClient client = _factory.CreateClient();
    (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(client, "/api/pf", new PowerFlowRequest(caseId));
    using (body)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, body.RootElement.GetProperty("evidence").GetProperty("resultSha256").GetString());
```

A pinned hash is the strictest test a numerical service can have, and with GridSim it is also stable: it does not move
between runs, machines, CPU tiers or the in-process and socket paths. It moves only when GridSim's numbers move, which a
GridSim release announces as a BREAKING CHANGE (chapter 23). When that happens, re-pin from the new build and record
why in the commit.

Pin a hash computed by the code under test only after checking the answer itself once (converged, plausible losses,
the published solution where there is one); a pin proves the answer has not changed, not that it was right.

## Bit-for-bit comparisons

Where two paths must agree, compare the bits, not the values within a tolerance:

```csharp
for (int i = 0; i < direct.BusIds.Count; i++)
{
    Assert.Equal(BitConverter.DoubleToInt64Bits(direct.Vm[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].VmPu));
    Assert.Equal(BitConverter.DoubleToInt64Bits(direct.VaDeg[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].VaDeg));
    Assert.Equal(BitConverter.DoubleToInt64Bits(direct.PInjMw[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].PInjMw));
    Assert.Equal(BitConverter.DoubleToInt64Bits(direct.QInjMvar[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].QInjMvar));
}
Assert.Equal(StateHash.Of(direct), response.Evidence.ResultSha256);
```

The same pattern checks that a parallel N-1 job matches GridSim's own parallel screen outage by outage, and that a
shared model under concurrent requests gives the same hash to every request.

## Determinism in CI

Run the suite in the three tier modes, as GridSim's own CI does. On this machine:

```text
dotnet test samples/AspNetCore/GridSimSample.slnx --no-build
DOTNET_EnableAVX2=0 dotnet test samples/AspNetCore/GridSimSample.slnx --no-build
DOTNET_EnableHWIntrinsic=0 dotnet test samples/AspNetCore/GridSimSample.slnx --no-build
```

All three report `Passed! - Failed: 0, Passed: 32, Skipped: 0, Total: 32`: the pinned hashes hold at `Avx256`, `Sse128`
and `Scalar`. The child processes the out-of-process tests start (the CLI and the web host) inherit the variable, so
those legs check the socket path in each tier too. A CI matrix adds an Arm64 runner the same way.

## Across paths and languages

- `RpcParityTests` starts the real `gridsim rpc --listen`, solves case9, case14, case30, case118, case300 and an uploaded
  case57 both in process and through the socket, and asserts equal result hashes, equal case identities and equal
  voltages bit for bit (chapter 22).
- `SimSocketTests` starts the real GridSim web host on a free loopback port and drives `/ws/sim` (chapter 18).
- `clients/python/test_gridsim_socket.py` drives the socket from Python and asserts the same four pinned hashes: one
  answer, computed in two processes and hashed in two languages.

## The test inventory

| Class | Tests | What it covers |
|---|---|---|
| `InProcessTests` | 21 | Getting started, pinned hashes, JSON bits, concurrency, errors, deadline, uploads, size limit, tenants, fault controller, DC OPF, reproduction, health, the gate |
| `JobTests` | 3 | SSE progress and the core screen's results, cancellation, unknown job |
| `RpcParityTests` | 7 | Both paths on five built-in cases and an upload; protocol errors |
| `SimSocketTests` | 1 | `/ws/sim`: topology, state, error frame |
| Python `SocketClientTests` | 3 | hello, pinned hashes over the socket, error responses |

## See also

- [Chapter 10, Determinism in a web host](<0010 Determinism in a web host.md>)
- [Chapter 22, Choosing in-process or out of process](<0022 Choosing in-process or out of process.md>)
