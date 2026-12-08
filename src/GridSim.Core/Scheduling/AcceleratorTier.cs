using GridSim.Core.Abstractions;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;

namespace GridSim.Core.Scheduling;

/// <summary>
/// experiment/accel-tier: what a host asks for when it opts in to the bulk tier. Core cannot see GridSim.Gpu, so the device
/// arrives as <see cref="BackendFactory"/>; null runs the CPU reference on the lane thread (below-normal priority, limited
/// to <see cref="CpuFallbackParallelism"/> cores so it does not compete with the CPU tiers for every core).
/// </summary>
public sealed record AcceleratorTierOptions
{
    /// <summary>Makes the pair-screen backend for one run (a GPU backend from GridSim.Gpu); null = the CPU reference.</summary>
    public Func<IPairScreenBackend>? BackendFactory { get; init; }

    /// <summary>Label for reports ("cuda", "opencl", "cpu"...). Defaults to "cpu" when there is no factory.</summary>
    public string? BackendLabel { get; init; }

    /// <summary>N-2 or N-1-1.</summary>
    public PairScreenMode Mode { get; init; } = PairScreenMode.NMinus2;

    /// <summary>N-1-1 applies the corrective redispatch between the outages (else it is N-2 again).</summary>
    public bool Corrective { get; init; } = true;

    /// <summary>The post-fault rating the screen tests against.</summary>
    public PostFaultRating Rating { get; init; } = PostFaultRating.RateA;

    /// <summary>Rows of the pair grid per chunk (the cancellation and yield point).</summary>
    public int ChunkRows { get; init; } = PairOutageScreen.DefaultChunkRows;

    /// <summary>Cores the CPU fallback may use (ignored with a device backend).</summary>
    public int CpuFallbackParallelism { get; init; } = 1;

    /// <summary>How many screened pairs wait for AC verification at most.</summary>
    public int BacklogCapacity { get; init; } = 100_000;

    /// <summary>Seed cost of the Low-tier AC verify job (the cost model learns the real one).</summary>
    public double VerifySeedCoreMs { get; init; } = 200;

    /// <summary>Plan phase 5: the batched linear solver for AC verification on the lane (a device batched LU), chosen per
    /// frame model; null from the function = not for this model. Null (the default) = no lane verification: the
    /// Low-tier job alone verifies, as before.</summary>
    public Func<GridModel, IBatchedSparseLinearSolver?>? VerifyBatchFactory { get; init; }

    /// <summary>Pairs per verification batch on the lane.</summary>
    public int VerifyBatchSize { get; init; } = 256;

    /// <summary>Lanes (threads that mostly wait on the device) per verification batch.</summary>
    public int VerifyLanes { get; init; } = 64;
}

