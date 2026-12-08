namespace GridSim.Core.Scheduling;

/// <summary>How a job ended this cycle.</summary>
public enum JobOutcome
{
    /// <summary>Ran to completion; <see cref="JobResult.Payload"/> carries its output.</summary>
    Completed,
    /// <summary>Started but hit the deadline and cooperatively aborted (Low tier only).</summary>
    Cancelled,
    /// <summary>Never started this cycle - budget/deadline was spent first. Rotated to a later cycle.</summary>
    Deferred,
    /// <summary>Threw. <see cref="JobResult.Error"/> carries the message; the cycle continues.</summary>
    Faulted,
    /// <summary>#1327 (D7): ran, but declined to study this model (a size gate such as
    /// <see cref="CycleOptions.HarmonicsBusLimit"/>): nothing was analysed. <see cref="JobResult.Error"/> carries the reason,
    /// and the payload is the job's <see cref="JobSkipped"/>. Never counted as completed coverage.</summary>
    Skipped,
}

/// <summary>#1327 (D7): what a job returns when it declines to study the frame's model (for example the harmonics job above
/// its bus limit). The scheduler reports it as <see cref="JobOutcome.Skipped"/> with <paramref name="Reason"/>, not as
/// completed.</summary>
public sealed record JobSkipped(string Reason);

/// <summary>The outcome of one job in one cycle, plus its measured cost (for telemetry and the cost model).</summary>
public sealed record JobResult(
    string Id,
    string Name,
    JobPriority Priority,
    JobOutcome Outcome,
    double CoreMs,
    object? Payload,
    bool FromStaleFrame,
    string? Error = null)
{
    /// <summary>Convenience for consumers: the payload as <typeparamref name="T"/>, or null if absent/mismatched.</summary>
    public T? PayloadAs<T>() where T : class => Payload as T;
}
