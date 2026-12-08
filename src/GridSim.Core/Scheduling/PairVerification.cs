using GridSim.Core.Abstractions;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSim.Core.Scheduling;

/// <summary>One screened pair waiting for its AC verdict, keyed by branch identity so it survives index shifts between
/// the frame it was screened on and the frame it is verified on (R288's rule for the N-1 shards).</summary>
public sealed record PairCandidate(
    long ScreenedOnCycle, int FirstBranch, int SecondBranch, PairStatus Status, double DcWorstLoadingPct)
{
    internal AnalysisJobLibrary.BranchKey FirstKey { get; init; }
    internal AnalysisJobLibrary.BranchKey SecondKey { get; init; }
}

/// <summary>An AC verdict on a screened pair.</summary>
public sealed record PairVerdict(PairCandidate Candidate, ContingencyResult Ac);

/// <summary>
/// experiment/accel-tier: the hand-off from the accelerator lane (the DC pair screen, millions of pairs) to the CPU Low tier
/// (full AC solves of the few that matter). Thread-safe. The lane replaces the whole set on each completed screen (a newer
/// screen supersedes an older one; pairs already verified are not re-queued until a newer screen flags them again), and the
/// Low job takes the worst first.
/// </summary>
public sealed class PairVerificationBacklog
{
    private readonly object _gate = new();
    private readonly int _capacity;
    // #811: held in REVERSE order (worst DC loading LAST), so a take and a return work at the end of the list in O(1);
    // taking from the front shifted every remaining pair, O(N^2) over a drain of up to 100,000 pairs under the lock.
    private List<PairCandidate> _pending = new();
    private readonly List<PairVerdict> _verdicts = new();

