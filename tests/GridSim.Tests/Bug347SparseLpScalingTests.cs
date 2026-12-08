using GridSim.Core.Numerics;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #347: a feasible, bounded LP whose right-hand side and bounds (or costs) are far from 1 is solved: an unscaled solve that
/// ends without an optimum is retried once on the same LP scaled by powers of two (exact), and the optimum is scaled back
/// exactly. An LP that reaches its optimum unscaled is never retried, so it gives the same bits as before.
/// </summary>
public sealed class Bug347SparseLpScalingTests
{
    private static long Bits(double v) => BitConverter.DoubleToInt64Bits(v);

    // minimise x1 + 2 x2 subject to x1 + x2 = b, 0 <= x <= u.
    private static SparseLpProblem TwoColumn(double b, double u, double c1 = 1.0, double c2 = 2.0) =>
        new(1, 2, new List<(int, int, double)> { (0, 0, 1.0), (0, 1, 1.0) }, [b], [c1, c2], [0.0, 0.0], [u, u]);

    [Fact]
    public void The_leftovers_002_lp_reaches_its_optimum()
    {
        // x1 + x2 = 5e12, 0 <= x <= 4e12: the cheaper x1 takes its bound, so x = (4e12, 1e12) and c'x = 6e12. The unscaled
        // solve stopped at the iteration cap; the retry solves the LP scaled by 2^-42 (b 1.137, u 0.909). The scaled solve
        // meets the 1e-9 relative tolerances, and the scaling back is exact, so the optimum holds to 1e-7 relative (the
        // same allowance the generated-LP test gives the method against the simplex).
        SparseLpResult r = SparseInteriorPointLp.Solve(TwoColumn(5e12, 4e12));
        Assert.True(r.Optimal, r.Message);
        Assert.True(Math.Abs(r.Objective - 6e12) <= 1e-7 * 6e12, $"objective {r.Objective:R}");
        Assert.True(Math.Abs(r.X[0] - 4e12) <= 1e-7 * 5e12, $"x1 {r.X[0]:R}");
        Assert.True(Math.Abs(r.X[1] - 1e12) <= 1e-7 * 5e12, $"x2 {r.X[1]:R}");
        Assert.True(Math.Abs(r.X[0] + r.X[1] - 5e12) <= 1e-7 * 5e12, "A x = b");
    }

    [Fact]
    public void The_retry_is_the_small_lp_scaled_back_bit_for_bit()
    {
        // The large LP is exactly 2^42 times the small one in b and the bounds (1.25 * 2^42 has binary order 42, so the retry
        // scales by 2^-42 and solves the small LP itself). Its optimum is the small optimum times 2^42 in x, bit for bit, with
        // the same multipliers and iterations; the objective is c'x of the original data.
        SparseLpResult small = SparseInteriorPointLp.Solve(TwoColumn(1.25, 1.0));
        Assert.True(small.Optimal, small.Message);
        SparseLpResult large = SparseInteriorPointLp.Solve(TwoColumn(Math.ScaleB(1.25, 42), Math.ScaleB(1.0, 42)));
        Assert.True(large.Optimal, large.Message);
        Assert.Contains("scaled by 2^-42", large.Message, StringComparison.Ordinal);
        Assert.Equal(small.Iterations, large.Iterations);
        Assert.Equal(small.X.Select(v => Bits(Math.ScaleB(v, 42))), large.X.Select(Bits));
        Assert.Equal(small.Y.Select(Bits), large.Y.Select(Bits));
        Assert.Equal(small.LowerDual.Select(Bits), large.LowerDual.Select(Bits));
        Assert.Equal(small.UpperDual.Select(Bits), large.UpperDual.Select(Bits));
        Assert.Equal(Bits(large.X[0] * 1.0 + large.X[1] * 2.0), Bits(large.Objective));
    }

    [Fact]
    public void Large_costs_reach_the_optimum_too()
    {
        // The small LP with c scaled by 2^50: the same x, and the objective and multipliers 2^50 times the small ones.
        // Whether the unscaled solve or the retry reaches it, the optimum holds to 1e-7 relative.
        SparseLpResult small = SparseInteriorPointLp.Solve(TwoColumn(1.25, 1.0));
        SparseLpResult big = SparseInteriorPointLp.Solve(TwoColumn(1.25, 1.0, Math.ScaleB(1.0, 50), Math.ScaleB(2.0, 50)));
        Assert.True(big.Optimal, big.Message);
        double want = Math.ScaleB(small.Objective, 50);
        Assert.True(Math.Abs(big.Objective - want) <= 1e-7 * Math.Abs(want), $"objective {big.Objective:R} against {want:R}");
        Assert.True(Math.Abs(big.X[0] - 1.0) <= 1e-7 && Math.Abs(big.X[1] - 0.25) <= 1e-7, $"x {big.X[0]:R}, {big.X[1]:R}");
    }

    [Fact]
    public void An_infeasible_well_scaled_lp_is_not_retried()
    {
        // x1 + x2 = 5 with 0 <= x <= 1: no feasible point. Its data (order 2) are inside the dead band, so the result is the
        // unscaled method's, with no mention of a scaled retry.
        SparseLpResult r = SparseInteriorPointLp.Solve(TwoColumn(5.0, 1.0, 1.0, 1.0));
        Assert.False(r.Optimal);
        Assert.DoesNotContain("scaled by", r.Message, StringComparison.Ordinal);
    }
}
