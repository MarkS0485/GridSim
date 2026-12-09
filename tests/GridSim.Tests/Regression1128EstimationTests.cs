using System.Numerics;
using GridSim.Core.Estimation;
using GridSim.Core.Estimation.Dse;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28, state estimation: the Constrained WLS gate on short branches (CBH-022), the linear PMU estimator's
/// success flag (CBH-013), the frequency/RoCoF filter's covariance update (CBH-007) and the EKF's initial variance (CBH-014).
/// </summary>
public sealed class Regression1128EstimationTests
{
    private static GridModel OneSlack() => new()
    {
        BaseMva = 100,
        Buses = [new Bus(1, BusType.Slack)],
        Generators = [],
        Branches = [],
    };

    private static (GridModel Model, MeasurementSet Set) ShortBranch(double x)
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
            ],
        };
        set.Validate(model);
        return (model, set);
    }

    [Theory]
    [InlineData(1e-4)]
    [InlineData(1e-5)]
    public void CBH022_constrained_wls_estimates_a_zero_injection_bus_behind_a_short_branch(double x)
    {
        (GridModel model, MeasurementSet set) = ShortBranch(x);
        var r = new WlsStateEstimator().Estimate(model, set, new EstimationOptions { Method = EstimationMethod.Constrained });
        Assert.True(r.Status == EstimationStatus.Converged, $"X={x}: {r.Status}");
        Assert.Equal(1.01, r.Vm[0], 12);
        Assert.Equal(1.01, r.Vm[1], 12);
        Assert.Equal(0.0, r.VaDeg[1], 9);
    }

    [Fact]
    public void CBH022_the_ordinary_branch_case_is_unchanged()
    {
        (GridModel model, MeasurementSet set) = ShortBranch(.01);
        var r = new WlsStateEstimator().Estimate(model, set, new EstimationOptions { Method = EstimationMethod.Constrained });
        Assert.Equal(EstimationStatus.Converged, r.Status);
        Assert.Equal(1.01, r.Vm[1], 12);
    }

    [Fact]
    public void CBH013_a_non_finite_linear_pmu_state_is_not_reported_converged()
    {
        foreach (PmuVoltageMeasurement m in new[]
        {
            new PmuVoltageMeasurement(1, new Complex(double.MaxValue, 0), 0.01),
            new PmuVoltageMeasurement(1, Complex.One, 1e155),
        })
        {
            LinearPmuResult r = LinearPmuStateEstimator.Estimate(OneSlack(), [m], Array.Empty<PmuCurrentMeasurement>());
            Assert.False(r.Converged, $"V={m.Value} sigma={m.Sigma}: Vm={r.Vm[0]} J={r.ObjectiveJ}");
            Assert.True(double.IsNaN(r.Vm[0]) && double.IsNaN(r.VaDeg[0]) && double.IsNaN(r.ObjectiveJ));
        }
        LinearPmuResult ok = LinearPmuStateEstimator.Estimate(OneSlack(), [new PmuVoltageMeasurement(1, Complex.One, 0.01)], Array.Empty<PmuCurrentMeasurement>());
        Assert.True(ok.Converged);
        Assert.Equal(1.0, ok.Vm[0]);
    }

    [Fact]
    public void CBH007_a_precise_measurement_does_not_collapse_the_frequency_variance_to_zero()
    {
        var f = new FrequencyRocofFilter(initialFreqHz: 50, freqProcessStd: 0, rocofProcessStd: 0);
        FrequencyRocofEstimate e1 = f.Step(50, 1e-8, 0);
        Assert.True(e1.FreqSigma > 0, "the first posterior sigma is zero");
        Assert.True(Math.Abs(e1.FreqSigma - 1e-8) <= 1e-22, FormattableString.Invariant($"sigma {e1.FreqSigma:R}"));
        FrequencyRocofEstimate e2 = f.Step(50.00000002, 1e-8, 0);
        // Two equally precise measurements: the second gets half the weight.
        Assert.True(Math.Abs(e2.FreqHz - 50.00000001) <= 1e-12, FormattableString.Invariant($"F {e2.FreqHz:R}"));
        Assert.True(Math.Abs(e2.FreqSigma - 1e-8 / Math.Sqrt(2)) <= 1e-22, FormattableString.Invariant($"sigma {e2.FreqSigma:R}"));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void CBH014_the_ekf_refuses_an_initial_variance_that_is_not_a_finite_positive_number(double v0)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KalmanStateEstimator(OneSlack(), initialStateVariance: v0));
    }
}
