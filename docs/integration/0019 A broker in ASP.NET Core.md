# 19. A broker in ASP.NET Core

A broker is an ASP.NET Core application that serves GridSim answers over HTTP while the solver runs in a `gridsim rpc`
process beside it. The web tier then carries no GridSim assembly in its solve path, a crash or a runaway study cannot
take the web process down, and the solver process can be restarted, pinned to cores or given its own memory limit. This
chapter builds the sample's broker: a hosted service that owns the rpc host, a client for its protocol, and a route.

## The hosted service

`RpcBroker` starts with the app, starts `gridsim rpc --listen 127.0.0.1:0` in its own working folder, says `hello`, and
stops the host with the app. It is registered as a singleton and as the hosted service, so routes and the host lifetime
share one instance:

```csharp
services.AddSingleton<RpcBroker>();
services.AddHostedService(sp => sp.GetRequiredService<RpcBroker>());
```

```csharp
public async Task StartAsync(CancellationToken cancellationToken)
{
    string? cli = options.Value.RpcCli;
    if (string.IsNullOrWhiteSpace(cli)) return;
    _workFolder = options.Value.RpcWorkFolder ?? Path.Combine(Path.GetTempPath(), "gridsim-sample-rpc");
    _rpc = await RpcConnection.StartAsync(cli, _workFolder, cancellationToken).ConfigureAwait(false);
    (JsonElement hello, _) = await _rpc.CallAsync("hello", null, cancellationToken).ConfigureAwait(false);
    _tool = hello.GetProperty("tool").GetString()!;
    _buildStatus = hello.GetProperty("build_status").GetString()!;
    Log.RpcHostStarted(log, _rpc.Endpoint.ToString(), _tool, _buildStatus);
```

With `GridSim:RpcCli` unset the broker does not start and its route answers 503, so the same build runs with or without
the out-of-process path.

## The client

`RpcConnection.CallAsync` adds the id and the token, writes one line, reads one line, and turns an error response into an
`RpcException` carrying the error `kind`. A `SemaphoreSlim` serialises requests, because the protocol answers in order
on one connection:

```csharp
public async Task<(JsonElement Result, JsonElement Envelope)> CallAsync(string op, JsonObject? fields, CancellationToken ct)
{
    var request = new JsonObject
    {
        ["id"] = Interlocked.Increment(ref _nextId),
        ["op"] = op,
        ["token"] = _token,
    };
    if (fields is not null)
        foreach (KeyValuePair<string, JsonNode?> f in fields) request[f.Key] = f.Value?.DeepClone();

    await _turn.WaitAsync(ct).ConfigureAwait(false);
    string? line;
    try
    {
        await _writer.WriteLineAsync(request.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
        line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
    }
    finally
    {
        _turn.Release();
    }
    if (line is null) throw new IOException("the rpc host closed the connection");

    using JsonDocument doc = JsonDocument.Parse(line);
    JsonElement envelope = doc.RootElement.Clone();
    if (envelope.GetProperty("status").GetString() == "error")
    {
        JsonElement e = envelope.GetProperty("error");
        throw new RpcException(e.GetProperty("kind").GetString()!, e.GetProperty("message").GetString()!,
            envelope.GetProperty("exitCode").GetInt32());
    }
    return (envelope.GetProperty("result"), envelope);
```

## Loading once, solving by handle

The broker loads each case into the host once and keeps the handle. An uploaded case is written into the host's working
folder under its hash first, because over `--listen` the host loads only files inside its folder:

```csharp
private async Task<string> HandleForAsync(RpcConnection rpc, LoadedCase loaded, CancellationToken ct)
{
    if (_handles.TryGetValue(loaded.Id, out string? held)) return held;
    string argument = loaded.Id;
    if (loaded.Source is { } file)
    {
        // Over --listen a case file must lie inside the host's working folder: write it there under its hash.
        if (file.Extension is not (".m" or ".raw"))
            throw new InvalidDataException($"The rpc host loads .m and .raw files; '{file.Extension}' is solved in process only.");
        argument = loaded.CaseSha256 + file.Extension;
        await File.WriteAllBytesAsync(Path.Combine(_workFolder, argument), file.Bytes, ct).ConfigureAwait(false);
    }
    (JsonElement r, _) = await rpc.CallAsync("load", new JsonObject { ["case"] = argument }, ct).ConfigureAwait(false);
    return _handles.GetOrAdd(loaded.Id, r.GetProperty("handle").GetString()!);
```

