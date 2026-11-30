# 8. Long-running studies

A case9 power flow answers inside a request. An N-1 screen of a national model, a hosting-capacity sweep or a dynamics
study does not. This chapter shows the sample's two tools: a gate that bounds every inline solve by cores and by time, and
a background queue whose jobs stream their progress to the client as Server-Sent Events, with cancellation all the way
down to the Newton iteration.

## Inline solves: the gate

Every inline study runs through `SolveGate`. It takes a slot or refuses at once (503, never a queue that grows without
bound), runs the work on a pool thread, and gives the work a token that is the request's own token linked to a deadline:

```csharp
public async Task<T> RunAsync<T>(Func<CancellationToken, T> work, CancellationToken requestAborted)
{
    if (!_slots.Wait(0, CancellationToken.None)) throw new SolveCapacityException(options.Value.MaxConcurrentSolves);
    try
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        deadline.CancelAfter(options.Value.SolveTimeout);
        try
        {
            return await Task.Run(() => work(deadline.Token), deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            throw new SolveTimeoutException(options.Value.SolveTimeout);
        }
    }
    finally
    {
        _slots.Release();
```

The token reaches GridSim through `PowerFlowOptions.Cancellation`, checked at every Newton iteration, so both a client
that disconnects and a solve that overruns stop the computation itself, not only the wait for it. The sample tests the
deadline end to end (`A_solve_past_its_deadline_is_cancelled_and_answered_504`) and the refusal
(`Solve_gate_refuses_at_once_when_every_slot_is_busy`).

**How many slots.** A Newton solve runs on one core. `MaxConcurrentSolves` defaults to `Environment.ProcessorCount`, which
in a container is the CPU limit the runtime sees. More slots than cores only makes every solve slower; fewer leaves cores
for the thread pool, Kestrel and the background worker.

## Background studies: queue, worker, progress

`POST /api/jobs/n1` creates a job, puts it on a bounded `Channel`, and answers 202 with the job's address:

```csharp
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
```

```json
{
  "id": "742b077fdc3a41cba97f83a5049bf9f2",
  "state": "Queued",
  "done": 0,
  "total": 20,
  "error": null,
  "results": null
}
```

A `BackgroundService` drains the channel. Inside a job, the outages are screened in parallel, one solver per worker thread
from a `ThreadLocal`, each result written into its own slot by position, and the token passed both to the loop and to every
outage's options:

```csharp
public static void Run(ContingencyJob job, LicenceGate licence, int maxDegreeOfParallelism, CancellationToken stopping)
{
    ArgumentNullException.ThrowIfNull(job);
    ArgumentNullException.ThrowIfNull(licence);
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, job.Cancellation.Token);
    CancellationToken ct = linked.Token;
    licence.Enforce(job.Case.Model.BusCount, job.Case.Bundled);
    job.SetState(JobState.Running);
    int[] branches = ContingencyAnalysis.InServiceBranchIndices(job.Case.Model);
    // The token reaches every Newton step as well as the loop: a cancel stops the outage in flight, not only the next one.
    PowerFlowOptions studyOptions = ContingencyAnalysis.StudyOptions with { Cancellation = ct };
    using var solver = new ThreadLocal<IPowerFlowSolver>(() => ContingencyAnalysis.CreateStudySolver(job.Case.Model));
    Parallel.For(0, branches.Length,
        new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = ct },
        k =>
        {
            ContingencyResult r = ContingencyAnalysis.ScreenOutage(job.Case.Model, [branches[k]], solver.Value!, studyOptions);
            job.Record(k, OutageResult.From(branches[k], r));
        });
    job.SetState(JobState.Completed);
```

Writing results into fixed slots is what keeps a parallel screen deterministic: the list is in branch order whatever order
the threads finish in. It is the pattern of GridSim's own `ContingencyAnalysis.ScreenBranchesParallel`, and the sample
proves the two give the same numbers, bit for bit, outage by outage
(`N1_job_streams_progress_and_ends_with_the_results_of_the_core_parallel_screen`).

## Streaming progress with Server-Sent Events

Each job keeps an append-only log of progress events and a signal. `GET /api/jobs/{id}/events` replays the log from the
start and then follows it, so a client that connects late, or reconnects, sees every event:

