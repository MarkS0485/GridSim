# 5. The error contract

GridSim fails loud: a non-converged, invalid or unsupported request never comes back as a number that looks like success.
This chapter states the library's contract before any HTTP is involved, what comes back as a status and what is thrown,
so a host can map each case to one answer. Chapter 7 shows the mapping to problem details.

## Status, not exception: an answer that is not a solution

A power flow that does not converge is a **result**, not an exception. `PowerFlowResult.Status` says which way it ended:

| `PowerFlowStatus` | Meaning | `Converged` |
|---|---|---|
| `Converged` | Met the tolerance; every value is finite. | true |
| `MaxIterations` | Reached the iteration cap, or the reactive-limit loop reached its pass cap with buses still switching. The state is finite but not a solution. | false |
| `NonFinite` | A NaN or infinity appeared: the linear solve diverged. | false |
| `Diverged` | The mismatch rose above `DivergeLimitPu` and above its starting value. | false |

`NewtonRetry` (`NotTried`, `Converged`, `DidNotConverge`, `Rejected`, `Unavailable`) says whether the automatic retry from
a DC start ran and how it ended. Study functions follow the same rule: an outage whose solve does not converge is a
`ContingencyResult` with `Converged` false (and never `Secure`); an infeasible dispatch is a `DcOpfResult` with
`Feasible` false and `SolverFailure` set.

A host decides how to answer such a result; the sample answers 422 with the marked state attached, never 200.

## Exceptions: input GridSim refuses

| Thrown | When | Example message |
|---|---|---|
| `ArgumentOutOfRangeException` (an `ArgumentException`) | An option set outside its range, as it is set | `PowerFlowOptions.Tolerance must be a finite number above 0 and at most 0.01 pu.` |
| `ArgumentException` | A study argument that names nothing real: an out-of-service branch as an outage, an unknown enum value | `branch 3 (4-5) is out of service: removing it is not an outage.` |
| `InvalidDataException` | A case file that cannot be read as what it claims to be | `MATPOWER case 'x' has no reference (type 3) bus  -  the power flow would be singular.` |
| `FormatException` and its subclasses | Text that does not parse | |
| `LicenceException` | `LicenceGate.Enforce` refused a case over the licence's bus limit | `This network has 2,869 buses; your Personal licence allows 1,500. ...` |
| `InvalidOperationException` | A caller bug: two threads in one engine | `SteadyStateSolver is not thread-safe: a Solve call is already in progress on this instance. ...` |
| `OperationCanceledException` | The token in `PowerFlowOptions.Cancellation`, or a study's `CancellationToken`, was cancelled | |

Format- and study-specific exceptions derive from these or from `Exception` with a name that says what failed
(`SclFormatException`, `DgsFormatException`, `CgmesStudyInputException`, `UserModelException`, `PluginRefusedException`,
`ForwardInferenceException` for a dated input newer than the horizon, `NonConvergedStateException` where a study needs
a converged base case and did not get one). Their messages name the field, the row or the rule, and are safe to show to
the caller who sent the input: GridSim's readers do not put file paths into messages about in-memory text.

## Cancellation

`PowerFlowOptions.Cancellation` is checked at the top of every Newton iteration, so a solve stops within one iteration of
the token being cancelled. The parallel screens pass their token to `Parallel.For` and to every outage's options, so a
cancelled screen stops the outage in flight as well as the next one. A cancelled solve throws
`OperationCanceledException`; it never returns a partial result.

The readers do not take a token. A host that must bound a parse runs it on a pool thread and stops waiting at its
deadline (chapter 9).

## Refusals by the host

Some refusals are the host's, not the library's, and a host should make them before any GridSim call: an unknown case
id, a missing field, a request over the concurrency cap, an upload over the size limit, a caller without the right
tenant. The sample answers them 404, 400, 503, 413 and 401.

## The whole contract in one place

The sample keeps the mapping in one function, so the library contract and the HTTP contract are read side by side:

```csharp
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
```

Anything not in the table is not caught: it is a defect, and ASP.NET Core answers it 500 through the standard exception
handler, with the details in the log and none in the response.

## Pitfalls

- **Catching `Exception` around a solve and answering 200.** A non-converged result is not an exception, so a catch-all
  does not even see it. Test `Converged` on every result.
- **Retrying on `ArgumentException`.** The same input fails the same way; it is the caller's to fix.
- **Swallowing `OperationCanceledException`.** A cancelled solve has no result. Answer the timeout, or nothing if the
  client has gone.

## See also

- [Chapter 7, Requests, JSON and problem details](<0007 Requests, JSON and problem details.md>)
- [User manual ch. 30, Troubleshooting](<../manual/0030 Troubleshooting.md>)
- [Technical ch. 3, Power flow](<../technical/0003 Power flow.md>)
