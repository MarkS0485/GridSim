using System.Globalization;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace GridSim.Tests;

/// <summary>
/// The optional tiers of the DetMath-vs-Java-StrictMath verification (ch. 38, "Proof"). The standard tier (20,000
/// pseudo-random arguments per argument class, 101 classes, plus the explicit vectors) is
/// <see cref="FdlibmStrictMathVectorTests"/> and always runs. The tiers here run the same 101 classes, with the same
/// SplitMix64 seeds, much further, and only when asked for:
/// <list type="bullet">
/// <item><c>GRIDSIM_MATH_TIER=extended</c>: 100,000 arguments per class (10.1 million results), fixture
/// strictmath-vectors-extended.txt;</item>
/// <item><c>GRIDSIM_MATH_TIER=deep</c>: 1,000,000 arguments per class (101 million results), fixture
/// strictmath-vectors-deep.txt.</item>
/// </list>
/// Unset, or <c>standard</c>, skips with the reason; so does a tier whose fixture has not been generated (the fixtures
/// are large to compute, not to store, and are made on a box with a JDK by tools/strictmath/run-deep.sh &lt;tier&gt;).
///
/// Every tier is a strict extension of the standard one: same classes, same seeds, so the first 20,000 arguments of each
/// class are the standard file's. A tier fixture holds, per class, the whole-class digest line
/// (<c>d fn classX [classY] seed count sha256</c>) and chunk digest lines
/// (<c>c fn classX [classY] seed start count sha256</c>) that localise a mismatch. Classes are evaluated in parallel,
/// each with its own generator and its digests computed sequentially, so the result does not depend on the thread
/// count or the machine. On a mismatch the failure names the class, the first divergent chunk, and the argument and
/// DetMath result bits of that chunk's first arguments (<see cref="Bisect"/>), ready to compare with Java by hand.
/// </summary>
public class FdlibmStrictMathTierTests
{
    /// <summary>The environment variable that selects the tier: unset or <c>standard</c>, <c>extended</c>, <c>deep</c>.</summary>
    public const string TierVariable = "GRIDSIM_MATH_TIER";

    /// <summary>One optional tier: its name, arguments per class, chunk length and fixture file name.</summary>
    public sealed record Tier(string Name, int PerClass, int Chunk, string Fixture);

    /// <summary>
    /// The optional tiers. To add one, add a row here and the same row to TIERS in tools/strictmath/StrictMathVectors.java
    /// (and tools/strictmath/run-deep.sh accepts it by name).
    /// </summary>
    public static readonly IReadOnlyList<Tier> Tiers =
    [
        new("extended", 100_000, 10_000, "strictmath-vectors-extended.txt"),
        new("deep", 1_000_000, 100_000, "strictmath-vectors-deep.txt"),
    ];

    /// <summary>The number of leading arguments of a divergent chunk that the failure message prints.</summary>
    private const int BisectArguments = 16;

    private readonly ITestOutputHelper _out;

    public FdlibmStrictMathTierTests(ITestOutputHelper output) => _out = output;

    /// <summary>The selected tier and its fixture path, or the reason the tier test does not run.</summary>
    internal static (Tier? Tier, string? Path, string? Skip) Selection()
    {
        string? v = Environment.GetEnvironmentVariable(TierVariable)?.Trim();
        string known = string.Join(", ", Tiers.Select(t => t.Name));
        if (string.IsNullOrEmpty(v) || v.Equals("standard", StringComparison.OrdinalIgnoreCase))
            return (null, null, $"{TierVariable} is unset or 'standard': the standard StrictMath tier runs in "
                + $"FdlibmStrictMathVectorTests; set {TierVariable} to one of {known} to run an optional tier");
        Tier? tier = Tiers.FirstOrDefault(t => t.Name.Equals(v, StringComparison.OrdinalIgnoreCase));
        if (tier is null)
            return (null, null, $"{TierVariable}='{v}' is not a StrictMath tier (standard, {known})");
        string? dir = StrictMathMirror.FixtureDir();
        if (dir is null) return (tier, null, "the repository root (GridSim.slnx) was not found, so there is no fixture");
        string path = Path.Combine(dir, tier.Fixture);
        if (!File.Exists(path))
            return (tier, path, $"the {tier.Name} tier fixture {path} is absent: generate it on a box with a JDK with "
                + $"tools/strictmath/run-deep.sh {tier.Name}");
        return (tier, path, null);
    }

    private sealed record Chunk(long Start, int Count, string Want);

    private sealed class ClassSpec(string fn, string cx, string cy, long seed, int count, string want, int order)
    {
        public string Fn { get; } = fn;
        public string Cx { get; } = cx;
        public string Cy { get; } = cy;
        public long Seed { get; } = seed;
        public int Count { get; } = count;
        public string Want { get; } = want;
        public int Order { get; } = order;
        public List<Chunk> Chunks { get; } = [];
        public string Key => Cy.Length == 0 ? $"{Fn} {Cx} {Seed}" : $"{Fn} {Cx} {Cy} {Seed}";
    }

