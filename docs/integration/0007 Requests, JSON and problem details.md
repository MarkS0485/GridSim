# 7. Requests, JSON and problem details

A GridSim answer is worth exactly as much as its numbers survive the trip to the client. This chapter covers the request
side (minimal APIs and controllers, binding, validation), the JSON rules that keep every bit, and the mapping of the error
contract (chapter 5) to RFC 9457 problem details.

## Minimal APIs

The sample maps its routes in one group, so the rate limiter and the tenant middleware cover all of them:

```csharp
RouteGroupBuilder api = app.MapGroup("/api")
    .RequireRateLimiting(GridSimServiceCollectionExtensions.RatePolicy);

api.MapGet("/about", About);
api.MapGet("/cases", () => TypedResults.Ok(CaseLibrary.BuiltInIds.Order(StringComparer.Ordinal)));
api.MapPost("/pf", PowerFlow);
api.MapPost("/cases", Upload).DisableAntiforgery();
api.MapPost("/pf/reproduce", Reproduce);
api.MapGet("/evidence", (HttpContext http, EvidenceLog log) => TypedResults.Ok(log.For(TenantMiddleware.Of(http))));
api.MapPost("/dcopf", DcOpf);
api.MapPost("/jobs/n1", StartN1);
api.MapGet("/jobs/{id}", JobStatus);
api.MapGet("/jobs/{id}/events", JobEvents);
api.MapDelete("/jobs/{id}", CancelJob);
api.MapPost("/rpc/pf", RpcPowerFlow);
return api;
```

The power-flow handler shows the pattern every study route follows: check the request, find the case, run the study
inside the gate with the request's token, record the evidence, answer:

```csharp
public static async Task<IResult> PowerFlow(PowerFlowRequest request, HttpContext http, CaseLibrary cases,
    PowerFlowService solver, SolveGate gate, EvidenceLog log)
{
    if (string.IsNullOrWhiteSpace(request.Case))
        return Problem(StatusCodes.Status400BadRequest, GridSimExceptionHandler.Types.InvalidOptions,
            "The request must name a case.", "Send {\"case\":\"case9\"} or the id an upload returned.");
    LoadedCase? loaded = cases.Find(TenantMiddleware.Of(http), request.Case);
    if (loaded is null)
        return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase,
            "Unknown case.", $"No case '{request.Case}' is loaded for this caller.");

    PowerFlowResponse response = await gate.RunAsync(
        ct => PowerFlowResponse.From(loaded, request, solver.Solve(loaded, PowerFlowService.OptionsFor(request, ct))),
        http.RequestAborted).ConfigureAwait(false);
    log.Append(TenantMiddleware.Of(http), response.Evidence);
    return Answer(response);
```

The request is a record whose optional fields mean "GridSim's default":

```csharp
public sealed record PowerFlowRequest(
    string? Case,
    bool? FlatStart = null,
    bool? EnforceQLimits = null,
    int? MaxIterations = null,
    double? Tolerance = null);
```

## Controllers

A host built on MVC uses the same services through constructor injection. `[ApiController]` checks the data annotations
before the action runs and answers a `ValidationProblemDetails` on its own:

```csharp
public sealed class FaultRequest
{
    /// <summary>The case id.</summary>
    [Required]
    public string Case { get; set; } = "";

    /// <summary>The faulted bus id.</summary>
    [Range(1, int.MaxValue)]
    public int Bus { get; set; }

    /// <summary>Maximum (breaker duty, the default) or Minimum (protection sensitivity).</summary>
    public ShortCircuitObjective Objective { get; set; } = ShortCircuitObjective.Maximum;
```

