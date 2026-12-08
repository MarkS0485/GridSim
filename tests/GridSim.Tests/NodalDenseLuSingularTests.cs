using GridSim.Core.Dynamics.Emt.Nodal;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #85: the nodal DenseLu refused only a pivot below 1e-300 x max|a|, so a floating island (resistors among its own nodes,
/// no path to ground) whose elimination left a round-off pivot of order eps x scale factored "successfully" and was solved
/// with voltages of order 1e16. The floor is now relative (64 n eps x max|a|): the documented "zero or negligible" refusal.
/// </summary>
public class NodalDenseLuSingularTests
{
    // The conductance matrix of a triangle of resistors 0-1, 1-2, 2-0 with no path to ground: every row sums to zero, so it
    // is singular, but elimination leaves a last pivot of 3.65e-16 x max|a| (round-off, not an exact zero), which the old
    // 1e-300 floor accepted. The new floor is 64 x 3 x eps = 4.3e-14 x max|a|.
    private static double[] FloatingIsland()
    {
        double g01 = 1.0 / 3.3, g12 = 1.0 / 0.47, g20 = 1.0 / 12.0;
        return new[]
        {
            g01 + g20, -g01, -g20,
            -g01, g01 + g12, -g12,
            -g20, -g12, g12 + g20,
        };
    }

    [Fact]
    public void A_floating_island_is_refused_as_singular()
    {
        var lu = new DenseLu(3);
        Assert.False(lu.Factor(FloatingIsland()));
    }

    [Fact]
    public void The_same_island_with_one_node_grounded_factors_and_solves()
    {
        double[] a = FloatingIsland();
        a[0] += 1.0 / 1e6;   // a 1 MOhm path to ground at node 0: badly scaled but not singular
        var lu = new DenseLu(3);
        Assert.True(lu.Factor(a));
        var b = new[] { 1e-6, 0.0, 0.0 };   // 1 uA into node 0: every node rises to 1 V
        lu.Solve(b);
        foreach (double v in b) Assert.Equal(1.0, v, 6);
    }
}
