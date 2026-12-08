using System.Net.ServerSentEvents;
using GridSim.Core.Analysis;
using GridSim.Core.Licensing;
using GridSim.Core.PowerFlow;
using GridSimSample.Jobs;
using GridSimSample.OutOfProcess;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace GridSimSample;

/// <summary>The minimal-API surface of the sample: cases, power flow, uploads, reproduction, background N-1 jobs,
/// DC OPF and the out-of-process power flow.</summary>
public static class StudyEndpoints
{
    /// <summary>Map every route under <c>/api</c>.</summary>
    public static RouteGroupBuilder MapGridSimApi(this IEndpointRouteBuilder app)
    {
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
    }

    /// <summary>What this host is: the GridSim build, its tier and status, and the licence in force.</summary>
    public static Ok<AboutResponse> About(LicenceGate licence) =>
        TypedResults.Ok(new AboutResponse(BuildEvidence.Current, licence.Describe()));

    /// <summary>The answer to GET /api/about.</summary>
    public sealed record AboutResponse(BuildEvidence Build, string Licence);

    // ---- power flow -----------------------------------------------------------------------------------------------

    /// <summary>
    /// POST /api/pf: solve a case. 200 with the solved state and its evidence when it converged; 422 with the same body
    /// as a problem's extension when it did not (the state is not a solution and is marked so); 404 for an unknown case.
    /// </summary>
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
    }

    /// <summary>200 for a converged solve; 422 with the unconverged state attached for anything else.</summary>
    public static IResult Answer(PowerFlowResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Converged) return TypedResults.Ok(response);
        return Problem(StatusCodes.Status422UnprocessableEntity, GridSimExceptionHandler.Types.NotConverged,
            "The power flow did not converge.",
            $"{response.Status} after {response.Iterations} iterations; the attached state is not a solution.",
            new Dictionary<string, object?> { ["result"] = response });
    }

    /// <summary>POST /api/cases (multipart, field <c>file</c>): import a case and return its id, size and identity.</summary>
    public static async Task<Ok<UploadResponse>> Upload(IFormFile file, HttpContext http, CaseImporter importer)
    {
        LoadedCase loaded = await importer.ImportAsync(TenantMiddleware.Of(http), file, http.RequestAborted).ConfigureAwait(false);
        return TypedResults.Ok(new UploadResponse(loaded.Id, loaded.Model.BusCount, loaded.Model.Branches.Count, loaded.CaseSha256));
    }

    /// <summary>The answer to an upload.</summary>
    public sealed record UploadResponse(string Case, int Buses, int Branches, string CaseSha256);

    /// <summary>The answer to a reproduction: whether today's run gave the recorded bits.</summary>
    public sealed record ReproduceResponse(bool Match, bool SameBuild, string RecordedResultSha256, string ResultSha256,
        BuildEvidence RecordedBuild, BuildEvidence Build);

    /// <summary>
    /// POST /api/pf/reproduce: run a recorded request again and compare the result hash with the recorded one. The case
    /// must be loaded and have the recorded identity, or the answer is 409: a different case can never "match".
    /// </summary>
    public static async Task<IResult> Reproduce(EvidenceBlock recorded, HttpContext http, CaseLibrary cases,
        PowerFlowService solver, SolveGate gate)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        LoadedCase? loaded = recorded.Request.Case is { } id ? cases.Find(TenantMiddleware.Of(http), id) : null;
        if (loaded is null)
            return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase, "Unknown case.",
                "Upload the recorded case again first.");
        if (loaded.CaseSha256 != recorded.CaseSha256)
            return Problem(StatusCodes.Status409Conflict, GridSimExceptionHandler.Types.InvalidCase, "Not the recorded case.",
                $"The recorded case identity is {recorded.CaseSha256}; this host holds {loaded.CaseSha256}.");
        PowerFlowResponse now = await gate.RunAsync(
            ct => PowerFlowResponse.From(loaded, recorded.Request, solver.Solve(loaded, PowerFlowService.OptionsFor(recorded.Request, ct))),
            http.RequestAborted).ConfigureAwait(false);
        return TypedResults.Ok(new ReproduceResponse(now.Evidence.ResultSha256 == recorded.ResultSha256,
            now.Evidence.Build.BuildHash == recorded.Build.BuildHash, recorded.ResultSha256, now.Evidence.ResultSha256,
            recorded.Build, now.Evidence.Build));
    }

    // ---- DC OPF ---------------------------------------------------------------------------------------------------

    /// <summary>A DC OPF request.</summary>
    public sealed record DcOpfRequest(string? Case, bool EnforceLineLimits = true, bool ComputePrices = false);

    /// <summary>POST /api/dcopf: the security-constrained DC dispatch, with nodal prices on request.</summary>
    public static async Task<IResult> DcOpf(DcOpfRequest request, HttpContext http, CaseLibrary cases, LicenceGate licence, SolveGate gate)
    {
        LoadedCase? loaded = request.Case is { } id ? cases.Find(TenantMiddleware.Of(http), id) : null;
        if (loaded is null)
            return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase, "Unknown case.", null);
        DcOptimalPowerFlow.DcOpfResult result = await gate.RunAsync(_ =>
        {
            licence.Enforce(loaded.Model.BusCount, loaded.Bundled);
            return DcOptimalPowerFlow.Solve(loaded.Model,
                new DcOptimalPowerFlow.DcOpfOptions { EnforceLineLimits = request.EnforceLineLimits, ComputePrices = request.ComputePrices });
        }, http.RequestAborted).ConfigureAwait(false);
        return result.Feasible
            ? TypedResults.Ok(result)
            : Problem(StatusCodes.Status422UnprocessableEntity, GridSimExceptionHandler.Types.NotConverged,
                "The dispatch is not feasible.", result.SolverFailure, new Dictionary<string, object?> { ["result"] = result });
    }

    // ---- background N-1 -------------------------------------------------------------------------------------------

    /// <summary>The answer to a job request and to a status poll.</summary>
    public sealed record JobResponse(string Id, JobState State, int Done, int Total, string? Error,
        IReadOnlyList<OutageResult?>? Results);

    /// <summary>POST /api/jobs/n1: queue an N-1 branch screen; 202 with the job's address.</summary>
    public static IResult StartN1(PowerFlowRequest request, HttpContext http, CaseLibrary cases, JobBoard queue)
    {
        LoadedCase? loaded = request.Case is { } id ? cases.Find(TenantMiddleware.Of(http), id) : null;
        if (loaded is null)
            return Problem(StatusCodes.Status404NotFound, GridSimExceptionHandler.Types.UnknownCase, "Unknown case.", null);
        var job = new ContingencyJob(Guid.NewGuid().ToString("N"), loaded, ContingencyAnalysis.InServiceBranchIndices(loaded.Model).Length);
        if (!queue.TryEnqueue(job))
        {
            job.Dispose();
            return Problem(StatusCodes.Status503ServiceUnavailable, GridSimExceptionHandler.Types.Busy, "The study queue is full.", null);
        }
        return TypedResults.Accepted($"/api/jobs/{job.Id}", Status(job, withResults: false));
    }

    private static JobResponse Status(ContingencyJob job, bool withResults) =>
        new(job.Id, job.State, job.Done, job.Total, job.Error, withResults ? job.Results : null);

    /// <summary>GET /api/jobs/{id}: the job's state, and its results once it has completed.</summary>
    public static IResult JobStatus(string id, JobBoard queue) =>
        queue.Find(id) is { } job
            ? TypedResults.Ok(Status(job, withResults: job.State == JobState.Completed))
            : TypedResults.NotFound();

    /// <summary>GET /api/jobs/{id}/events: the job's progress as Server-Sent Events, one event per screened outage.</summary>
    public static IResult JobEvents(string id, JobBoard queue, HttpContext http)
    {
        if (queue.Find(id) is not { } job) return TypedResults.NotFound();
        return TypedResults.ServerSentEvents(Events(job, http.RequestAborted));

        static async IAsyncEnumerable<SseItem<JobProgress>> Events(ContingencyJob job,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (JobProgress p in job.EventsAsync(ct).ConfigureAwait(false))
                yield return new SseItem<JobProgress>(p, p.Outage is null ? "state" : "outage");
        }
    }

    /// <summary>DELETE /api/jobs/{id}: cancel a job; the outage in flight stops at its next Newton step.</summary>
    public static IResult CancelJob(string id, JobBoard queue)
    {
        if (queue.Find(id) is not { } job) return TypedResults.NotFound();
        job.Cancellation.Cancel();
        return TypedResults.Accepted($"/api/jobs/{id}");
    }

    // ---- out of process -------------------------------------------------------------------------------------------

    /// <summary>POST /api/rpc/pf: the same power flow, solved by the gridsim rpc host the broker owns.</summary>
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
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static IResult Problem(int status, string type, string title, string? detail, IDictionary<string, object?>? extensions = null) =>
        TypedResults.Problem(new ProblemDetails
        {
            Status = status,
            Type = type,
            Title = title,
            Detail = detail,
            Extensions = extensions ?? new Dictionary<string, object?>(),
        });
}