    // A 'd' or 'c' line: fn, classX, [classY,] seed, then the rest.
    private static (string Fn, string Cx, string Cy, long Seed, string[] Tail) ParseHead(string[] t)
    {
        bool bin = StrictMathMirror.IsBinary(t[1]);
        int k = bin ? 4 : 3;
        return (t[1], t[2], bin ? t[3] : "", long.Parse(t[k], CultureInfo.InvariantCulture), t[(k + 1)..]);
    }

    private static List<ClassSpec> ReadClasses(string path, out string header)
    {
        var classes = new List<ClassSpec>();
        var chunks = new List<(string Key, Chunk C)>();
        var sb = new StringBuilder();
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith('#')) { sb.AppendLine(line); continue; }
            string[] t = line.Split(' ');
            if (t[0] == "d")
            {
                var (fn, cx, cy, seed, rest) = ParseHead(t);
                classes.Add(new ClassSpec(fn, cx, cy, seed, int.Parse(rest[0], CultureInfo.InvariantCulture), rest[1], classes.Count));
            }
            else if (t[0] == "c")
            {
                var (fn, cx, cy, seed, rest) = ParseHead(t);
                string key = cy.Length == 0 ? $"{fn} {cx} {seed}" : $"{fn} {cx} {cy} {seed}";
                chunks.Add((key, new Chunk(long.Parse(rest[0], CultureInfo.InvariantCulture),
                    int.Parse(rest[1], CultureInfo.InvariantCulture), rest[2])));
            }
        }
        var byKey = classes.ToDictionary(c => c.Key);
        foreach (var (key, c) in chunks)
        {
            Assert.True(byKey.TryGetValue(key, out ClassSpec? spec), $"chunk line for {key} has no class digest line");
            spec!.Chunks.Add(c);
        }
        header = sb.ToString();
        return classes;
    }

    /// <summary>The standard file's classes, as "fn classX [classY] seed" keys in file order.</summary>
    private static List<string> StandardKeys()
    {
        string path = Path.Combine(StrictMathMirror.FixtureDir()!, "strictmath-vectors.txt");
        var keys = new List<string>();
        foreach (string line in File.ReadLines(path))
        {
            if (!line.StartsWith("d ", StringComparison.Ordinal)) continue;
            var (fn, cx, cy, seed, _) = ParseHead(line.Split(' '));
            keys.Add(cy.Length == 0 ? $"{fn} {cx} {seed}" : $"{fn} {cx} {cy} {seed}");
        }
        return keys;
    }

    private sealed record ClassResult(string Got, long? FirstBadStart, int FirstBadCount, string? FirstBadGot, string? FirstBadWant);

    // One class, sequentially: the whole-class digest and every chunk digest in one pass over the arguments.
    private static ClassResult Evaluate(ClassSpec c)
    {
        bool bin = StrictMathMirror.IsBinary(c.Fn);
        Func<double, double>? f1 = bin ? null : StrictMathMirror.Unary(c.Fn);
        Func<double, double, double>? f2 = bin ? StrictMathMirror.Binary(c.Fn) : null;
        var g = new StrictMathMirror.Gen(c.Seed);
        using var whole = new StrictMathMirror.Digest();
        int ci = 0;
        StrictMathMirror.Digest? part = c.Chunks.Count > 0 ? new StrictMathMirror.Digest() : null;
        long? badStart = null;
        int badCount = 0;
        string? badGot = null, badWant = null;
        try
        {
            for (long i = 0; i < c.Count; i++)
            {
                double r = bin ? f2!(g.Draw(c.Cx), g.Draw(c.Cy)) : f1!(g.Draw(c.Cx));
                whole.Add(r);
                if (part is null) continue;
                part.Add(r);
                Chunk ch = c.Chunks[ci];
                if (i + 1 == ch.Start + ch.Count)
                {
                    string got = part.Done();   // Done() resets the hash for the next chunk
                    if (got != ch.Want && badStart is null)
                    {
                        badStart = ch.Start;
                        badCount = ch.Count;
                        badGot = got;
                        badWant = ch.Want;
                    }
                    ci++;
                    if (ci == c.Chunks.Count) { part.Dispose(); part = null; }
                }
            }
        }
        finally
        {
            part?.Dispose();
        }
        return new ClassResult(whole.Done(), badStart, badCount, badGot, badWant);
    }

    /// <summary>
    /// The bisect helper: regenerates arguments <paramref name="start"/> .. <paramref name="start"/> + <paramref name="n"/> - 1
    /// (0-based) of one argument class and returns, one line each, the argument bits and DetMath's result bits, for
    /// comparison with <c>Double.doubleToRawLongBits(StrictMath.f(Double.longBitsToDouble(0x...L)))</c> in Java.
    /// </summary>
    internal static List<string> Bisect(string fn, string cx, string cy, long seed, long start, int n)
    {
        bool bin = StrictMathMirror.IsBinary(fn);
        var g = new StrictMathMirror.Gen(seed);
        for (long i = 0; i < start; i++)
        {
            _ = g.Draw(cx);
            if (bin) _ = g.Draw(cy);
        }
        var lines = new List<string>(n);
        for (long i = start; i < start + n; i++)
        {
            if (bin)
            {
                double x = g.Draw(cx), y = g.Draw(cy);
                double r = StrictMathMirror.Binary(fn)(x, y);
                lines.Add($"  [{i}] {fn}({StrictMathMirror.Hex(x)}, {StrictMathMirror.Hex(y)}) = {StrictMathMirror.Hex(r)}");
            }
            else
            {
                double x = g.Draw(cx);
                double r = StrictMathMirror.Unary(fn)(x);
                lines.Add($"  [{i}] {fn}({StrictMathMirror.Hex(x)}) = {StrictMathMirror.Hex(r)}");
            }
        }
        return lines;
    }

    [StrictMathTierFact]
    public void Tier_digests_match_Java_StrictMath_bit_for_bit()
    {
        var (tier, path, skip) = Selection();
        Assert.True(skip is null && tier is not null && path is not null, skip);   // the attribute skipped otherwise

        List<ClassSpec> classes = ReadClasses(path!, out string header);
        Assert.Contains($"tier {tier!.Name}:", header, StringComparison.Ordinal);

        // A strict extension of the standard tier: exactly its classes and seeds, each run to the tier's length, with
        // chunk lines (if any) tiling the class from argument 0 with no gap or overlap.
        Assert.Equal(StandardKeys(), classes.Select(c => c.Key).ToList());
        foreach (ClassSpec c in classes)
        {
            Assert.True(c.Count == tier.PerClass, $"{c.Key}: {c.Count} arguments, the {tier.Name} tier has {tier.PerClass}");
            long next = 0;
            foreach (Chunk ch in c.Chunks)
            {
                Assert.True(ch.Start == next && ch.Count > 0, $"{c.Key}: chunk at {ch.Start} (count {ch.Count}), expected one at {next}");
                next += ch.Count;
            }
            Assert.True(c.Chunks.Count == 0 || next == c.Count, $"{c.Key}: chunks cover {next} of {c.Count} arguments");
        }

        // Classes in parallel; each class is one sequential pass with its own generator, so the digests (and which
        // chunk is reported first) do not depend on the thread count. Results are collected by class index.
        var results = new ClassResult[classes.Count];
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        Parallel.For(0, classes.Count, i => results[i] = Evaluate(classes[i]));
        TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(t0);

        long total = classes.Sum(c => (long)c.Count);
        _out.WriteLine($"{tier.Name} tier: {classes.Count} classes, {total:N0} results, {classes.Sum(c => c.Chunks.Count)} chunks, {elapsed.TotalSeconds:F1} s");

        var failures = new List<string>();
        for (int i = 0; i < classes.Count; i++)
        {
            ClassSpec c = classes[i];
            ClassResult r = results[i];
            if (r.Got == c.Want && r.FirstBadStart is null) continue;
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"{c.Fn} class {c.Cx} {c.Cy} (seed {c.Seed}, {c.Count} arguments): digest {r.Got}, StrictMath {c.Want}");
            if (r.FirstBadStart is long s)
            {
                sb.Append(CultureInfo.InvariantCulture, $"\n  first divergent chunk: arguments {s} .. {s + r.FirstBadCount - 1} (digest {r.FirstBadGot}, StrictMath {r.FirstBadWant})");
                sb.Append(CultureInfo.InvariantCulture, $"\n  DetMath on its first {BisectArguments} arguments (argument bits, result bits):");
                foreach (string l in Bisect(c.Fn, c.Cx, c.Cy, c.Seed, s, Math.Min(BisectArguments, r.FirstBadCount))) sb.Append('\n').Append(l);
            }
            failures.Add(sb.ToString());
            _out.WriteLine(sb.ToString());
        }
        Assert.True(failures.Count == 0, $"{failures.Count} of {classes.Count} classes differ from Java StrictMath in the {tier.Name} tier:\n"
            + string.Join("\n", failures));
    }
}

/// <summary>
/// Runs a test only when <see cref="FdlibmStrictMathTierTests.TierVariable"/> selects an optional StrictMath tier
/// whose fixture exists; otherwise it is SKIPPED with the reason, never passed.
/// </summary>
public sealed class StrictMathTierFactAttribute : FactAttribute
{
    public StrictMathTierFactAttribute()
    {
        Skip = FdlibmStrictMathTierTests.Selection().Skip;
    }
}