    /// <param name="capacity">The most pairs kept from one screen (the worst ones). A screen of a large network can flag
    /// hundreds of thousands; the AC tier will not reach them all in a cycle, and the worst are the ones that matter.</param>
    public PairVerificationBacklog(int capacity = 100_000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    /// <summary>Pairs waiting for an AC solve.</summary>
    public int Pending { get { lock (_gate) return _pending.Count; } }

    /// <summary>The cycle of the screen the pending set came from, or -1 before the first screen.</summary>
    public long ScreenCycle { get; private set; } = -1;

    /// <summary>Replace the pending set with the findings of a newer screen (ignored if it is older than the current one).</summary>
    public void Offer(GridModel screenedModel, long cycle, PairScreenResult screen)
    {
        ArgumentNullException.ThrowIfNull(screenedModel);
        ArgumentNullException.ThrowIfNull(screen);
        AnalysisJobLibrary.BranchKey[] keys = AnalysisJobLibrary.BranchKey.ForEach(screenedModel);
        var list = screen.Findings
            .OrderByDescending(f => f.Status == PairStatus.Islanded ? double.PositiveInfinity : f.WorstLoadingPct)
            .ThenBy(f => f.First).ThenBy(f => f.Second)
            .Take(_capacity)
            .Select(f => new PairCandidate(cycle, f.FirstBranch, f.SecondBranch, f.Status, f.WorstLoadingPct)
                { FirstKey = keys[f.FirstBranch], SecondKey = keys[f.SecondBranch] })
            .ToList();
        list.Reverse();   // #811: the worst pair at the end, where Take reads it
        lock (_gate)
        {
            if (cycle < ScreenCycle) return;
            ScreenCycle = cycle;
            _pending = list;
        }
    }

    /// <summary>Take the next (worst) pair, or null when none is waiting.</summary>
    internal PairCandidate? Take()
    {
        lock (_gate)
        {
            if (_pending.Count == 0) return null;
            PairCandidate c = _pending[^1];
            _pending.RemoveAt(_pending.Count - 1);
            return c;
        }
    }

    /// <summary>Put a pair back at the front (its solve was cut off by the deadline).</summary>
    internal void Return(PairCandidate c)
    {
        lock (_gate) _pending.Add(c);
    }

    internal void Record(PairVerdict v)
    {
        lock (_gate) _verdicts.Add(v);
    }

    /// <summary>Take every AC verdict recorded since the last call.</summary>
    public IReadOnlyList<PairVerdict> DrainVerdicts()
    {
        lock (_gate)
        {
            PairVerdict[] r = _verdicts.ToArray();
            _verdicts.Clear();
            return r;
        }
    }
}

/// <summary>experiment/accel-tier: the accelerator-lane work and the Low-tier verification job of the double-outage screen.</summary>
public static class AcceleratorJobLibrary
{
    /// <summary>
    /// The bulk work: build the DC pair-screen problem from the posted frame's model, screen every pair on the backend the
    /// factory gives (a GPU, or the CPU reference), and hand the findings to <paramref name="queue"/>. Cancelled between
    /// chunks when the lane stops.
    /// </summary>
    public static AcceleratorWork PairScreen(
        Func<IPairScreenBackend> backendFactory, PairVerificationBacklog queue, PairScreenMode mode = PairScreenMode.NMinus2,
        PostFaultRating rating = PostFaultRating.RateA, int chunkRows = PairOutageScreen.DefaultChunkRows,
        bool corrective = true)
    {
        ArgumentNullException.ThrowIfNull(backendFactory);
        ArgumentNullException.ThrowIfNull(queue);
        return new AcceleratorWork
        {
            Id = mode == PairScreenMode.NMinus2 ? "accel:n-2" : "accel:n-1-1",
            Name = mode == PairScreenMode.NMinus2 ? "N-2 DC pair screen" : "N-1-1 DC pair screen",
            Run = (ctx, ct) =>
            {
                GridModel m = ctx.Frame.Model;
                // N-1-1 without the corrective action is N-2 again (a check, not a study), so the lane runs it with one.
                Func<int, double[]>? first = mode == PairScreenMode.NMinus1Minus1 && corrective ? PairScreenProblem.CorrectiveFirstState(m) : null;
                PairScreenProblem p = PairScreenProblem.Build(m, mode, rating, firstState: first);
                using IPairScreenBackend be = backendFactory();
                PairScreenResult r = PairOutageScreen.Run(p, be, chunkRows, ct);
                ct.ThrowIfCancellationRequested();   // a partial screen is not offered: it would read as "the rest are secure"
                return r;
            },
            OnCompleted = (ctx, payload) => queue.Offer(ctx.Frame.Model, ctx.CycleIndex, (PairScreenResult)payload!),
        };
    }