/// <summary>
/// experiment/accel-tier: the bulk tier, assembled once for a host. It owns the <see cref="AcceleratorLane"/> and the
/// <see cref="PairVerificationBacklog"/>, and gives the scheduler the two things it needs: the bulk work posted on every
/// frame (<see cref="BulkWork"/>) and the Low-tier AC verify job to add to the job set (<see cref="WithVerifyJob"/>).
/// A host builds one when the user opts in and passes it to <see cref="CycleRunner"/> or <see cref="ResidentCycleService"/>;
/// without one, nothing about the cycle changes.
/// </summary>
public sealed class AcceleratorTier : IDisposable
{
    /// <summary>Assemble the tier and start its lane.</summary>
    public AcceleratorTier(AcceleratorTierOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.ChunkRows < 1) throw new ArgumentOutOfRangeException(nameof(options), "ChunkRows must be at least 1.");
        if (options.CpuFallbackParallelism < 1 && options.CpuFallbackParallelism != -1)
            throw new ArgumentOutOfRangeException(nameof(options), "CpuFallbackParallelism must be at least 1 (or -1 for the runtime default).");
        Func<IPairScreenBackend> factory = options.BackendFactory
            ?? (() => new CpuPairScreenBackend(options.CpuFallbackParallelism));
        BackendLabel = options.BackendLabel ?? (options.BackendFactory is null ? "cpu" : "device");
        Backlog = new PairVerificationBacklog(options.BacklogCapacity);
        Lane = new AcceleratorLane();
        // The lane runs posted work in order: the screen first, then (when a device verifier is given) the batched AC
        // verification of what the screens have queued so far.
        var bulk = new List<AcceleratorWork>
        {
            AcceleratorJobLibrary.PairScreen(factory, Backlog, options.Mode, options.Rating, options.ChunkRows, options.Corrective),
        };
        if (options.VerifyBatchFactory is { } vb)
            bulk.Add(AcceleratorJobLibrary.PairVerifyBatched(Backlog, vb, options.VerifyBatchSize, options.VerifyLanes));
        BulkWork = bulk;
        VerifyJob = AcceleratorJobLibrary.PairVerify(Backlog, seedCoreMs: options.VerifySeedCoreMs);
    }

    /// <summary>What the host asked for.</summary>
    public AcceleratorTierOptions Options { get; }

    /// <summary>Where the screen runs ("cuda", "cpu", ...).</summary>
    public string BackendLabel { get; }

    /// <summary>The lane the bulk work runs on.</summary>
    public AcceleratorLane Lane { get; }

    /// <summary>Screened pairs waiting for, and verdicts from, AC verification.</summary>
    public PairVerificationBacklog Backlog { get; }

    /// <summary>Posted to the lane on every converged frame (latest frame wins).</summary>
    public IReadOnlyList<AcceleratorWork> BulkWork { get; }

    /// <summary>The Low-tier job that AC-solves the screened pairs, worst first.</summary>
    public AnalysisJob VerifyJob { get; }

    /// <summary><paramref name="jobs"/> plus <see cref="VerifyJob"/> (unless it is already there).</summary>
    public IReadOnlyList<AnalysisJob> WithVerifyJob(IReadOnlyList<AnalysisJob> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        if (jobs.Any(j => j.Id == VerifyJob.Id)) return jobs;
        var all = new List<AnalysisJob>(jobs.Count + 1);
        all.AddRange(jobs);
        all.Add(VerifyJob);
        return all;
    }

    /// <summary>One-line state for a status column: the latest screen, any lane (device) verification this cycle, and the
    /// verify backlog.</summary>
    public static string Summarise(IReadOnlyList<AcceleratorResult> results, PairVerificationBacklog backlog)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(backlog);
        AcceleratorResult? last = results.LastOrDefault(r => r.Id is "accel:n-2" or "accel:n-1-1");
        string screen = last switch
        {
            null => "",
            { Outcome: JobOutcome.Completed, Payload: PairScreenResult r } =>
                $"{last.Id}@c{last.FrameCycle}: {r.Flagged:N0} flagged / {r.PairsScreened:N0} in {r.ElapsedMs / 1000.0:F1} s; ",
            _ => $"{last.Id}@c{last.FrameCycle}: {last.Outcome}{(last.Error is null ? "" : " (" + last.Error + ")")}; ",
        };
        int laneVerified = results.Where(r => r.Id == "accel:pair-verify-batched" && r.Payload is IReadOnlyCollection<PairVerdict>)
            .Sum(r => ((IReadOnlyCollection<PairVerdict>)r.Payload!).Count);
        string verify = laneVerified > 0 ? $"device-verified {laneVerified:N0}; " : "";
        AcceleratorResult? failedVerify = results.LastOrDefault(r => r.Id == "accel:pair-verify-batched" && r.Outcome != JobOutcome.Completed);
        if (failedVerify is not null) verify += $"device verify {failedVerify.Outcome}{(failedVerify.Error is null ? "" : " (" + failedVerify.Error + ")")}; ";
        return $"{screen}{verify}verify queue {backlog.Pending:N0}";
    }

    /// <summary>Stop the lane (a run in progress is cancelled between chunks).</summary>
    public void Dispose() => Lane.Dispose();
}
