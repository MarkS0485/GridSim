using System.Globalization;

namespace GridSim.Core.Compute;

/// <summary>A run of consecutive jobs of a batch by their 1-based ordinals, <see cref="First"/> to <see cref="Last"/>
/// inclusive. Written <c>first..last</c>.</summary>
public readonly record struct JobRange(int First, int Last)
{
    /// <summary>How many jobs the range holds.</summary>
    public int Count => Last - First + 1;

    /// <summary>True when <paramref name="ordinal"/> is in the range.</summary>
    public bool Contains(int ordinal) => ordinal >= First && ordinal <= Last;

    /// <summary>The range as written: <c>first..last</c>.</summary>
    public override string ToString() =>
        First.ToString(CultureInfo.InvariantCulture) + ".." + Last.ToString(CultureInfo.InvariantCulture);

    /// <summary>Read <c>first..last</c>: two whole numbers of 1 or more, <c>first</c> not above <c>last</c>, nothing else
    /// (no sign, space or leading zero). A single job is <c>n..n</c>.</summary>
    public static bool TryParse(string? text, out JobRange range)
    {
        range = default;
        if (text is null) return false;
        int dots = text.IndexOf("..", StringComparison.Ordinal);
        if (dots <= 0) return false;
        if (!TryOrdinal(text[..dots], out int first) || !TryOrdinal(text[(dots + 2)..], out int last) || first > last) return false;
        range = new JobRange(first, last);
        return true;
    }

    private static bool TryOrdinal(string s, out int value)
    {
        value = 0;
        if (s.Length == 0 || s.Length > 9 || s[0] == '0') return false;
        foreach (char c in s) if (c is < '0' or > '9') return false;
        value = int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
        return true;
    }
}

/// <summary>
/// How a batch of jobs is cut into partitions (technical ch. 50). The cut depends only on the job count and the
/// partition size, both fixed by the job contract, so one worker or twenty cut a job the same way.
/// </summary>
public static class JobPartitions
{
    /// <summary>The default partition size of a <c>gridsim-job/1</c> contract.</summary>
    public const int DefaultJobsPerPartition = 64;

    /// <summary>The largest partition size a contract accepts.</summary>
    public const int MaxJobsPerPartition = 100_000;

    /// <summary>Cut jobs 1 to <paramref name="jobCount"/> into consecutive partitions of <paramref name="jobsPerPartition"/>
    /// jobs, the last holding the remainder. No partition is empty; zero jobs give no partitions.</summary>
    public static IReadOnlyList<JobRange> Cut(int jobCount, int jobsPerPartition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(jobCount);
        if (jobsPerPartition is < 1 or > MaxJobsPerPartition)
            throw new ArgumentOutOfRangeException(nameof(jobsPerPartition), jobsPerPartition, $"A partition holds 1 to {MaxJobsPerPartition} jobs.");
        var parts = new List<JobRange>((int)(((long)jobCount + jobsPerPartition - 1) / jobsPerPartition));
        for (long first = 1; first <= jobCount; first += jobsPerPartition)
            parts.Add(new JobRange((int)first, (int)Math.Min(first + jobsPerPartition - 1, jobCount)));
        return parts;
    }
}
