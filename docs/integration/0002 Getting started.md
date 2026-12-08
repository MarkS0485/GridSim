# 2. Getting started

In this chapter a minimal API solves the WSCC 9-bus case and returns its voltages as JSON, then the full sample runs and
answers a power flow with its evidence block. It takes the time of one build.

## Before you start

- The .NET SDK the repository pins in `global.json` (10.0.404). GridSim targets `net10.0` only (chapter 3).
- A clone of the GridSim repository. The sample references `src/GridSim.Core` by project reference.

## Worked example: one route

A new web project needs one reference:

```xml
<ItemGroup>
  <ProjectReference Include="..\..\..\..\src\GridSim.Core\GridSim.Core.csproj" />
</ItemGroup>
```

and one route. `IeeeCases.Case9()` parses the embedded WSCC 9-bus case; the model is immutable, so it is parsed once and
shared. `SteadyStateSolver` keeps per-solve state, so each request makes its own:

```csharp
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSimSample;

/// <summary>Chapter 2: the smallest useful integration. One route, one case, one solve, JSON out.</summary>
public static class GettingStarted
{
    // A GridModel is immutable: parse the case once and share it between requests.
    private static readonly GridModel Case9 = IeeeCases.Case9();

    /// <summary>GET /start/case9: solve the WSCC 9-bus case and return its bus voltages.</summary>
    public static void MapGettingStarted(this IEndpointRouteBuilder app)
    {
        app.MapGet("/start/case9", () =>
        {
            // Engines keep per-solve state: make one per solve.
            var solver = new SteadyStateSolver();
            PowerFlowResult r = solver.Solve(Case9);
            return Results.Ok(new
            {
                converged = r.Converged,
                iterations = r.Iterations,
                buses = r.BusIds.Select((id, i) => new { id, vm = r.Vm[i], vaDeg = r.VaDeg[i] }),
                lossMw = r.TotalLossMw,
            });
        });
    }
}
```

Run the sample and call the route:

```text
dotnet run --project samples/AspNetCore/src/GridSimSample --urls http://127.0.0.1:5581
curl http://127.0.0.1:5581/start/case9
```

The answer (shown through `python -m json.tool`):

```json
{
  "converged": true,
  "iterations": 4,
  "buses": [
    {
      "id": 1,
      "vm": 1.04,
      "vaDeg": 0
    },
    {
      "id": 2,
      "vm": 1.025,
      "vaDeg": 9.280005481642794
    },
    {
      "id": 3,
      "vm": 1.025,
      "vaDeg": 4.664751333136765
    },
    {
      "id": 4,
      "vm": 1.0257883928440104,
      "vaDeg": -2.216787799949793
    },
    {
      "id": 5,
      "vm": 1.0126543240177754,
      "vaDeg": -3.687396170157065
    },
    {
      "id": 6,
      "vm": 1.032352949002368,
      "vaDeg": 1.966716074449075
    },
    {
      "id": 7,
      "vm": 1.0158825836274985,
      "vaDeg": 0.7275360768742873
    },
    {
      "id": 8,
      "vm": 1.025769372386454,
      "vaDeg": 3.7197011546217555
    },
    {
      "id": 9,
      "vm": 0.9956308580482943,
      "vaDeg": -3.9888052728514722
    }
  ],
  "lossMw": 4.641021474482841
}
```

## Reading the output

- `converged` is the solver's verdict. GridSim never reports an unconverged state as converged; chapter 5 shows what
  a host does when it is false.
- `iterations` counts Newton steps (4 for case9 from its stored start).
- `vm` is the voltage magnitude in per unit, `vaDeg` the angle in degrees, bus by bus in the case's order. Bus 1 is the
  slack bus, held at 1.04 pu and 0 degrees.
- `lossMw` is the total active loss of the network in MW.
- Every number is the exact double the solver computed, written in the shortest form that reads back to the same bits
  (chapter 7).

## Worked example: the full sample

The rest of the sample is wired by one call, `AddGridSim`, and a handful of middleware lines:

