using System.Numerics;
using GridSim.Core.Estimation;
using GridSim.Core.Estimation.Dse;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Follow-ups to the defect sweep 2026-11-28 fixes found by the static sweep of the same day: the constrained bad-data stage
/// behind a short branch (numerics-004, completing CBH-022), the DSE inverse's NaN pivot (numerics-006), the UKF's prior
/// variance (numerics-013), and negative or zero tap ratios in the sweep, the linear PMU estimator and the flow-control tap
/// loop (numerics-009, numerics-005, numerics-007), the MILP snap fallback (numerics-003) and the general eigensolver at
/// extreme scales (numerics2-007, leftovers-006, leftovers-007).
/// </summary>
public sealed class Regression1128SweepFollowUpTests
{
    private static (GridModel, MeasurementSet) ShortBranch(double x, Measurement extra)
    {
        var model = new GridModel
        {
            BaseMva = 100,
            Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq)],
            Generators = [],
            Branches = [new Branch(1, 2, 0, x)],
        };
        var set = new MeasurementSet
        {
            BaseMva = 100,
            Measurements =
            [
                new Measurement(MeasurementKind.VmPu, 1.01, .01, Bus: 1),
                new Measurement(MeasurementKind.PInjMw, 0, .01, Bus: 2, Source: "virtual-zero-injection"),
                new Measurement(MeasurementKind.QInjMvar, 0, .01, Bus: 2, Source: "virtual-zero-injection"),
                extra,
            ],
        };
        set.Validate(model);
        return (model, set);
    }

    public static TheoryData<double, int, EstimationMethod> RedundantCases()
    {
        var d = new TheoryData<double, int, EstimationMethod>();
        foreach (EstimationMethod m in new[] { EstimationMethod.Constrained, EstimationMethod.Feasible })
        {
            d.Add(1e-4, 0, m);   // a second, more precise Vm at bus 1
            d.Add(1e-4, 1, m);   // a loose Vm at bus 2
            d.Add(1e-5, 2, m);   // a Vm at bus 2
        }
        return d;
    }

    [Theory]
    [MemberData(nameof(RedundantCases))]
    public void Numerics004_constrained_bad_data_stage_behind_a_short_branch_does_not_throw(double x, int variant, EstimationMethod method)
    {
        Measurement extra = variant switch
        {
            0 => new Measurement(MeasurementKind.VmPu, 1.01, .001, Bus: 1),
            1 => new Measurement(MeasurementKind.VmPu, 1.01, .1, Bus: 2),
            _ => new Measurement(MeasurementKind.VmPu, 1.01, .01, Bus: 2),
        };
        (GridModel model, MeasurementSet set) = ShortBranch(x, extra);
        EstimationResult r = new WlsStateEstimator().Estimate(model, set, new EstimationOptions { Method = method });
        Assert.True(r.Status == EstimationStatus.Converged, $"{r.Status}");
        Assert.Equal(1.01, r.Vm[0], 9);
        Assert.Equal(1.01, r.Vm[1], 9);
        Assert.True(r.ChiSquarePassed);
    }

    [Fact]
    public void Numerics006_the_dse_inverse_refuses_a_nan_pivot()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DseLinAlg.Invert(new double[,] { { double.NaN, 0 }, { 0, 1 } }, 2));
        Assert.Contains("singular", ex.Message, StringComparison.Ordinal);
        double[,] inv = DseLinAlg.Invert(new double[,] { { 2, 0 }, { 0, 4 } }, 2);
        Assert.Equal(0.5, inv[0, 0]);
        Assert.Equal(0.25, inv[1, 1]);
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Numerics013_the_ukf_refuses_an_initial_variance_that_is_not_a_finite_positive_number(double v0)
    {
        var model = new GridModel { BaseMva = 100, Buses = [new Bus(1, BusType.Slack)], Generators = [], Branches = [] };
        Assert.Throws<ArgumentOutOfRangeException>(() => new UnscentedKalmanStateEstimator(model, initialStateVariance: v0));
    }

    private static GridModel RadialWithTap(double tap) => new()
    {
        BaseMva = 100,
        Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 10, Qd: 2)],
        Generators = [],
        Branches = [new Branch(1, 2, 0.01, 0.1, TapRatio: tap)],
    };

    [Fact]
    public void Numerics009_the_backward_forward_sweep_refuses_a_negative_tap_as_newton_does()
    {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new NewtonRaphsonPowerFlow().Solve(RadialWithTap(-1.0)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new BackwardForwardSweep().Solve(RadialWithTap(-1.0)));
        Assert.True(new BackwardForwardSweep().Solve(RadialWithTap(0.0)).Converged);
    }

    [Fact]
    public void Numerics005_the_linear_pmu_estimator_refuses_a_negative_tap()
    {
        GridModel model = RadialWithTap(-1.0);
        PmuVoltageMeasurement[] v = [new(1, Complex.One, 0.01), new(2, Complex.One, 0.01)];
        PmuCurrentMeasurement[] i = [new(1, 2, null, new Complex(0.1, 0), 0.01)];
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => LinearPmuStateEstimator.Estimate(model, v, i));
        Assert.True(LinearPmuStateEstimator.Estimate(RadialWithTap(0.0), v, i).Converged);
    }

    [Fact]
    public void Numerics007_a_reactive_flow_control_steps_a_ratio_of_zero_from_one()
    {
        // The stored ratio 0 is MATPOWER's "a line", stamped as 1.0. The control is asked to raise its tap (the band is
        // below any reachable flow); the first step must go from 1.0 to 1.0125, not from 0 to 0.0125 (an 80:1 transformer).
        var model = new GridModel
        {
            BaseMva = 100,
            Buses = [new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 10, Qd: 5)],
            Generators = [],
            Branches = [new Branch(1, 2, 0.01, 0.1, TapRatio: 0.0, Name: "T1", IsTransformer: true)],
            TransformerFlowControls = [new TransformerFlowControl("T1", 1, TransformerFlowKind.ReactivePower, -1000, -999, 0.9, 1.1, 0.0125)],
        };
        PowerFlowResult r = new SteadyStateSolver().Solve(model);
        // The band cannot be met, so the control runs to its limit (1.1) and the result may say so; the network must stay
        // a 1.0 to 1.1 transformer (the old first step made it 0.0125:1 and bus 2 collapsed to 0.01 pu).
        Assert.True(r.Vm[1] > 0.7 && r.Vm[1] < 1.3, $"Vm2 {r.Vm[1]}");
    }

    [Fact]
    public void Numerics003_a_rejected_snap_keeps_the_lp_point_when_the_clamp_breaks_a_row()
    {
        // 1e6 x0 + x1 = 5 with x0 in [0, 10]: the LP left x0 at -1e-7 (inside the simplex's own post-solve tolerance), so
        // both the snap and the plain clamp put it on 0 and break the row by 0.1. The LP's own point must be kept.
        var lp = new SparseLpProblem(1, 2, [(0, 0, 1e6), (0, 1, 1.0)], [5.0], [1.0, 0.0], [0.0, 0.0], [10.0, 10.0]);
        double[] solved = [-1e-7, 5.1];
        double[] result = (double[])solved.Clone();
        MilpBranchAndBound.SnapContinuous(lp, [false, false], [0.0, 0.0], [10.0, 10.0], result, solved, new MilpOptions());
        Assert.True(Math.Abs(1e6 * result[0] + result[1] - 5.0) <= 1e-9, $"row residual {1e6 * result[0] + result[1] - 5.0}");
        // A snap that keeps the row is made exactly as before.
        double[] near = [1e-12, 5.0];
        double[] r2 = (double[])near.Clone();
        var lp2 = new SparseLpProblem(1, 2, [(0, 0, 1.0), (0, 1, 1.0)], [5.0], [1.0, 0.0], [0.0, 0.0], [10.0, 10.0]);
        MilpBranchAndBound.SnapContinuous(lp2, [false, false], [0.0, 0.0], [10.0, 10.0], r2, near, new MilpOptions());
        Assert.Equal(0.0, r2[0]);
        Assert.Equal(5.0, r2[1]);
    }

    private static readonly double[,] Dense3 = { { 1, 2, 3 }, { 4, 5, 6 }, { 7, 8, 10 } };

    private static double[,] Scaled(double[,] a, double s)
    {
        int n = a.GetLength(0);
        var m = new double[n, n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) m[i, j] = a[i, j] * s;
        return m;
    }

    private static void AssertSameSpectrum(Complex[] reference, Complex[] scaled, double s)
    {
        Complex[] r = reference.OrderBy(z => z.Real).ThenBy(z => z.Imaginary).ToArray();
        Complex[] e = scaled.Select(z => z / s).OrderBy(z => z.Real).ThenBy(z => z.Imaginary).ToArray();
        Assert.Equal(r.Length, e.Length);
        for (int i = 0; i < r.Length; i++)
            Assert.True((r[i] - e[i]).Magnitude <= 1e-12 * Math.Max(1.0, r[i].Magnitude), $"eigenvalue {i}: {e[i]} vs {r[i]}");
    }

    [Theory]
    [InlineData(1e-170)]
    [InlineData(1e-200)]
    [InlineData(1e160)]
    [InlineData(1e200)]
    public void Numerics2_007_general_eigen_reduces_a_dense_matrix_at_extreme_scale(double s)
        => AssertSameSpectrum(GeneralEigen.Eigenvalues(Dense3), GeneralEigen.Eigenvalues(Scaled(Dense3, s)), s);

    [Theory]
    [InlineData(1e154)]
    [InlineData(1e-158)]
    public void Leftovers006_the_francis_shift_does_not_overflow_on_a_wide_diagonal(double s)
    {
        double[,] t = { { 1, 1e-4, 0 }, { 1e-4, 2.5, 1e-4 }, { 0, 1e-4, 4 } };
        AssertSameSpectrum(GeneralEigen.Eigenvalues(t), GeneralEigen.Eigenvalues(Scaled(t, s)), s);
    }

    [Theory]
    [InlineData(1e-12)]
    [InlineData(1e-9)]
    [InlineData(1e-170)]
    [InlineData(1e160)]
    public void Leftovers007_decompose_works_on_a_small_matrix(double s)
    {
        IReadOnlyList<GeneralEigen.Eigenpair> refPairs = GeneralEigen.Decompose(Dense3);
        IReadOnlyList<GeneralEigen.Eigenpair> pairs = GeneralEigen.Decompose(Scaled(Dense3, s));
        Assert.Equal(refPairs.Count, pairs.Count);
        for (int k = 0; k < pairs.Count; k++)
        {
            Assert.True((pairs[k].Value / s - refPairs[k].Value).Magnitude <= 1e-12 * refPairs[k].Value.Magnitude, $"value {k}");
            for (int i = 0; i < 3; i++)
                Assert.True((pairs[k].Right[i] - refPairs[k].Right[i]).Magnitude <= 1e-8, $"vector {k}[{i}]");
        }
    }
}