```csharp
public async Task<ActionResult<FaultResponse>> Post(FaultRequest request)
{
    ArgumentNullException.ThrowIfNull(request);
    LoadedCase? loaded = cases.Find(TenantMiddleware.Of(HttpContext), request.Case);
    if (loaded is null) return Problem(statusCode: 404, title: "Unknown case.", type: GridSimExceptionHandler.Types.UnknownCase);
    if (!loaded.Model.Buses.Any(b => b.Id == request.Bus))
        return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
        {
            [nameof(FaultRequest.Bus)] = [$"Case '{loaded.Id}' has no bus {request.Bus}."],
        }));

    Iec60909.Duty duty = await gate.RunAsync(_ =>
    {
        licence.Enforce(loaded.Model.BusCount, loaded.Bundled);
        // The model's own nominal frequency (60 Hz for case9): the peak and DC factors depend on it.
        return Iec60909.ThreePhase(loaded.Model, request.Bus, request.Objective, f0Hz: loaded.Model.FrequencyHz);
    }, HttpContext.RequestAborted).ConfigureAwait(false);

    return new FaultResponse(loaded.Id, request.Bus, request.Objective, duty.IkppKa, duty.PeakIpKa, duty.BreakingIbKa,
        duty.ThermalIthKa, duty.Kappa, duty.RoverX, BuildEvidence.Current, loaded.CaseSha256);
```

