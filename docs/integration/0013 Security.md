# 13. Security

An embedded GridSim engine runs with your host's privileges and reads your users' files, so the host owns the security
boundary. GridSim's part is to refuse bad input loudly, never to put server paths in messages, and to send no telemetry. This chapter covers authentication and tenants, rate limits, untrusted input, paths,
secrets and the licence gate.

## Authentication and authorisation

Use the host's own scheme: JWT bearer, client certificates, cookies from the estate's single sign-on. GridSim needs only
the answer to "who is this and what may they run". The sample keeps the shape minimal so it is testable: with tenants
configured, every `/api` call carries `X-Api-Key`, compared in fixed time, before any GridSim code runs:

```csharp
public async Task InvokeAsync(HttpContext http, IProblemDetailsService problems)
{
    ArgumentNullException.ThrowIfNull(http);
    ArgumentNullException.ThrowIfNull(problems);
    Dictionary<string, string> tenants = options.Value.Tenants;
    if (tenants.Count > 0)
    {
        byte[] given = Encoding.UTF8.GetBytes(http.Request.Headers["X-Api-Key"].ToString());
        string? tenant = given.Length == 0 ? null
            : tenants.FirstOrDefault(t => CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(t.Value))).Key;
        if (tenant is null)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await problems.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = http,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "An API key is required.",
                    Detail = "Send the tenant's key in the X-Api-Key header.",
                },
            }).ConfigureAwait(false);
            return;
        }
        http.Items[ItemKey] = tenant;
    }
    await next(http).ConfigureAwait(false);
```

The rest of the sample reads only `TenantMiddleware.Of(http)`, so a real scheme replaces the middleware and nothing else.
Gate the expensive routes higher than the cheap ones, as GridSim's own web host does with its role bands
(`Viewer` reads, `Analyst` solves, `Operator` drives a stream;
[technical ch. 34](<../technical/0034 Web host, REST and WebSocket, SSO and sessions.md>)).

## Tenant isolation

Built-in cases are shared; uploads belong to the tenant that sent them. The case library keys every upload by tenant and
hash, so one tenant cannot solve, or learn of, another tenant's network even with its hash in hand
(`Tenants_need_a_key_and_never_see_each_others_uploads`). Results, jobs and evidence entries carry the tenant the same
way. A `GridModel` holds no reference to a tenant or a session: isolation is the host's index, and the model can be
shared safely where the content is the same.

## Rate limits and resource caps

Three bounds, each answering at once rather than queueing:

| Bound | Setting | Answer |
|---|---|---|
| Requests per client per minute | the `gridsim` rate-limiter policy (120, fixed window) | 429 |
| Concurrent solves | `GridSim:MaxConcurrentSolves` | 503 with `Retry-After: 5` |
| Time per solve | `GridSim:SolveTimeout` | 504; the solve itself is cancelled |
| Upload size | `GridSim:MaxUploadBytes` | 413 |
| Parse time | `GridSim:ParseTimeout` | 504 |
| Queued jobs | `JobBoard.Capacity` (32) | 503 |

The limiter partitions by tenant and remote address. Behind a proxy, add `UseForwardedHeaders` with the proxy's address
in `KnownProxies`, or every caller shares the proxy's partition.

## Untrusted input

Chapter 9: memory-only parsing, an allow-list of types, size and time bounds, and GridSim's readers, which refuse path
traversal, DTDs, zip bombs and malformed records by name. Options are validated by GridSim as they are set. JSON bodies
are bound to records with fixed fields; an unknown case id is a 404, never a file lookup.

## Never exposing paths

The sample never turns a client's string into a path: uploads are parsed from memory, built-in cases come from the
assembly, and the rpc broker writes an upload under its hash into its own folder. GridSim's readers do not put paths into
messages about in-memory text; the sample asserts that no refusal's detail holds the server's temp path. If your host
loads cases from disk, resolve names against an allow-list of folders and never echo the resolved path. GridSim's web host
does the same with `ClientErrorText`, which replaces every absolute path in an error with `<path>`.

## Secrets

The licence key is a secret: read it from configuration (`GridSim:LicenceKey`, set as `GridSim__LicenceKey` from a secret
store) or let `LicenceGate.Resolve` find it in `GRIDSIM_LICENCE` or the per-user licence file. Tenant keys belong in the
same store. GridSim.Core reads no other secret and sends no telemetry; it opens a network connection only through the
types made for one (the GDA bridge client, the C37.118 synchrophasor transport), which a power-flow host never touches.

## The licence gate

GridSim.Core does not refuse a large case on its own: the host applies the gate, as the CLI and the web host do. The
sample resolves one `LicenceGate` at start-up and calls it before every solve:

```csharp
public PowerFlowResult Solve(LoadedCase loaded, PowerFlowOptions options)
{
    licence.Enforce(loaded.Model.BusCount, loaded.Bundled);
    // One engine per solve: the engines and SteadyStateSolver keep per-solve state and are not thread-safe.
    (GridSim.Core.Abstractions.IPowerFlowSolver engine, _, _) = SolverSelector.Create(SolverKind.Auto, loaded.Model);
    return engine.Solve(loaded.Model, options);
```

`Enforce(busCount, bundled)` passes a bundled network whatever its size, passes a user network within the licence's bus
limit, and throws `LicenceException` otherwise (403). The licence forbids working around the limit, for example by
skipping the gate (`LICENSE.md`, section 2). `GET /api/about` shows the licence in force (`licence.Describe()`).

## See also

- [Chapter 3, Runtimes, packages and licences](<0003 Runtimes, packages and licences.md>)
- [Technical ch. 35, Deployment and security](<../technical/0035 Deployment and security.md>)
- [User manual ch. 4, Licensing and activation](<../manual/0004 Licensing and activation.md>)
