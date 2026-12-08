using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GridSim.Core.Journal;

namespace GridSim.Core.Integrity;

/// <summary>How a workload runs: as a <c>gridsim</c> command line in a child process (its result document is the
/// output), or in-process (a fixed-order reduction).</summary>
public enum WorkloadKind { Cli, Reduction }

/// <summary>
/// One known-answer workload of <c>gridsim integrity</c> (technical ch. 51). <see cref="Arguments"/> builds a
/// <c>gridsim</c> command line from the install root; <see cref="Inputs"/> names the files whose bytes it reads (their
/// SHA-256 is journalled with each repeat): a path, or <c>resource:&lt;name&gt;</c> for a case carried inside the build; <see cref="DeclaredThreads"/> lists the thread counts its output is
/// declared independent of.
/// </summary>
public sealed record IntegrityWorkload(string Id, string Set, int Version, WorkloadKind Kind, string Purpose,
    Func<string, string[]> Arguments, Func<string, string[]> Inputs, IReadOnlyList<int> DeclaredThreads);

/// <summary>The workload sets this build carries, and how a workload's output is reduced to its digest.</summary>
public static class IntegrityWorkloads
{
    private static string Case(string root, params string[] parts) => Path.Combine([root, "data", .. parts]);

    /// <summary>Every workload, in set order then workload order.</summary>
    public static IReadOnlyList<IntegrityWorkload> All { get; } =
    [
        new("case118-newton", "core/1", 1, WorkloadKind.Cli, "AC power flow (Newton) on the bundled IEEE 118-bus case: the original workload",
            _ => ["pf", "case118"], _ => ["resource:GridSim.Core.cases.case118.m"], [1]),
        new("case118-nminus1", "core/1", 1, WorkloadKind.Cli, "The serial N-1 set on case118: many solves of one shape",
            _ => ["nminus1", "case118"], _ => ["resource:GridSim.Core.cases.case118.m"], [1]),
        new("pf-300", "lin/1", 1, WorkloadKind.Cli, "AC power flow on case300, the engine the shared rule picks for its size",
            _ => ["pf", "case300"], _ => ["resource:GridSim.Core.cases.case300.m"], [1]),
        new("pf-1354", "lin/1", 1, WorkloadKind.Cli, "AC power flow on case1354pegase: a large sparse factorisation",
            r => ["pf", Case(r, "matpower", "pegase", "case1354pegase.m")], r => [Case(r, "matpower", "pegase", "case1354pegase.m")], [1]),
        new("fdxb-300", "iter/1", 1, WorkloadKind.Cli, "Fast-decoupled (XB) power flow on case300: many cheap iterations",
            _ => ["pf", "case300", "--engine", "fdxb"], _ => ["resource:GridSim.Core.cases.case300.m"], [1]),
        new("gs-118", "iter/1", 1, WorkloadKind.Cli, "Gauss-Seidel power flow on case118: long runs of scalar updates",
            _ => ["pf", "case118", "--engine", "gs"], _ => ["resource:GridSim.Core.cases.case118.m"], [1]),
        new("reduce-fixed-tree", "reduce/1", 1, WorkloadKind.Reduction, "Sums and dot products of 2^20 seeded doubles in a declared pairwise tree",
            _ => [], _ => [], [1]),
        new("reduce-parallel-chunk", "reduce/1", 1, WorkloadKind.Reduction, "The same, split into 64 chunks summed on the threads given and combined in chunk order",
            _ => [], _ => [], [1, 2, 4, 8, 16]),
    ];

    /// <summary>The set names, in order.</summary>
    public static IReadOnlyList<string> Sets { get; } = ["core/1", "lin/1", "iter/1", "reduce/1"];

    /// <summary>The workload with <paramref name="id"/>, or null.</summary>
    public static IntegrityWorkload? Find(string id) => All.FirstOrDefault(w => w.Id == id);

    // ---- Canonical output -------------------------------------------------------------------------------------------

