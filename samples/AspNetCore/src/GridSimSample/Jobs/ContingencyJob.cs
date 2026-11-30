using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GridSim.Core.Analysis;

namespace GridSimSample.Jobs;

/// <summary>Where a background study is.</summary>
public enum JobState
{
    /// <summary>Accepted, waiting for a worker.</summary>
    Queued,
    /// <summary>A worker is screening outages.</summary>
    Running,
    /// <summary>Every outage was screened.</summary>
    Completed,
    /// <summary>Cancelled by the client or by shutdown.</summary>
    Cancelled,
    /// <summary>The study threw; <see cref="ContingencyJob.Error"/> says why.</summary>
    Failed,
}

/// <summary>One screened outage, as a client sees it.</summary>
public sealed record OutageResult(int Branch, string Outage, bool Converged, bool Secure, double MaxBranchLoadingPercent,
    double MinVm, double MaxVm, IReadOnlyList<string> Violations)
{
    /// <summary>Project a GridSim contingency result.</summary>
    public static OutageResult From(int branch, ContingencyResult r) =>
        new(branch, r.Outage, r.Converged, r.Secure, r.MaxBranchLoadingPercent, r.MinVm, r.MaxVm, r.Violations);
}

/// <summary>A progress event: how far the screen is, and the outage just finished (null for a state change).</summary>
public sealed record JobProgress(string JobId, JobState State, int Done, int Total, OutageResult? Outage);

/// <summary>
/// An N-1 branch screen running in the background. Results land in fixed slots by outage position, so the finished list
/// is in branch order whatever order the worker threads finished in: the same list, value for value, that
/// <see cref="ContingencyAnalysis.ScreenBranchesParallel"/> returns.
/// </summary>
public sealed class ContingencyJob(string id, LoadedCase loaded, int total) : IDisposable
{
    private readonly ConcurrentQueue<JobProgress> _log = new();
    private readonly SemaphoreSlim _signal = new(0);
    private int _done;

    /// <summary>The job id.</summary>
    public string Id { get; } = id;

    /// <summary>The case being screened.</summary>
    public LoadedCase Case { get; } = loaded;

    /// <summary>The current state.</summary>
    public JobState State { get; private set; } = JobState.Queued;

    /// <summary>Why the job failed, when it did.</summary>
    public string? Error { get; private set; }

    /// <summary>One slot per outage, in branch order; null until that outage is screened.</summary>
    public IReadOnlyList<OutageResult?> Results => _results;

    private readonly OutageResult?[] _results = new OutageResult?[total];

    /// <summary>Outages screened so far.</summary>
    public int Done => Volatile.Read(ref _done);

    /// <summary>Outages in the screen.</summary>
    public int Total => _results.Length;

    /// <summary>Cancelled by DELETE /api/jobs/{id}; host shutdown cancels through the worker's own token.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    internal void SetState(JobState state, string? error = null)
    {
        State = state;
        Error = error;
        Publish(new JobProgress(Id, state, Done, Total, null));
    }

    internal void Record(int slot, OutageResult result)
    {
        _results[slot] = result;
        int done = Interlocked.Increment(ref _done);
        Publish(new JobProgress(Id, JobState.Running, done, Total, result));
    }

    private void Publish(JobProgress p)
    {
        _log.Enqueue(p);
        _signal.Release();
    }

    /// <summary>Every event from the first, then each new one as it happens, until the job ends.</summary>
    public async IAsyncEnumerable<JobProgress> EventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        int seen = 0;
        while (true)
        {
            JobProgress[] snapshot = _log.ToArray();
            for (; seen < snapshot.Length; seen++)
            {
                yield return snapshot[seen];
                if (snapshot[seen].State is JobState.Completed or JobState.Cancelled or JobState.Failed) yield break;
            }
            await _signal.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _signal.Dispose();
        Cancellation.Dispose();
    }
}
