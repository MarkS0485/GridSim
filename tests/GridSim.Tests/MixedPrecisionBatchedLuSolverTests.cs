using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>Tier B/C reference: FP32 LU with FP64 iterative refinement against the canonical FP64 batched LU. The comparison is
/// within the stated bound, never bit identity.</summary>
public class MixedPrecisionBatchedLuSolverTests
{
    private static (double[] a, double[] b) Batch(int count, int n, int seed, Func<Random, int, int, int, double> entry)
    {
        var rng = new Random(seed);
        var a = new double[count * n * n];
        var b = new double[count * n];
        for (int s = 0; s < count; s++)
        {
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) a[s * n * n + i * n + j] = entry(rng, n, i, j);
            for (int i = 0; i < n; i++) b[s * n + i] = rng.NextDouble() * 2 - 1;
        }
        return (a, b);
    }

    private static double RelErr(double[] x, double[] y, int off, int n)
    {
        double d = 0, m = 0;
        for (int i = 0; i < n; i++) { d = Math.Max(d, Math.Abs(x[off + i] - y[off + i])); m = Math.Max(m, Math.Abs(y[off + i])); }
        return d / m;
    }

    // A diagonally dominant matrix: kappa is a small number, so the float route must be taken.
    private static double Dominant(Random r, int n, int i, int j) => i == j ? n + r.NextDouble() : r.NextDouble() * 2 - 1;

    [Fact]
    public void Well_conditioned_systems_are_refined_to_the_stated_bound_and_not_bit_identical_by_claim()
    {
        const int count = 40, n = 24;
        var (a, b) = Batch(count, n, 7, Dominant);
        var (a0, b0) = ((double[])a.Clone(), (double[])b.Clone());
        var ref64 = (double[])b.Clone();
        Assert.All(new CpuBatchedLuSolver().SolveBatch(count, n, (double[])a.Clone(), ref64), v => Assert.True(v));

        var solver = new MixedPrecisionBatchedLuSolver();
        bool[] ok = solver.SolveBatch(count, n, a, b);
        Assert.All(ok, v => Assert.True(v));
        Assert.Equal(count, solver.RefinedCount);
        Assert.Equal(0, solver.FallbackCount);
        Assert.True(solver.RefinementIterations >= 2L * count);
        Assert.Equal(a0, a);   // the float route leaves A untouched
        for (int s = 0; s < count; s++)
            Assert.True(RelErr(b, ref64, s * n, n) <= 1e-12, $"system {s}: {RelErr(b, ref64, s * n, n):E3}");
        // The residual of the refined answer is at FP64 level.
        for (int s = 0; s < count; s++)
            for (int i = 0; i < n; i++)
            {
                double r = b0[s * n + i];
                for (int j = 0; j < n; j++) r -= a0[s * n * n + i * n + j] * b[s * n + j];
                Assert.True(Math.Abs(r) <= 1e-12, $"residual {r:E3}");
            }
    }

    [Fact]
    public void An_ill_conditioned_system_falls_back_to_the_fp64_lu()
    {
        const int n = 12;   // a well-posed matrix whose last row is scaled by 1e-8: kappa about 1e8, above 1/u32
        double Scaled(Random r, int nn, int i, int j) => Dominant(r, nn, i, j) * (i == nn - 1 ? 1e-8 : 1.0);
        var (a, b) = Batch(3, n, 3, Scaled);
        var refA = (double[])a.Clone(); var refB = (double[])b.Clone();
        new CpuBatchedLuSolver().SolveBatch(3, n, refA, refB);

        var solver = new MixedPrecisionBatchedLuSolver();
        bool[] ok = solver.SolveBatch(3, n, a, b);
        Assert.Equal(3, solver.FallbackCount);
        Assert.Equal(0, solver.RefinedCount);
        Assert.All(ok, v => Assert.True(v));
        // The fallback IS the canonical arithmetic, so on a fallback system the bits are equal.
        Assert.Equal(refB, b);
    }

    [Fact]
    public void A_singular_system_fails_per_system_with_nan_and_does_not_abort_the_batch()
    {
        const int n = 4;
        var (a, b) = Batch(2, n, 5, Dominant);
        for (int i = 0; i < n; i++) a[i * n + 3] = a[i * n + 2];   // system 0: two equal columns
        bool[] ok = new MixedPrecisionBatchedLuSolver().SolveBatch(2, n, a, b);
        Assert.False(ok[0]);
        Assert.True(ok[1]);
        for (int i = 0; i < n; i++) Assert.True(double.IsNaN(b[i]));
        for (int i = 0; i < n; i++) Assert.True(double.IsFinite(b[n + i]));
    }

    [Fact]
    public void A_mixed_batch_refines_the_good_systems_and_falls_back_on_the_bad_one()
    {
        const int n = 8;
        var (a, b) = Batch(3, n, 11, Dominant);
        // system 1: nearly rank-one, kappa far above 1/u32
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) a[n * n + i * n + j] = 1.0 + (i == j ? 1e-9 : 0.0);
        var solver = new MixedPrecisionBatchedLuSolver();
        var refB = (double[])b.Clone();
        new CpuBatchedLuSolver().SolveBatch(3, n, (double[])a.Clone(), refB);
        Assert.All(solver.SolveBatch(3, n, a, b), v => Assert.True(v));
        Assert.Equal(2, solver.RefinedCount);
        Assert.Equal(1, solver.FallbackCount);
        Assert.True(RelErr(b, refB, 0, n) <= 1e-12);
        Assert.True(RelErr(b, refB, 2 * n, n) <= 1e-12);
        Assert.Equal(refB.AsSpan(n, n).ToArray(), b.AsSpan(n, n).ToArray());
    }

    [Fact]
    public void Empty_and_malformed_arguments_follow_the_batched_contract()
    {
        var s = new MixedPrecisionBatchedLuSolver();
        Assert.Empty(s.SolveBatch(0, 3, Array.Empty<double>(), Array.Empty<double>()));
        Assert.Throws<ArgumentException>(() => s.SolveBatch(1, 3, new double[8], new double[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.SolveBatch(-1, 3, new double[9], new double[3]));
    }
}