A request with `bus` 0 never reaches GridSim:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Bus": [
      "The field Bus must be between 1 and 2147483647."
    ]
  },
  "traceId": "00-b6d50935d054dd89d03f5fdb194d3bce-5e7013563fbf46c2-00"
}
```

and a valid one answers the duty:

```json
{
  "case": "case9",
  "bus": 5,
  "objective": "Maximum",
  "ikppKa": 1.4683989584292976,
  "peakIpKa": 4.1437878182061025,
  "breakingIbKa": 1.4683989584292976,
  "thermalIthKa": 1.488152664878893,
  "kappa": 1.9954389433686228,
  "roverX": 0.10501342238071013,
  "build": {
    "version": "2.1.174",
    "commit": "ffe9f8a2",
    "buildHash": "99EA5272E59B0AF9EF6F26F11D0E643F5C679D8218DA6177093E193D8824A245",
    "buildStatus": "UNSUPPORTED BUILD",
    "simdTier": "Avx256"
  },
  "caseSha256": "08ff2c3a8d510502dacf8bae013b85b9023d5170027c759f27a31db5512d402f"
}
```

## Validation: what to check before GridSim

Check in the host what only the host can know: that a case is named, that it exists for this caller, that a bus id
exists in that case. Leave the physics to GridSim: an option outside its range is refused by the option itself, with a
message that names the rule (`An_option_GridSim_refuses_is_a_400_problem_naming_the_rule` pins it):

```json
{
  "type": "https://gridsim.example/problems/invalid-options",
  "title": "The study options are not valid.",
  "status": 400,
  "detail": "PowerFlowOptions.Tolerance must be a finite number above 0 and at most 0.01 pu. (Parameter 'Tolerance')\r\nActual value was 1.",
  "traceId": "00-6aebc3758c1b3c2042e70235da280ad7-218542bf3a9d262e-00"
}
```

## Numbers that keep their bits

System.Text.Json writes a `double` in its shortest round-trip form and parses it correctly rounded, so a number written
by the host and read by a client is the same IEEE 754 value: `1.0257883928440104` comes back as the double the solver
computed, not a neighbour. The sample proves it for every bus of case118 (`Json_numbers_round_trip_to_the_same_bits_as_the_in_process_solve`).
The format is culture-independent, so a server whose culture writes commas still writes `1.04`. The sample pins the
invariant culture at start-up anyway, for anything the host formats itself.

Do not format GridSim numbers with `ToString()` or `"F6"` on the way out: that rounds them, and a client can then never
reproduce the result hash. If a number must be text, write it with `ToString("R", CultureInfo.InvariantCulture)`, the
form the CLI and `gridsim rpc` use.

The one thing System.Text.Json refuses by default is a non-finite double, and GridSim results carry them on purpose: an
infinite reactive limit, a NaN that marks a value not computed (`Iec60909.Duty.PeakRoverX` under method B). The sample
writes them as the strings `"NaN"`, `"Infinity"` and `"-Infinity"`, the CLI's spelling, for both minimal APIs and MVC:

```csharp
public static void Configure(JsonSerializerOptions options)
{
    ArgumentNullException.ThrowIfNull(options);
    options.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
    options.Converters.Add(new JsonStringEnumConverter());
```

## Problem details

`AddProblemDetails`, `UseExceptionHandler` and one `IExceptionHandler` turn every library exception into an RFC 9457
problem. Each problem carries a `type` a client can switch on; the `detail` is the library's message:

```csharp
public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken cancellationToken)
{
    if (Classify(exception) is not { } c) return false;
    Log.Refused(log, exception, c.Type);
    http.Response.StatusCode = c.Status;
    if (exception is SolveCapacityException) http.Response.Headers.RetryAfter = "5";
    return await problems.TryWriteAsync(new ProblemDetailsContext
    {
        HttpContext = http,
        Exception = exception,
        ProblemDetails = new ProblemDetails
        {
            Status = c.Status,
            Type = c.Type,
            Title = c.Title,
            // The library's messages name the field and the rule; they never carry a file path for in-memory input.
            Detail = exception.Message,
        },
    }).ConfigureAwait(false);
```

A non-converged solve is not an exception, so the handler never sees it. The route answers it 422 itself, with the state
attached under `result` and marked as not a solution:

```csharp
public static IResult Answer(PowerFlowResponse response)
{
    ArgumentNullException.ThrowIfNull(response);
    if (response.Converged) return TypedResults.Ok(response);
    return Problem(StatusCodes.Status422UnprocessableEntity, GridSimExceptionHandler.Types.NotConverged,
        "The power flow did not converge.",
        $"{response.Status} after {response.Iterations} iterations; the attached state is not a solution.",
        new Dictionary<string, object?> { ["result"] = response });
```

The first 700 bytes of such an answer (case300 from a flat start with one iteration allowed):

```text
{"type":"https://gridsim.example/problems/not-converged","title":"The power flow did not converge.","status":422,"detail":"MaxIterations after 1 iterations; the attached state is not a solution.","result":{"case":"case300","converged":false,"status":"MaxIterations","iterations":1,"maxMismatchPu":15.728188037155949,"totalLossMw":93.86399443512941,"totalLossMvar":-3964.477380873195,"buses":[{"id":1,"vmPu":1.0155576754212512,"vaDeg":10.37681184259468,"pInjMw":-32.903062548172585,"qInjMvar":-240.90274934848682},{"id":2,"vmPu":1.0174062731713716,"vaDeg":11.047716423013096,"pInjMw":-41.59308169082612,"qInjMvar":-300.01932863073273},{"id":3,"vmPu":1.0065308647457167,"vaDeg":10.611317792228737,"pInj
```

An unknown case:

```json
{
  "type": "https://gridsim.example/problems/unknown-case",
  "title": "Unknown case.",
  "status": 404,
  "detail": "No case 'nope' is loaded for this caller.",
  "traceId": "00-6e58959a69ca7e55c2367a02490c012d-f70d16ec6c1d0f52-00"
}
```

| Status | `type` (suffix) | From |
|---|---|---|
| 400 | `invalid-case` | `InvalidDataException`, `FormatException`, an unsupported file type |
| 400 | `invalid-options` | `ArgumentException`, a missing case name |
| 401 | (none) | No or a wrong `X-Api-Key` with tenants configured |
| 403 | `licence` | `LicenceException` |
| 404 | `unknown-case` | A case id this caller has not loaded |
| 409 | `invalid-case` | A reproduction against a case with another identity |
| 413 | `too-large` | An upload over `MaxUploadBytes` |
| 422 | `not-converged` | `Converged` false, or an infeasible dispatch |
| 429 | (none) | The rate limiter |
| 503 | `busy` | Every solve slot taken (with `Retry-After`), or the job queue full |
| 504 | `timeout` | The solve deadline, or the parse deadline |

## See also

- [Chapter 5, The error contract](<0005 The error contract.md>)
- [Chapter 11, Provenance and reproducing a result](<0011 Provenance and reproducing a result.md>)
