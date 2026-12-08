namespace GridSim.Core.Scheduling;

/// <summary>
/// Per-cycle telemetry: what the base solve cost, how the fan-out spent the budget, and how the Low
/// tier split into done / deferred / cancelled. This is what the CLI prints and the web "CYCLE" panel binds.
/// </summary>
public sealed record CycleResult(
    long CycleIndex,
    double BaseSolveMs,
    double WallMs,
    int HighTotal,
    int HighCompleted,
    int LowAdmitted,
    int LowCompleted,
    int LowDeferred,
    int LowCancelled,
    double BudgetTotalCoreMs,
    double BudgetSpentCoreMs,
    int BacklogDepth,
    bool FromStaleFrame,
    IReadOnlyList<JobResult> Results)
{
    /// <summary>Fraction of the compute budget spent this cycle (0..1+).</summary>
    public double Utilization => BudgetTotalCoreMs > 0 ? BudgetSpentCoreMs / BudgetTotalCoreMs : 0.0;

    /// <summary>True when every High job ran - the invariant the design guarantees: each completed, or (#1327) ran and
    /// declined the model by its size gate (<see cref="HighSkipped"/>, shown separately; a skip is not coverage).</summary>
    public bool HighTierMet => HighCompleted + HighSkipped == HighTotal;

    /// <summary>#1327 (D7): High jobs that ran and declined this model (<see cref="JobOutcome.Skipped"/>, for example the
    /// harmonics job above its bus limit). Not counted in <see cref="HighCompleted"/>.</summary>
    public int HighSkipped { get; init; }

    /// <summary>#1327 (D7): Low jobs that ran and declined this model (<see cref="JobOutcome.Skipped"/>). Not counted in
    /// <see cref="LowCompleted"/> or <see cref="LowDeferred"/>.</summary>
    public int LowSkipped { get; init; }

    /// <summary>experiment/accel-tier: accelerator-lane runs that finished since the previous cycle, each stamped with the
    /// cycle of the frame it ran on. Empty when the scheduler has no lane.</summary>
    public IReadOnlyList<AcceleratorResult> AcceleratorResults { get; init; } = Array.Empty<AcceleratorResult>();
}