```csharp
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddGridSim(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GridSimExceptionHandler>();
builder.Services.AddControllers().AddJsonOptions(o => GridSimJson.Configure(o.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(o => GridSimJson.Configure(o.SerializerOptions));

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseWhen(http => http.Request.Path.StartsWithSegments("/api"), api => api.UseMiddleware<TenantMiddleware>());
app.UseRateLimiter();

app.MapHealthChecks("/health");
app.MapGettingStarted();
app.MapGridSimApi();
app.MapControllers().RequireRateLimiting(GridSimServiceCollectionExtensions.RatePolicy);

app.Run();
```

`POST /api/pf` solves a named case with the CLI `pf` verb's solver and options and returns every bus, every branch flow
and an evidence block:

```text
curl -X POST -H "Content-Type: application/json" -d "{\"case\":\"case9\"}" http://127.0.0.1:5581/api/pf
```

```json
{
  "case": "case9",
  "converged": true,
  "status": "Converged",
  "iterations": 4,
  "maxMismatchPu": 1.639919196257382e-14,
  "totalLossMw": 4.641021474482841,
  "totalLossMvar": -92.16012521906433,
  "buses": [
    {
      "id": 1,
      "vmPu": 1.04,
      "vaDeg": 0,
      "pInjMw": 71.64102147448249,
      "qInjMvar": 27.0459235334927
    },
    {
      "id": 2,
      "vmPu": 1.025,
      "vaDeg": 9.280005481642794,
      "pInjMw": 162.99999999999997,
      "qInjMvar": 6.653660318427831
    },
    {
      "id": 3,
      "vmPu": 1.025,
      "vaDeg": 4.664751333136765,
      "pInjMw": 85.00000000000001,
      "qInjMvar": -10.859709070988526
    },
    {
      "id": 4,
      "vmPu": 1.0257883928440104,
      "vaDeg": -2.216787799949793,
      "pInjMw": -6.833123352771933e-13,
      "qInjMvar": 9.110831137029243e-13
    },
    {
      "id": 5,
      "vmPu": 1.0126543240177754,
      "vaDeg": -3.687396170157065,
      "pInjMw": -90.00000000000013,
      "qInjMvar": -29.999999999999766
    },
    {
      "id": 6,
      "vmPu": 1.032352949002368,
      "vaDeg": 1.966716074449075,
      "pInjMw": 6.074552671667178e-13,
      "qInjMvar": -1.8338272216353743e-13
    },
    {
      "id": 7,
      "vmPu": 1.0158825836274985,
      "vaDeg": 0.7275360768742873,
      "pInjMw": -100.00000000000074,
      "qInjMvar": -34.99999999999988
    },
    {
      "id": 8,
      "vmPu": 1.025769372386454,
      "vaDeg": 3.7197011546217555,
      "pInjMw": 1.6399191962573822e-12,
      "qInjMvar": 1.093279464171588e-12
    },
    {
      "id": 9,
      "vmPu": 0.9956308580482943,
      "vaDeg": -3.9888052728514722,
      "pInjMw": -125.00000000000031,
      "qInjMvar": -49.9999999999985
    }
  ],
  "branches": [
    {
      "from": 1,
      "to": 4,
      "name": "",
      "pFromMw": 71.64102147448249,
      "qFromMvar": 27.045923533492328,
      "pToMw": -71.64102147448249,
      "qToMvar": -23.923126998629552,
      "pLossMw": 0,
      "loadingPercent": 30.630489222829667
    },
    {
      "from": 4,
      "to": 5,
      "name": "",
      "pFromMw": 30.703669762307857,
      "qFromMvar": 1.0300063738837817,
      "pToMw": -30.537262874140026,
      "qToMvar": -16.543365243760185,
      "pLossMw": 0.1664068881678311,
      "loadingPercent": 13.89219842894728
    },
    {
      "from": 5,
      "to": 6,
      "name": "",
      "pFromMw": -59.46273712586019,
      "qFromMvar": -13.456634756239538,
      "pToMw": 60.816585977109405,
      "qToMvar": -18.07483571889573,
      "pLossMw": 1.353848851249218,
      "loadingPercent": 42.29713316356196
    },
    {
      "from": 3,
      "to": 6,
      "name": "",
      "pFromMw": 85,
      "qFromMvar": -10.859709070988139,
      "pToMw": -85,
      "qToMvar": 14.955327300830765,
      "pLossMw": 0,
      "loadingPercent": 28.768543420191463
    },
    {
      "from": 6,
      "to": 7,
      "name": "",
      "pFromMw": 24.18341402289121,
      "qFromMvar": 3.119508418064159,
      "pToMw": -24.095417457392582,
      "qToMvar": -24.295822611684873,
      "pLossMw": 0.08799656549862789,
      "loadingPercent": 22.812044955091178
    },
    {
      "from": 7,
      "to": 8,
      "name": "",
      "pFromMw": -75.90458254260814,
      "qFromMvar": -10.70417738831523,
      "pToMw": 76.37986616683602,
      "qToMvar": -0.7973314422484847,
      "pLossMw": 0.4752836242278846,
      "loadingPercent": 30.662250575006738
    },
    {
      "from": 8,
      "to": 2,
      "name": "",
      "pFromMw": -162.99999999999994,
      "qFromMvar": 9.178148840188047,
      "pToMw": 162.99999999999994,
      "qToMvar": 6.653660318427665,
      "pLossMw": 0,
      "loadingPercent": 65.30327822231607
    },
    {
      "from": 8,
      "to": 9,
      "name": "",
      "pFromMw": 86.62013383316562,
      "qFromMvar": -8.380817397937989,
      "pToMw": -84.3201625184497,
      "qToMvar": -11.312751170505814,
      "pLossMw": 2.2999713147159184,
      "loadingPercent": 34.80985075643526
    },
    {
      "from": 9,
      "to": 4,
      "name": "",
      "pFromMw": -40.67983748155062,
      "qFromMvar": -38.6872488294931,
      "pToMw": 40.93735171217399,
      "qToMvar": 22.89312062474689,
      "pLossMw": 0.25751423062337153,
      "loadingPercent": 22.455475588890963
    }
  ],
  "evidence": {
    "build": {
      "version": "2.1.174",
      "commit": "ffe9f8a2",
      "buildHash": "99EA5272E59B0AF9EF6F26F11D0E643F5C679D8218DA6177093E193D8824A245",
      "buildStatus": "UNSUPPORTED BUILD",
      "simdTier": "Avx256"
    },
    "caseSha256": "08ff2c3a8d510502dacf8bae013b85b9023d5170027c759f27a31db5512d402f",
    "request": {
      "case": "case9",
      "flatStart": null,
      "enforceQLimits": null,
      "maxIterations": null,
      "tolerance": null
    },
    "resultSha256": "676958852c6964873e3a93acdef33ec53d9e0065d05ba6d8151020d085fd797c"
  }
}
```

