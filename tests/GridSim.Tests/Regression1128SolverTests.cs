using GridSim.Core.Analysis;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28, linear and mixed-integer programs and the fast-decoupled power flow: a bounds-only sparse LP
/// (CBH-009), the MILP's continuous snap (CBH-010), the structured DC-OPF simplex's Optimal check (CBH-020) and the
/// fast-decoupled engine's negative magnitudes (CBH-015).
/// </summary>
public sealed class Regression1128SolverTests
{
    [Fact]
    public void CBH009_a_bounds_only_sparse_lp_is_solved()
    {
        SparseSimplexResult r = SparseBoundedSimplex.Solve(new SparseLpProblem(0, 1, Array.Empty<(int, int, double)>(), Array.Empty<double>(), [-1.0], [0.0], [1.0]));
        Assert.Equal(SparseSimplexStatus.Optimal, r.Status);
        Assert.Equal(1.0, r.X[0]);
        Assert.Equal(-1.0, r.Objective);
        // Two columns, one at each bound, and a free column with no cost.
        SparseSimplexResult two = SparseBoundedSimplex.Solve(new SparseLpProblem(0, 3, Array.Empty<(int, int, double)>(), Array.Empty<double>(),
            [2.0, -3.0, 0.0], [-1.0, 0.0, double.NegativeInfinity], [4.0, 5.0, double.PositiveInfinity]));
        Assert.Equal(SparseSimplexStatus.Optimal, two.Status);
        Assert.Equal(-1.0, two.X[0]);
        Assert.Equal(5.0, two.X[1]);
        Assert.Equal(-17.0, two.Objective);
        // An improving free column with no row is unbounded.
        SparseSimplexResult unb = SparseBoundedSimplex.Solve(new SparseLpProblem(0, 1, Array.Empty<(int, int, double)>(), Array.Empty<double>(),
            [-1.0], [0.0], [double.PositiveInfinity]));
        Assert.Equal(SparseSimplexStatus.Unbounded, unb.Status);
        // The MILP on the same bounds-only relaxation.
        MilpResult m = MilpBranchAndBound.Solve(new MilpProblem(new SparseLpProblem(0, 1, Array.Empty<(int, int, double)>(), Array.Empty<double>(), [-1.0], [0.0], [3.5]), [true]));
        Assert.Equal(MilpStatus.Optimal, m.Status);
        Assert.Equal(3.0, m.X![0]);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1e9)]
    public void CBH010_the_milp_incumbent_keeps_its_equality_rows(double cost)
    {
        var lp = new SparseLpProblem(1, 2, [(0, 1, 1e6)], [0.0005], [0.0, cost], [0.0, 0.0], [0.0, 1.0]);
        SparseSimplexResult relaxed = SparseBoundedSimplex.Solve(lp);
        MilpResult r = MilpBranchAndBound.Solve(new MilpProblem(lp, [true, false]));
        Assert.Equal(MilpStatus.Optimal, r.Status);
        Assert.True(Math.Abs(1e6 * r.X![1] - 0.0005) <= 1e-9 * (1 + 0.0005), FormattableString.Invariant($"row residual {1e6 * r.X[1] - 0.0005:R}"));
        Assert.Equal(relaxed.Objective, r.Objective, 12);
    }

    [Fact]
    public void CBH010_a_snap_that_keeps_the_rows_is_still_made()
    {
        // x1 + x2 = 1, 0 <= x <= 1, minimise x1: the LP lands x1 on 0 and x2 on 1; the snap keeps both exact.
        var lp = new SparseLpProblem(1, 2, [(0, 0, 1.0), (0, 1, 1.0)], [1.0], [1.0, 0.0], [0.0, 0.0], [1.0, 1.0]);
        MilpResult r = MilpBranchAndBound.Solve(new MilpProblem(lp, [false, true]));
        Assert.Equal(MilpStatus.Optimal, r.Status);
        Assert.Equal(0.0, r.X![0]);
        Assert.Equal(1.0, r.X[1]);
    }

    [Fact]
    public void CBH020_the_structured_dc_opf_simplex_does_not_return_an_out_of_bounds_point_as_optimal()
    {
        var p = new DcOpfSecuritySimplex.Problem(2, 1, 2, [0, 1], [-5e-10, 0.0], [10000.0, 1e-6], [-1.0, 0.0, 0.0], [0.0, 0.0, 0.0], [10000.0, 10000.0, 2e-6]);
        // The dense reference refuses the drifted point; the structured solver must agree with it.
        var dense = Assert.Throws<InvalidOperationException>(() => BoundedSimplex.Solve(new double[,] { { 1, 1, 0 }, { -5e-10, 0, 1 } }, p.B, p.C, p.Lo, p.Hi));
        Assert.Contains("basis drifted", dense.Message, StringComparison.Ordinal);
        var structured = Assert.Throws<InvalidOperationException>(() => DcOpfSecuritySimplex.Solve(p));
        Assert.Contains("basis drifted", structured.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => DcOpfSecuritySimplex.SolveDetailed(p));
    }

    private static GridModel ReversedStart(bool zip) => new()
    {
        BaseMva = 100,
        Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Qd: 10, VaDeg: 180, Zip: zip ? new ZipLoad(Bq: 1, Cq: 0) : null)],
        Generators = [],
        Branches = [new Branch(1, 2, 0, 1)],
    };

    [Theory]
    [InlineData(true, FdlfVariant.XB)]
    [InlineData(true, FdlfVariant.BX)]
    [InlineData(false, FdlfVariant.XB)]
    [InlineData(false, FdlfVariant.BX)]
    public void CBH015_fast_decoupled_never_reports_a_negative_voltage_magnitude(bool zip, FdlfVariant variant)
    {
        GridModel model = ReversedStart(zip);
        PowerFlowResult r = new FastDecoupledPowerFlow(variant).Solve(model, new PowerFlowOptions { EnforceQLimits = false, MaxIterations = 100 });
        Assert.True(r.Vm[1] >= 0, $"Vm2 {r.Vm[1]}");
        if (!r.Converged) return;
        // A converged state must satisfy the bus-2 equations with its true magnitude (X = 1 pu, R = 0, slack 1 pu at 0):
        // P2 = V sin(theta) = 0 and Q2 = V^2 - V cos(theta) = -Qload, with Qload = 0.1 V (constant current) or 0.1 (constant power).
        double v = r.Vm[1], th = r.VaDeg[1] * Math.PI / 180.0;
        double qLoad = zip ? 0.1 * v : 0.1;
        Assert.True(Math.Abs(v * Math.Sin(th)) < 1e-6, $"P residual at Vm {v}, Va {r.VaDeg[1]}");
        Assert.True(Math.Abs(v * v - v * Math.Cos(th) + qLoad) < 1e-6, $"Q residual at Vm {v}, Va {r.VaDeg[1]}");
        if (zip)
        {
            PowerFlowResult nr = new NewtonRaphsonPowerFlow().Solve(model, new PowerFlowOptions { EnforceQLimits = false, MaxIterations = 100 });
            Assert.True(nr.Converged);
            Assert.Equal(nr.Vm[1], v, 6);
        }
    }
}
