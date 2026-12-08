using System.Globalization;
using System.Security.Cryptography;
using GridSim.Core.Numerics;

namespace GridSim.Tests;

/// <summary>
/// The C# mirror of tools/strictmath/StrictMathVectors.java, shared by <see cref="FdlibmStrictMathVectorTests"/> (the
/// standard tier, always on) and <see cref="FdlibmStrictMathTierTests"/> (the optional extended and deep tiers). Moved
/// here unchanged from <see cref="FdlibmStrictMathVectorTests"/>: the function map, the SplitMix64 argument generator
/// <see cref="Gen"/> and the SHA-256 result digest <see cref="Digest"/>. Any change here must be mirrored in the Java
/// generator, and changes what every pinned digest line means.
/// </summary>
internal static class StrictMathMirror
{
    /// <summary>The repository root (the directory holding GridSim.slnx), or null when it cannot be found.</summary>
    internal static string? RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GridSim.slnx"))) dir = dir.Parent;
        return dir?.FullName;
    }

    /// <summary>The directory holding the StrictMath fixtures, or null when the repository root cannot be found.</summary>
    internal static string? FixtureDir() =>
        RepoRoot() is { } root ? Path.Combine(root, "tests", "GridSim.Tests", "fixtures", "strictmath") : null;

    internal static Func<double, double> Unary(string fn) => fn switch
    {
        "sin" => DetMath.Sin,
        "cos" => DetMath.Cos,
        "tan" => DetMath.Tan,
        "asin" => DetMath.Asin,
        "acos" => DetMath.Acos,
        "atan" => DetMath.Atan,
        "exp" => DetMath.Exp,
        "expm1" => DetMath.Expm1,
        "log" => DetMath.Log,
        "log10" => DetMath.Log10,
        "sinh" => DetMath.Sinh,
        "cosh" => DetMath.Cosh,
        _ => throw new InvalidOperationException($"unknown unary function '{fn}' in the vector file"),
    };

    internal static Func<double, double, double> Binary(string fn) => fn switch
    {
        "pow" => DetMath.Pow,
        "atan2" => DetMath.Atan2,
        _ => throw new InvalidOperationException($"unknown binary function '{fn}' in the vector file"),
    };

    internal static bool IsBinary(string fn) => fn is "pow" or "atan2";

    internal static string Hex(double d) => BitConverter.DoubleToInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture);

    // Every NaN compares as the one canonical pattern (NaN payloads are not part of the StrictMath contract).
    internal static long Canon(double d) => double.IsNaN(d) ? 0x7ff8000000000000L : BitConverter.DoubleToInt64Bits(d);

    // ---- the mirror of StrictMathVectors.java's argument generator ------------------------------------------------

    internal sealed class Gen
    {
        private ulong _state;
        public Gen(long seed) { _state = (ulong)seed; }

        // SplitMix64, as Java's next(): same constants, wrapping 64-bit arithmetic.
        private ulong Next()
        {
            ulong z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        private double Unit() => (double)(Next() >> 11) * (1.0 / 9007199254740992.0);   // * 2^-53, exact

        private static double Num(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        public double Draw(string spec)
        {
            string[] p = spec.Split(':', 2);
            switch (p[0])
            {
                case "bits": return BitConverter.Int64BitsToDouble((long)Next());
                case "sub":
                {
                    ulong a = Next();
                    double v = BitConverter.Int64BitsToDouble((long)(a & 0x000fffffffffffffUL));
                    return ((long)a < 0) ? -v : v;
                }
                case "r":
                {
                    string[] q = p[1].Split(':');
                    double lo = Num(q[0]), hi = Num(q[1]);
                    return lo + (hi - lo) * Unit();
                }
                case "lu":
                {
                    string[] q = p[1].Split(':');
                    int e1 = int.Parse(q[0], CultureInfo.InvariantCulture), e2 = int.Parse(q[1], CultureInfo.InvariantCulture);
                    ulong a = Next();
                    double m = 1.0 + (double)(a >> 12) * (1.0 / 4503599627370496.0);   // * 2^-52, exact
                    int e = e1 + (int)((Next() >> 33) % (ulong)(e2 - e1 + 1));
                    double v = Math.ScaleB(m, e);   // exact: the classes keep the result normal
                    return ((a & 1UL) != 0) ? -v : v;
                }
                case "int":
                {
                    string[] q = p[1].Split(':');
                    long lo = long.Parse(q[0], CultureInfo.InvariantCulture), hi = long.Parse(q[1], CultureInfo.InvariantCulture);
                    return (double)(lo + (long)((Next() >> 11) % (ulong)(hi - lo + 1)));
                }
                case "nearpio2":
                {
                    long k = long.Parse(p[1], CultureInfo.InvariantCulture);
                    long n = (long)((Next() >> 11) % (ulong)(2 * k + 1)) - k;
                    double x = n * (Math.PI / 2);
                    int j = (int)((Next() >> 11) % 7UL) - 3;
                    for (; j > 0; j--) x = Math.BitIncrement(x);
                    for (; j < 0; j++) x = Math.BitDecrement(x);
                    return x;
                }
                case "near1":
                {
                    int e = int.Parse(p[1], CultureInfo.InvariantCulture);
                    return 1.0 + (Unit() * 2.0 - 1.0) * Math.ScaleB(1.0, -e);
                }
                case "nearm1":
                {
                    int e = int.Parse(p[1], CultureInfo.InvariantCulture);
                    return -(1.0 + (Unit() * 2.0 - 1.0) * Math.ScaleB(1.0, -e));
                }
                case "abs": return Math.Abs(Draw(p[1]));
                default: throw new InvalidOperationException($"unknown argument class '{spec}' in the vector file");
            }
        }
    }

    internal sealed class Digest : IDisposable
    {
        private readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _b = new byte[8];
        public void Add(double r)
        {
            long bits = Canon(r);
            for (int i = 0; i < 8; i++) _b[i] = (byte)(bits >> (8 * i));
            _h.AppendData(_b);
        }
        public string Done() => Convert.ToHexString(_h.GetHashAndReset()).ToLowerInvariant();
        public void Dispose() => _h.Dispose();
    }
}
