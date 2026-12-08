using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GridSim.Core.Compute;

/// <summary>One job's contribution to a batch hash: its 1-based ordinal in the batch and the lower-case hexadecimal
/// SHA-256 of its result file's bytes.</summary>
public readonly record struct JobResultHash(int Ordinal, string ResultSha256);

/// <summary>
/// The batch hash (<c>gridsim-batch/1</c>, technical ch. 50): one digest standing for every job result of a batch or of
/// a range of it, in ordinal order. It is the SHA-256 of the UTF-8 text
/// <code>
/// gridsim-batch/1\n
/// &lt;ordinal&gt;\t&lt;result sha256&gt;\n      (one line per job, ordinals increasing)
/// </code>
/// written <c>sha256:&lt;64 lower-case hex digits&gt;</c>. Ordinals are decimal with no leading zero. Which machine ran which
/// job, and when, is not in it, so two runs of one batch give one hash wherever their jobs ran.
/// </summary>
public static class BatchHash
{
    /// <summary>The first line of the hashed text.</summary>
    public const string Scheme = "gridsim-batch/1";

    /// <summary>The batch hash of <paramref name="jobs"/>, which must be in strictly increasing ordinal order, each
    /// ordinal 1 or more and each digest 64 lower-case hexadecimal digits.</summary>
    /// <exception cref="ArgumentException">An ordinal is out of order or below 1, or a digest is malformed.</exception>
    public static string Of(IEnumerable<JobResultHash> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var text = new StringBuilder(Scheme).Append('\n');
        int previous = 0;
        foreach (JobResultHash job in jobs)
        {
            if (job.Ordinal <= previous)
                throw new ArgumentException($"job ordinal {job.Ordinal} follows {previous}: ordinals must start at 1 or more and increase.", nameof(jobs));
            if (!IsDigest(job.ResultSha256))
                throw new ArgumentException($"job {job.Ordinal}: result digest must be 64 lower-case hexadecimal digits.", nameof(jobs));
            text.Append(job.Ordinal.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(job.ResultSha256).Append('\n');
            previous = job.Ordinal;
        }
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false).GetBytes(text.ToString())));
    }

    /// <summary>True when <paramref name="s"/> is 64 lower-case hexadecimal digits.</summary>
    public static bool IsDigest(string? s)
    {
        if (s is null || s.Length != 64) return false;
        foreach (char c in s)
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        return true;
    }
}