    /// <summary>
    /// experiment/accel-tier (plan phase 5): AC verification as BULK work on the lane, every Newton step of a batch of
    /// pairs solved through one batched linear solver (a device batched LU through
    /// <see cref="DenseBatchSparseAdapter"/>), via <see cref="ContingencyAnalysis.ScreenOutageSetsBatched"/>.
    /// <para>
    /// <paramref name="batchFactory"/> picks the solver for the frame's model, or returns null when the device cannot take
    /// it (a dense Jacobian too large for device memory); the run then verifies nothing and the Low-tier
    /// <see cref="PairVerify"/> job carries on alone. Both take from the same <paramref name="queue"/> (thread-safe), so
    /// they share the work rather than repeat it.
    /// </para>
    /// <para>
    /// Batches of up to <paramref name="batchSize"/> pairs, worst first, <paramref name="lanes"/> lanes each. The bare
    /// sparse Newton engine (no OLTC loop) is used, matching the Low-tier job's plain Newton solve. A cancelled batch
    /// puts all its pairs back on the queue, in order, so none is lost; verdicts from finished batches stand.
    /// </para>
    /// </summary>
    public static AcceleratorWork PairVerifyBatched(
        PairVerificationBacklog queue, Func<GridModel, IBatchedSparseLinearSolver?> batchFactory, int batchSize = 256,
        int lanes = 64, PowerFlowOptions? solveOpt = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(batchFactory);
        if (batchSize < 1) throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (lanes < 1 || lanes > ContingencyAnalysis.MaxBatchedLanes) throw new ArgumentOutOfRangeException(nameof(lanes));
        return new AcceleratorWork
        {
            Id = "accel:pair-verify-batched",
            Name = "Batched AC verification of screened pairs",
            Run = (ctx, ct) =>
            {
                GridModel m = ctx.Frame.Model;
                IBatchedSparseLinearSolver? solver = batchFactory(m);
                var verdicts = new List<PairVerdict>();
                if (solver is null) return verdicts;   // not for this device: the Low-tier job verifies
                Dictionary<AnalysisJobLibrary.BranchKey, int> index = AnalysisJobLibrary.BranchKey.IndexOf(m);
                while (!ct.IsCancellationRequested)
                {
                    var batch = new List<(PairCandidate C, int[] Set)>(batchSize);
                    while (batch.Count < batchSize && queue.Take() is PairCandidate c)
                    {
                        // A pair whose branch is not in the current frame is dropped, as in PairVerify; so is one whose
                        // branch is out of service on it (#1034: nothing to take out).
                        if (index.TryGetValue(c.FirstKey, out int a) && index.TryGetValue(c.SecondKey, out int b)
                            && m.Branches[a].InService && m.Branches[b].InService)
                            batch.Add((c, new[] { a, b }));
                    }
                    if (batch.Count == 0) break;
                    IReadOnlyList<ContingencyResult> res;
                    try
                    {
                        res = ContingencyAnalysis.ScreenOutageSetsBatched(
                            m, batch.Select(x => (IReadOnlyList<int>)x.Set).ToArray(), solver, solveOpt,
                            Math.Min(lanes, batch.Count), oltcLoop: false, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        for (int i = batch.Count - 1; i >= 0; i--) queue.Return(batch[i].C);   // back at the front, in order
                        throw;
                    }
                    for (int i = 0; i < batch.Count; i++)
                    {
                        var v = new PairVerdict(batch[i].C, res[i] with { FrameTick = ctx.Frame.Tick });
                        queue.Record(v);
                        verdicts.Add(v);
                    }
                }
                return verdicts;
            },
        };
    }

    /// <summary>
    /// The Low-tier job: take screened pairs worst first and give each a full AC solve of the double outage on the current
    /// frame (<see cref="ContingencyAnalysis.ScreenOutage"/>), until the queue is empty or the cycle deadline trips. A pair
    /// whose branch is not in the current frame is dropped (a de-energised dead island). Returns this run's verdicts (they
    /// are also recorded on the queue).
    /// </summary>
    public static AnalysisJob PairVerify(PairVerificationBacklog queue, PowerFlowOptions? solveOpt = null, double seedCoreMs = 200)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return new AnalysisJob
        {
            Id = "accel:pair-verify",
            Name = "AC verification of screened pairs",
            Priority = JobPriority.Low,
            SeedCoreMs = seedCoreMs,
            Run = (ctx, ct) =>
            {
                GridModel m = ctx.Frame.Model;
                Dictionary<AnalysisJobLibrary.BranchKey, int> index = AnalysisJobLibrary.BranchKey.IndexOf(m);
                IPowerFlowSolver solver = ctx.SolverFactory?.Invoke() ?? SolverSelector.CreateNewton(m);
                PowerFlowOptions? options = ct.CanBeCanceled ? (solveOpt ?? new PowerFlowOptions()) with { Cancellation = ct } : solveOpt;
                var verdicts = new List<PairVerdict>();
                while (!ct.IsCancellationRequested && queue.Take() is PairCandidate c)
                {
                    if (!index.TryGetValue(c.FirstKey, out int a) || !index.TryGetValue(c.SecondKey, out int b)) continue;
                    if (!m.Branches[a].InService || !m.Branches[b].InService) continue;   // #1034: out of service, nothing to take out
                    ContingencyResult ac;
                    try { ac = ContingencyAnalysis.ScreenOutage(m, new[] { a, b }, solver, options) with { FrameTick = ctx.Frame.Tick }; }
                    catch (OperationCanceledException) { queue.Return(c); throw; }
                    var v = new PairVerdict(c, ac);
                    queue.Record(v);
                    verdicts.Add(v);
                }
                return verdicts;
            },
        };
    }
}
