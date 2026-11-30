using GridSim.Core.Licensing;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace GridSimSample;

/// <summary>
/// Maps the GridSim library's error contract onto RFC 9457 problem details. The library throws for input it refuses
/// and for a licence that does not cover a case; it never throws for a solve that does not converge (that is a result,
/// answered 422 by the endpoint). Every problem carries a stable <c>type</c> a client can switch on, and no detail ever
/// contains a server path.
/// </summary>
public sealed class GridSimExceptionHandler(IProblemDetailsService problems, ILogger<GridSimExceptionHandler> log) : IExceptionHandler
{
    /// <summary>The problem type URIs this host answers with.</summary>
    public static class Types
    {
        public const string InvalidCase = "https://gridsim.example/problems/invalid-case";
        public const string InvalidOptions = "https://gridsim.example/problems/invalid-options";
        public const string Licence = "https://gridsim.example/problems/licence";
        public const string Busy = "https://gridsim.example/problems/busy";
        public const string Timeout = "https://gridsim.example/problems/timeout";
        public const string NotConverged = "https://gridsim.example/problems/not-converged";
        public const string UnknownCase = "https://gridsim.example/problems/unknown-case";
        public const string TooLarge = "https://gridsim.example/problems/too-large";
    }

    /// <summary>The status, type and title for an exception, or null for one this handler does not own.</summary>
    public static (int Status, string Type, string Title)? Classify(Exception ex) => ex switch
    {
        InvalidDataException or FormatException => (StatusCodes.Status400BadRequest, Types.InvalidCase, "The case could not be read."),
        ArgumentException => (StatusCodes.Status400BadRequest, Types.InvalidOptions, "The study options are not valid."),
        LicenceException => (StatusCodes.Status403Forbidden, Types.Licence, "The licence does not cover this case."),
        SolveCapacityException => (StatusCodes.Status503ServiceUnavailable, Types.Busy, "The server is busy."),
        SolveTimeoutException or TimeoutException => (StatusCodes.Status504GatewayTimeout, Types.Timeout, "The study ran out of time."),
        UploadTooLargeException => (StatusCodes.Status413PayloadTooLarge, Types.TooLarge, "The case file is too large."),
        OutOfProcess.RpcException { Kind: "licence-refused" } => (StatusCodes.Status403Forbidden, Types.Licence, "The licence does not cover this case."),
        OutOfProcess.RpcException { Kind: "bad-argument" or "case-load-failed" } => (StatusCodes.Status400BadRequest, Types.InvalidCase, "The rpc host refused the case."),
        OutOfProcess.RpcException => (StatusCodes.Status502BadGateway, Types.Busy, "The rpc host failed."),
        _ => null,
    };

    /// <inheritdoc />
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
    }
}