The `evidence` block says which build produced the answer (version, commit, build hash, build status, CPU tier), which
case it solved (`caseSha256`), the request as solved, and the result hash (`resultSha256`): the SHA-256 of the IEEE 754
bits of the solved state. Store it with the answer and the same request can be re-run later and checked to the bit
(chapter 11). `UNSUPPORTED BUILD` is the honest label of a build made from a working tree rather than by the release
workflow (chapter 3).

## Variations

- **Another case.** `{"case":"case118"}`; the built-in ids are listed by `GET /api/cases`.
- **Your own file.** `curl -F "file=@case14.m" http://127.0.0.1:5581/api/cases` returns the uploaded case's id (its
  SHA-256), which `POST /api/pf` then takes (chapter 9).
- **Options.** `{"case":"case9","flatStart":true,"tolerance":1e-10}`; the fields are in chapter 7.
- **A background N-1.** `POST /api/jobs/n1` with `{"case":"case30"}`, then read `GET /api/jobs/{id}/events` (chapter 8).
- **The other path.** Set `GridSim:RpcCli` to a `gridsim` program and `POST /api/rpc/pf` answers the same solve from
  a `gridsim rpc` process (chapter 19).

## Pitfalls

- **Sharing a solver.** A `SteadyStateSolver` (or any engine) shared between requests throws
  `InvalidOperationException` ("SteadyStateSolver is not thread-safe: a Solve call is already in progress on this
  instance") when two requests meet in it. Make one per solve; they are cheap.
- **Treating `converged: false` as an answer.** The state of a solve that did not converge is not a solution. The
  sample answers it 422, never 200.

## See also

- [Chapter 4, The object model](<0004 The object model.md>)
- [User manual ch. 5, Running power flows](<../manual/0005 Running power flows.md>)
- [Technical ch. 3, Power flow](<../technical/0003 Power flow.md>)