```csharp
public static IResult JobEvents(string id, JobBoard queue, HttpContext http)
{
    if (queue.Find(id) is not { } job) return TypedResults.NotFound();
    return TypedResults.ServerSentEvents(Events(job, http.RequestAborted));

    static async IAsyncEnumerable<SseItem<JobProgress>> Events(ContingencyJob job,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (JobProgress p in job.EventsAsync(ct).ConfigureAwait(false))
            yield return new SseItem<JobProgress>(p, p.Outage is null ? "state" : "outage");
```

The whole stream of a case14 N-1 (20 outages), as `curl -N` prints it:

```text
event: state
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":0,"total":20,"outage":null}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":1,"total":20,"outage":{"branch":14,"outage":"7-9","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":2,"total":20,"outage":{"branch":10,"outage":"6-11","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":3,"total":20,"outage":{"branch":2,"outage":"2-3","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":0.9537568147078102,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":4,"total":20,"outage":{"branch":8,"outage":"4-9 (tx)","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":5,"total":20,"outage":{"branch":6,"outage":"4-5","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":6,"total":20,"outage":{"branch":4,"outage":"2-5","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":7,"total":20,"outage":{"branch":12,"outage":"6-13","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":0.9979794271235638,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":8,"total":20,"outage":{"branch":15,"outage":"9-10","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":9,"total":20,"outage":{"branch":11,"outage":"6-12","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":10,"total":20,"outage":{"branch":7,"outage":"4-7 (tx)","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":12,"total":20,"outage":{"branch":3,"outage":"2-4","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.0070956248964265,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":11,"total":20,"outage":{"branch":5,"outage":"3-4","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":13,"total":20,"outage":{"branch":9,"outage":"5-6 (tx)","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":0.9937187939811947,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":14,"total":20,"outage":{"branch":18,"outage":"12-13","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":15,"total":20,"outage":{"branch":16,"outage":"9-14","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":0.9968700797525916,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":16,"total":20,"outage":{"branch":1,"outage":"1-5","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.0018319899597017,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":17,"total":20,"outage":{"branch":19,"outage":"13-14","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":18,"total":20,"outage":{"branch":17,"outage":"10-11","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":19,"total":20,"outage":{"branch":0,"outage":"1-2","converged":false,"secure":false,"maxBranchLoadingPercent":0,"minVm":0,"maxVm":0,"violations":["no solution"]}}

event: outage
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Running","done":20,"total":20,"outage":{"branch":13,"outage":"7-8","converged":true,"secure":false,"maxBranchLoadingPercent":0,"minVm":1.01,"maxVm":1.09,"violations":["overvoltage 1.090 p.u."]}}

event: state
data: {"jobId":"742b077fdc3a41cba97f83a5049bf9f2","state":"Completed","done":20,"total":20,"outage":null}
```

Server-Sent Events are plain HTTP: they pass proxies, they need no client library in a browser (`EventSource`), and
`curl -N` reads them. A host that already uses SignalR can publish the same `JobProgress` records to a hub group per job
instead; the job's log and the worker do not change.

## Cancellation

`DELETE /api/jobs/{id}` cancels the job's token. The worker's linked token is cancelled with it, `Parallel.For` stops
handing out outages, and the outage in flight stops at its next Newton iteration through its options. The job ends
`Cancelled` (`A_cancelled_job_stops_with_OperationCanceledException`). Host shutdown cancels the worker's
`stoppingToken`, which is linked into every running job the same way.

## Concurrency and cores

The sample runs one job at a time and gives it `MaxConcurrentSolves` threads. That is the right shape for one server: a
screen already uses every core it is given, so two screens at once finish no sooner than two in turn. Scale out by running
more instances behind the queue (a durable queue in place of the in-memory `Channel`), not by running more jobs per
instance.

GridSim's parallel studies take an explicit degree of parallelism (`maxDegreeOfParallelism`, `HostingStudy.Threads`).
Pass it: the default of every core is right for a command-line run and wrong for a web host whose request threads share
those cores.

## Limits

- The readers (MATPOWER, RAW, CGMES) do not take a cancellation token; a parse is bounded by a deadline on the wait
  (chapter 9).
- The sample's job board is in memory: jobs do not survive a restart. A production host keeps jobs and results in its
  own store.

## See also

- [Chapter 12, Performance and memory](<0012 Performance and memory.md>)
- [Chapter 18, Driving studies and streaming](<0018 Driving studies and streaming.md>)
- [User manual ch. 11, Contingency analysis](<../manual/0011 Contingency analysis.md>)