The solve reads the columns back, parses every number in round-trip form, and computes the same `StateHash` as the
in-process path:

```csharp
public async Task<RpcSolveResult> SolveAsync(LoadedCase loaded, CancellationToken ct)
{
    ArgumentNullException.ThrowIfNull(loaded);
    RpcConnection rpc = _rpc ?? throw new InvalidOperationException("The rpc broker is not running (GridSim:RpcCli is not set).");
    string handle = await HandleForAsync(rpc, loaded, ct).ConfigureAwait(false);
    (JsonElement r, JsonElement envelope) = await rpc.CallAsync("solve", new JsonObject { ["handle"] = handle }, ct).ConfigureAwait(false);

    int[] bus = r.GetProperty("bus").EnumerateArray().Select(e => e.GetInt32()).ToArray();
    double[] Column(string name) => r.GetProperty(name).EnumerateArray().Select(RpcConnection.Number).ToArray();
    double[] vm = Column("vm_pu"), va = Column("va_deg"), p = Column("p_inj_mw"), q = Column("q_inj_mvar");
    bool converged = r.GetProperty("converged").GetBoolean();
    int iterations = r.GetProperty("iterations").GetInt32();
    double mismatch = RpcConnection.Number(r.GetProperty("max_mismatch_pu"));
    double lossMw = RpcConnection.Number(r.GetProperty("loss_mw"));
    double lossMvar = RpcConnection.Number(r.GetProperty("loss_mvar"));
    return new RpcSolveResult(loaded.Id, envelope.GetProperty("case_sha256").GetString()!, converged, iterations,
        envelope.GetProperty("exitCode").GetInt32(), mismatch, lossMw, lossMvar, bus, vm, va, p, q, _tool, _buildStatus,
        StateHash.Of(converged, iterations, mismatch, lossMw, lossMvar, bus, vm, va, p, q));
```

## The route

```csharp
public static async Task<IResult> RpcPowerFlow(PowerFlowRequest request, HttpContext http, CaseLibrary cases, RpcBroker broker)
{
    if (!broker.Available)
        return Problem(StatusCodes.Status503ServiceUnavailable, GridSimExceptionHandler.Types.Busy,
            "The out-of-process solver is not configured.", "Set GridSim:RpcCli to the gridsim program.");
    LoadedCase? loaded = request.Case is { } id ? cases.Find(TenantMiddleware.Of(http), id) : null;
    if (loaded is null)
        return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase, "Unknown case.", null);
    RpcSolveResult r = await broker.SolveAsync(loaded, http.RequestAborted).ConfigureAwait(false);
    return r.Converged
        ? TypedResults.Ok(r)
        : Problem(StatusCodes.Status422UnprocessableEntity, GridSimExceptionHandler.Types.NotConverged,
            "The power flow did not converge.", null, new Dictionary<string, object?> { ["result"] = r });
```

The broker maps the rpc error kinds onto the same problem types as the in-process path: `licence-refused` is 403,
`bad-argument` and `case-load-failed` are 400, anything else from the host is 502.

## Scaling and recovery

- **More hosts for more throughput.** One rpc host answers one request at a time. Run a pool of hosts, one per core you
  give the solver, each with its own connection and its own handle cache, and hand each request to a free one.
- **Restart on loss.** A closed connection loses the session and its handles. Restart the host, clear the handle cache
  and load again; loads are fast and the identity of every case is its hash, so nothing else changes.
- **Isolation.** The host runs as the same user as the broker unless you start it otherwise; start it under a
  restricted account, in a container of its own, or with a job object or cgroup memory limit, as your platform allows.

## Limits

- The sample's broker holds one host and one connection; it does not pool or restart. The patterns above are what a
  production broker adds.
- A cancelled HTTP request stops waiting for the host but cannot stop the host's current request (the protocol has no
  cancel operation); the connection is then out of step and must be replaced.

## See also

- [Chapter 22, Choosing in-process or out of process](<0022 Choosing in-process or out of process.md>)
- [Chapter 17, The rpc protocol reference](<0017 The rpc protocol reference.md>)