    /// <summary>
    /// The canonical output of a CLI workload: its <c>gridsim-cli-result/1</c> document with every run-identity, build
    /// identity and timing field removed (the <c>breaking-change</c> volatile-field list, so one list serves both), its
    /// members sorted at every level, numbers kept as the round-trip text GridSim wrote, compact UTF-8. Its SHA-256 is the
    /// workload's digest.
    /// </summary>
    public static byte[] Canonical(byte[] resultDocument, string verb)
    {
        using JsonDocument doc = JsonDocument.Parse(resultDocument);
        string? schema = doc.RootElement.TryGetProperty("schema", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        IReadOnlyList<string> patterns = VolatileFields.Default.For(schema, verb);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(w, doc.RootElement, "$", patterns);
        return stream.ToArray();
    }

    private static void Write(Utf8JsonWriter w, JsonElement e, string path, IReadOnlyList<string> patterns)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (JsonProperty p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    string at = path + "." + p.Name;
                    if (VolatileFields.Matches(at, patterns)) continue;
                    w.WritePropertyName(p.Name);
                    Write(w, p.Value, at, patterns);
                }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (JsonElement item in e.EnumerateArray()) Write(w, item, path + "[*]", patterns);
                w.WriteEndArray();
                break;
            case JsonValueKind.Number:
                w.WriteRawValue(e.GetRawText(), skipInputValidation: true);
                break;
            default:
                e.WriteTo(w);
                break;
        }
    }

    /// <summary>The lower-case hex SHA-256 of <paramref name="bytes"/>.</summary>
    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // ---- The reduction workloads ------------------------------------------------------------------------------------

    private const int Count = 1 << 20;
    private const int Chunks = 64;

    /// <summary>2^20 doubles from a fixed xorshift64* sequence (seed 0x9E3779B97F4A7C15), each in [-1, 1) with 53
    /// random bits, and a second sequence (the next 2^20 values) for the dot product.</summary>
    private static (double[] X, double[] Y) Data()
    {
        ulong state = 0x9E3779B97F4A7C15UL;
        double Next()
        {
            state ^= state >> 12; state ^= state << 25; state ^= state >> 27;
            ulong r = state * 0x2545F4914F6CDD1DUL;
            return (r >> 11) * (1.0 / (1UL << 53)) * 2.0 - 1.0;
        }
        var x = new double[Count];
        var y = new double[Count];
        for (int i = 0; i < Count; i++) x[i] = Next();
        for (int i = 0; i < Count; i++) y[i] = Next();
        return (x, y);
    }

    /// <summary>The pairwise sum of <paramref name="v"/>[from, from + n): split in halves down to blocks of 8 summed left
    /// to right. The order is fixed by n alone.</summary>
    private static double Tree(ReadOnlySpan<double> v)
    {
        if (v.Length <= 8)
        {
            double s = 0;
            foreach (double d in v) s += d;
            return s;
        }
        int half = v.Length / 2;
        return Tree(v[..half]) + Tree(v[half..]);
    }

    /// <summary>Run a reduction workload. <paramref name="threads"/> is used by <c>reduce-parallel-chunk</c> only: each
    /// chunk's sum is the same fixed tree whatever thread computes it, and the chunk sums are combined in chunk order.</summary>
    public static byte[] RunReduction(string id, int threads)
    {
        (double[] x, double[] y) = Data();
        var products = new double[Count];
        for (int i = 0; i < Count; i++) products[i] = x[i] * y[i];
        double sum, dot, sumSquares;
        if (id == "reduce-fixed-tree")
        {
            var squares = new double[Count];
            for (int i = 0; i < Count; i++) squares[i] = x[i] * x[i];
            sum = Tree(x);
            dot = Tree(products);
            sumSquares = Tree(squares);
        }
        else if (id == "reduce-parallel-chunk")
        {
            int size = Count / Chunks;
            var sums = new double[Chunks];
            var dots = new double[Chunks];
            Parallel.For(0, Chunks, new ParallelOptions { MaxDegreeOfParallelism = threads }, c =>
            {
                sums[c] = Tree(x.AsSpan(c * size, size));
                dots[c] = Tree(products.AsSpan(c * size, size));
            });
            sum = 0; dot = 0;
            for (int c = 0; c < Chunks; c++) { sum += sums[c]; dot += dots[c]; }
            sumSquares = 0;
            for (int c = 0; c < Chunks; c++) sumSquares += sums[c] * sums[c];
        }
        else throw new ArgumentException("not a reduction workload: " + id, nameof(id));
        string Bits(double d) => BitConverter.DoubleToInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture);
        string text = "{\"dot\":\"" + Bits(dot) + "\",\"squares\":\"" + Bits(sumSquares) + "\",\"sum\":\"" + Bits(sum) +
                      "\",\"workload\":\"" + id + "\"}";
        return Encoding.UTF8.GetBytes(text);
    }

    /// <summary>The 64 bits of a double as written by <see cref="RunReduction"/> (16 lower-case hex digits).</summary>
    public static double FromBits(string hex) =>
        BitConverter.Int64BitsToDouble(long.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
}
