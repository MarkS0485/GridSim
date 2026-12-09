using System.Numerics;
using GridSim.Core.Analysis.DynamicsStudy;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.Models.Adaptive;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D2 (2026-12-06), the #350 tail and dynamics. Each test names its tracker id. The #350 re-pins
/// themselves live in the tests they re-pin (ClassicalCctStepQuantisedTests, WeccRegcBReecDTests, WeccWindTests,
/// Doc12StabilityDynamicsTests, Cf1OpenCodeFindingsTests); these are the new regression tests of the dynamics fixes.
/// </summary>
public sealed class RegressionDeferredD2Tests
{
    private static (GridModel Model, PowerFlowResult Pf, double[] Xdp) Case9()
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(model);
        Assert.True(pf.Converged);
        var xdp = new double[model.Generators.Count];
        for (int i = 0; i < xdp.Length; i++) xdp[i] = IeeeCases.Wscc9TransientReactancePu[model.Generators[i].Bus];
        return (model, pf, xdp);
    }

    // ------------------------------------------------------------------------------------------ #180 classical fixed point

    [Fact]
    public void Bug180_an_undisturbed_classical_run_is_stationary_bit_for_bit()
    {
        // Pm is now formed by the kernel's own arithmetic, so d(omega)/dt is exactly 0 at t = 0: every sample of an
        // undisturbed run keeps delta0's bits and a speed deviation of exactly 0 (before: about 1e-21 in omega per step).
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        ClassicalInit.Prepared p = ClassicalInit.FromSolvedCase(model, pf, xdp);
        Assert.Equal(ClassicalMultiMachine.ElectricalPowerAt(p.Eq, p.Delta0, p.YReduced), p.Pm);
        ClassicalMultiMachine.Result r = ClassicalMultiMachine.Simulate(p.H, new double[p.H.Length], p.Pm, p.Eq, p.Delta0, p.YReduced,
            model.FrequencyHz, 0.002, 1.0);
        for (int i = 0; i < r.Machines.Count; i++)
        {
            long d0 = BitConverter.DoubleToInt64Bits(p.Delta0[i]);
            Assert.All(r.Machines[i].DeltaRad, d => Assert.Equal(d0, BitConverter.DoubleToInt64Bits(d)));
            Assert.All(r.Machines[i].SpeedPu, w => Assert.Equal(0L, BitConverter.DoubleToInt64Bits(w)));
        }
    }

    // ------------------------------------------------------------------------------------------ #927 covering step count

    [Theory]
    [InlineData(0.0024, 3)]   // 2.4 steps: Math.Round gave 2, short of the request
    [InlineData(0.0025, 3)]   // 2.5 steps: Math.Round gave 2 (to even)
    [InlineData(0.0026, 3)]   // 2.6 steps: 3 either way
    [InlineData(0.003, 3)]    // a whole number of steps up to rounding: unchanged
    [InlineData(0.0, 0)]
    public void Bug927_a_classical_run_covers_at_least_the_requested_duration(double duration, int steps)
    {
        double[] h = { 3.0, 4.0 }, pm = { 0.0, 0.0 }, eq = { 1.0, 1.0 }, delta0 = { 0.0, 0.0 };
        var y = new Complex[2, 2];
        y[0, 0] = new Complex(0.0, -5.0); y[1, 1] = new Complex(0.0, -5.0); y[0, 1] = new Complex(0.0, 5.0); y[1, 0] = new Complex(0.0, 5.0);
        ClassicalMultiMachine.Result r = ClassicalMultiMachine.Simulate(h, new double[2], pm, eq, delta0, y, 50.0, 0.001, duration);
        IReadOnlyList<double> t = r.Machines[0].TimeSeconds;
        Assert.Equal(steps + 1, t.Count);
        Assert.True(t[^1] >= duration - 0.001 * MultiMachineSubtransient.StageTimeToleranceSteps, $"ends at {t[^1]:R} s, before {duration:R} s");
        Assert.Equal((double)steps, MultiMachineSubtransient.CoveringStepCount(duration, 0.001));
    }

    [Fact]
    public void Bug927_whole_step_durations_take_the_count_math_round_gave()
    {
        // A ratio within a millionth of a step of a whole number keeps that number whichever side rounding put it.
        foreach ((double d, double h) in new[] { (3.0, 0.005), (8.0, 0.005), (5.372, 0.002), (1.5, 0.002), (0.3, 0.1) })
            Assert.Equal(Math.Round(d / h), MultiMachineSubtransient.CoveringStepCount(d, h));
    }

    // ------------------------------------------------------------------------------------------ #647 event locator

    [Fact]
    public void Bug647_the_event_locator_meets_a_tolerance_that_needs_more_than_200_halvings()
    {
        // From [0, 1] to 1e-70 needs ceil(log2(1e70)) = 233 halvings; the old cap of 200 returned a 6e-61 s bracket.
        double root = 1e-75;
        LocatedEvent e = EventLocator.Locate(0.0, 1.0, 1e-70, t => t >= root);
        Assert.True(e.HighSeconds - e.LowSeconds <= 1e-70, $"bracket {e.HighSeconds - e.LowSeconds:R} s");
        Assert.True(e.LowSeconds < root && root <= e.HighSeconds);
        Assert.Equal(233, e.Bisections);
    }

    [Fact]
    public void Bug647_a_tolerance_below_double_resolution_is_refused_not_returned_unmet()
    {
        // Near t = 1 s adjacent doubles are 2.2e-16 s apart, so a 1e-20 s bracket does not exist.
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => EventLocator.Locate(0.5, 1.0, 1e-20, t => t >= 0.75));
        Assert.Contains("finer than double precision can resolve", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------ #652 CMLD internal solve

    private static CompositeLoadData.Network StaticOnlyNetwork(double ps0) => new()
    {
        N = 1.0, Xt = 0.1, Bl = 0.0, Bf = 0.0, Zf = new Complex(0.01, 0.1), Vlow = 0.7, StaticFraction = 1.0,
        Ps0 = ps0, Qs0 = 0.0, V0f = 1.0, Ymotor = Complex.Zero, Who = "CMLD test",
    };

    [Fact]
    public void Bug652_an_internal_network_solve_that_hits_its_cap_is_not_converged()
    {
        // A 2.35 pu constant-power static load just short of the feeder's transfer limit: the fixed-point iteration is still
        // moving by about 1.6e-9 pu after its 100 iterations (tolerance 1e-13), measured with the same iteration off-line.
        var ex = Assert.Throws<InvalidOperationException>(() => StaticOnlyNetwork(2.35).Solve(Complex.One, Complex.Zero, Complex.One));
        Assert.Contains("CMLD test: NOT CONVERGED", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug652_a_converged_internal_solve_is_returned_as_before()
    {
        // 1 pu through the same feeder converges in 13 iterations to V_F = 0.9472 - j0.2 pu.
        (_, Complex vf, _) = StaticOnlyNetwork(1.0).Solve(Complex.One, Complex.Zero, Complex.One);
        Assert.True(Math.Abs(vf.Real - 0.947213595499959) < 1e-9 && Math.Abs(vf.Imaginary + 0.2) < 1e-9, $"V_F {vf}");
    }

    // ------------------------------------------------------------------------------------------ #708 motor D run curves

    [Theory]
    [InlineData("Kp1")]
    [InlineData("Kq1")]
    [InlineData("Kp2")]
    [InlineData("Kq2")]
    public void Bug708_a_negative_run_curve_coefficient_is_refused_by_name(string which)
    {
        AcMotorParameters ok = AcMotorParameters.Wecc(0.8, 0.97, 0.6, 9999.0, 0.124, 0.114);
        ok.Check("CMLD test");
        AcMotorParameters bad = which switch
        {
            "Kp1" => ok with { Kp1 = -0.5 },
            "Kq1" => ok with { Kq1 = -0.5 },
            "Kp2" => ok with { Kp2 = -0.5 },
            _ => ok with { Kq2 = -0.5 },
        };
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => bad.Check("CMLD test"));
        Assert.Contains("motor D " + which + " must be a finite number, 0 or above", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------ #993 bus-set match

    [Fact]
    public void Bug993_subtransient_init_refuses_a_converged_result_of_another_network()
    {
        GridModel case9 = IeeeCases.Case9();
        GridModel case14 = IeeeCases.Case14();
        PowerFlowResult other = new NewtonRaphsonPowerFlow().Solve(case14);
        Assert.True(other.Converged);
        var data = case9.Generators.Select(g => new SubtransientInit.MachineData(Math.Max(g.H, 1.0), 0.0,
            0.9, 0.2, 0.15, 0.8, 0.3, 0.15, 8.0, 0.03, 0.4, 0.05)).ToList();
        var ex = Assert.Throws<ArgumentException>(() => SubtransientInit.FromSolvedCase(case9, other, data));
        Assert.Equal("result", ex.ParamName);
        Assert.Contains("is not a solve of this model", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------ #1269 spread up to the trip

    [Fact]
    public void Bug1269_a_tripped_machine_is_connected_up_to_its_trip_sample()
    {
        double[] time = Enumerable.Range(0, 11).Select(k => k * 0.01).ToArray();   // 0 .. 0.1 s
        int[] last = DynamicsStudyRunner.LastConnectedSample(4, time, new (int, double)[]
        {
            (1, 0.05),                       // a scheduled trip at a sample: connected through that sample
            (2, 0.055),                      // between samples: the kernel applies it at the next one (0.06 s)
            (2, 0.08),                       // a later trip of the same slot: the earliest wins
            (3, double.NegativeInfinity),    // a trip of unknown time: left out from the start, as before
            (7, 0.01), (-1, 0.01),           // slots outside the machines are ignored
        });
        Assert.Equal(new[] { int.MaxValue, 5, 6, -1 }, last);
        // A trip after the last sample leaves the machine in at every sample.
        Assert.Equal(new[] { int.MaxValue }, DynamicsStudyRunner.LastConnectedSample(1, time, new[] { (0, 0.5) }));
    }

    // ------------------------------------------------------------------------------------------ #755 adaptive CCT rows

    [Fact]
    public void Bug755_adaptive_row_metrics_are_nullable_so_a_cct_row_can_say_not_evaluated()
    {
        var row = new DynamicsAdaptiveRow(0, "cct", DynamicsCaseKind.CriticalClearing, "Stable", null, 0, 0, 0, 0.0, 0.0, 0,
            null, null, null, null, null, null, null, null);
        Assert.Null(row.StayedInSynchronism);
        Assert.Null(row.MaxAngleSpreadDeg);
        Assert.DoesNotContain("\"StayedInSynchronism\":true", System.Text.Json.JsonSerializer.Serialize(row), StringComparison.Ordinal);
    }
}
