using System.Diagnostics;

namespace GridSim.Core.Scheduling;

/// <summary>
/// experiment/accel-tier: one unit of bulk work for the <see cref="AcceleratorLane"/>. Like an <see cref="AnalysisJob"/>
/// it is a stable description run against whatever immutable frame it is posted with; unlike one it is never on the
/// cycle's critical path, never in the CPU core-ms budget, and may take many cycles to finish.
/// </summary>
public sealed class AcceleratorWork
{
    /// <summary>Stable identity: a newer post of the same id replaces a queued (not yet started) one.</summary>
    public required string Id { get; init; }

    /// <summary>Label for telemetry.</summary>
    public required string Name { get; init; }

    /// <summary>The work, on the lane's own thread. The token trips when the lane is disposed.</summary>
    public required Func<CycleContext, CancellationToken, object?> Run { get; init; }

    /// <summary>Optional hand-off on the lane thread after a completed run (e.g. promote flagged items into a CPU queue).
    /// Runs before the result is published, so a consumer that drains the result sees the hand-off done.</summary>
    public Action<CycleContext, object?>? OnCompleted { get; init; }
}

/// <summary>A finished accelerator run, stamped with the cycle of the frame it ran against (not the cycle that drains it).</summary>
public sealed record AcceleratorResult(
    string Id, string Name, long FrameCycle, JobOutcome Outcome, double ElapsedMs, object? Payload, string? Error);

/// <summary>
/// experiment/accel-tier: the low-priority bulk tier beside the scheduler's High and Low tiers. One dedicated worker thread
/// (below-normal priority) runs posted work in order against the frame each was posted with; the cycle never waits for it.
/// <para><b>Latest frame wins.</b> Posting work whose id is already queued and not started replaces the queued entry, so
/// a backlog of stale frames never builds up behind a slow run: when the worker frees up it takes the newest frame. A run
/// already in progress finishes on its own frame and its result says which (<see cref="AcceleratorResult.FrameCycle"/>),
/// the same labelling the resumable N-1 shards use (GR-339).</para>
/// <para>The device work itself (a GPU pair screen) mostly waits on the device, so the lane costs the CPU tiers little;
/// a CPU backend in the lane competes at below-normal priority.</para>
/// </summary>
public sealed class AcceleratorLane : IDisposable
{
    private readonly object _gate = new();
    private readonly LinkedList<(AcceleratorWork Work, CycleContext Ctx)> _queue = new();
    private readonly List<AcceleratorResult> _done = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _worker;
    private string? _running;
    private bool _disposed;

    /// <summary>Start the lane's worker.</summary>
    public AcceleratorLane(string name = "GridSim accelerator lane", ThreadPriority priority = ThreadPriority.BelowNormal)
    {
        _worker = new Thread(Loop) { IsBackground = true, Name = name, Priority = priority };
        _worker.Start();
    }

    /// <summary>Queue <paramref name="work"/> against <paramref name="ctx"/>'s frame; replaces a queued entry of the same id.</summary>
    public void Post(AcceleratorWork work, CycleContext ctx)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(ctx);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            for (LinkedListNode<(AcceleratorWork Work, CycleContext Ctx)>? n = _queue.First; n is not null; n = n.Next)
            {
                if (n.Value.Work.Id != work.Id) continue;
                n.Value = (work, ctx);
                return;
            }
            _queue.AddLast((work, ctx));
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Queued entries not yet started.</summary>
    public int Pending { get { lock (_gate) return _queue.Count; } }

    /// <summary>The id of the run in progress, or null when idle.</summary>
    public string? Running { get { lock (_gate) return _running; } }

    /// <summary>Take every result completed since the last drain (oldest first).</summary>
    public IReadOnlyList<AcceleratorResult> Drain()
    {
        lock (_gate)
        {
            if (_done.Count == 0) return Array.Empty<AcceleratorResult>();
            AcceleratorResult[] r = _done.ToArray();
            _done.Clear();
            return r;
        }
    }

    /// <summary>Block until the lane is idle with nothing queued, or the timeout passes (tests and orderly shutdown).</summary>
    public bool WaitIdle(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        lock (_gate)
        {
            while (_queue.Count > 0 || _running is not null)
            {
                TimeSpan left = timeout - sw.Elapsed;
                if (left <= TimeSpan.Zero) return false;
                Monitor.Wait(_gate, left);
            }
            return true;
        }
    }

    private void Loop()
    {
        CancellationToken ct = _stop.Token;
        while (true)
        {
            AcceleratorWork work;
            CycleContext ctx;
            lock (_gate)
            {
                while (_queue.Count == 0 && !_disposed) Monitor.Wait(_gate);
                if (_disposed) return;
                (work, ctx) = _queue.First!.Value;
                _queue.RemoveFirst();
                _running = work.Id;
            }

            var sw = Stopwatch.StartNew();
            JobOutcome outcome;
            object? payload = null;
            string? error = null;
            try
            {
                payload = work.Run(ctx, ct);
                work.OnCompleted?.Invoke(ctx, payload);
                outcome = JobOutcome.Completed;
            }
            catch (OperationCanceledException) { outcome = JobOutcome.Cancelled; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                outcome = JobOutcome.Faulted;
                error = $"{ex.GetType().Name}: {ex.Message}";
            }
            sw.Stop();

            lock (_gate)
            {
                _done.Add(new AcceleratorResult(work.Id, work.Name, ctx.CycleIndex, outcome, sw.Elapsed.TotalMilliseconds, payload, error));
                _running = null;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Stop the worker: a run in progress is cancelled through its token, queued work is dropped.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _queue.Clear();
            Monitor.PulseAll(_gate);
        }
        _stop.Cancel();
        // A run that ignores its token past the join keeps its (still valid) token source; only a joined worker lets go of it.
        if (_worker.Join(TimeSpan.FromSeconds(30))) _stop.Dispose();
    }
}
