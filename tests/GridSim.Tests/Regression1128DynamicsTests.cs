using System.Numerics;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.Models.Adaptive;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28, dynamics: the adaptive critical-clearing-time search terminates whatever tolerance it is given (CBH-011);
/// the adaptive step controller rejects a non-finite state (CBH-008); the documented boundary stretch of the adaptive swing kernel
/// (CBH-012); the RMS error control's smallest step (CBH-016) and close events (CBH-017).
/// </summary>
public sealed class Regression1128DynamicsTests
{
    [Fact]
    public void CBH011_a_tolerance_below_the_double_spacing_ends_at_adjacent_doubles_instead_of_looping()
    {
        int calls = 0;
        AdaptiveCct.Result r = AdaptiveCct.Search(t =>
        {
            if (++calls > 1000) throw new InvalidOperationException("the search did not terminate");
            return t < 0.5;
        }, 1.0, 1e-20);
        Assert.Equal(AdaptiveCct.Bracketed, r.Disposition);
        Assert.NotNull(r.UnstableSeconds);
        double hi = r.UnstableSeconds!.Value;
        Assert.True(r.StableSeconds < 0.5 && hi >= 0.5);
        Assert.Equal(Math.BitIncrement(r.StableSeconds), hi);
        Assert.True(hi - r.StableSeconds > r.ToleranceSeconds);
        Assert.Contains("adjacent", r.Note, StringComparison.Ordinal);
        Assert.Equal(calls, r.Trials);
    }

    [Fact]
    public void CBH011_an_ordinary_tolerance_brackets_as_before()
    {
        AdaptiveCct.Result r = AdaptiveCct.Search(t => t < 0.5, 1.0, 1e-3);
        Assert.Equal(AdaptiveCct.Bracketed, r.Disposition);
        Assert.True(r.UnstableSeconds!.Value - r.StableSeconds <= 1e-3);
        Assert.Equal(12, r.Trials);
        Assert.Equal("bisected on clearing times that are not rounded to a step; monotone stability assumed (no pocket probe)", r.Note);
    }

    private sealed class HugeSlopeOde : IAdaptiveOde
    {
        public int Dimension => 1;
        public void Derivative(double t, double[] y, double[] dydt) => dydt[0] = 1e308;
    }

    [Fact]
    public void CBH008_a_step_to_an_infinite_state_is_rejected()
    {
        var c = new AdaptiveStepController(new AdaptiveOptions());
        var yNew = new double[1];
        double err = c.Step(new HugeSlopeOde(), 0, [double.MaxValue], 0.01, yNew);
        Assert.True(double.IsPositiveInfinity(yNew[0]));
        Assert.True(double.IsPositiveInfinity(err), $"err {err}");
    }

    private sealed class ZeroNetwork : IRmsNetwork
    {
        public int Machines => 1;
        public int Converters => 0;
        public (Complex[] MachineCurrents, Complex[] ConverterVoltages) Solve(Complex[] emf, Complex[] converterCurrents) => ([Complex.Zero], []);
    }

    [Fact]
    public void CBH012_the_documented_boundary_stretch_is_at_most_a_tenth_of_the_step()
    {
        // MaxStepSeconds is the largest step the controller CHOOSES; a step that would leave no more than a tenth of itself
        // before an event or the end is stretched onto it (documented on AdaptiveOptions). 0.054 s = 1.08 x 0.05 s: one step.
        foreach ((double dur, double[] times) in new[] { (0.054, new[] { 0.0, 0.054 }), (0.056, new[] { 0.0, 0.05, 0.056 }) })
        {
            var p = new AdaptiveSwingProblem
            {
                H = [5.0], D = [0.0], Pm = [0.0], Eqpp = [1.0], Edpp = [0.0], Delta0 = [0.0], F0 = 50, DurationSeconds = dur,
                Topology = new StageListTopology(new ZeroNetwork(), Array.Empty<(double, IRmsNetwork, string)>(), 1),
                Options = new AdaptiveOptions(InitialStepSeconds: 0.05, MaxStepSeconds: 0.05),
            };
            var r = AdaptiveSwingKernel.Run(p);
            Assert.Equal(times, r.TimeSeconds);
            Assert.True(r.MaxStepSeconds <= 1.1 * 0.05);
        }
    }

    private static MultiMachineSubtransient.Result ZeroTrace(RmsStepSchedule s, double duration)
    {
        double[] times = s.Expand(duration).Times, zeros = new double[times.Length];
        return new MultiMachineSubtransient.Result([new MultiMachineSubtransient.MachineTrace(times, zeros, zeros, zeros, zeros, zeros, zeros)], true);
    }

    [Fact]
    public void CBH016_a_first_schedule_below_the_smallest_step_is_reported_not_met()
    {
        // 0.1 s halves to 0.0125 s (the first power-of-two split at or below 0.02 s), so the returned run steps by 0.00625 s,
        // below the requested smallest step 0.01 s: no power-of-two schedule meets both limits for this segment.
        var res = RmsErrorControl.Run(s => ZeroTrace(s, .1), r => r, .1, Array.Empty<double>(),
            new RmsErrorControlOptions(MaxStepSeconds: .02, MinStepSeconds: .01));
        Assert.True(res.Schedule.SmallestStepSeconds < .01);
        Assert.False(res.ToleranceMet);
        Assert.NotNull(res.Note);
        Assert.Contains("smallest step", res.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void CBH016_a_valid_first_schedule_is_unchanged()
    {
        var res = RmsErrorControl.Run(s => ZeroTrace(s, .1), r => r, .1, Array.Empty<double>(), new RmsErrorControlOptions());
        Assert.True(res.ToleranceMet);
        Assert.Null(res.Note);
        Assert.True(res.Schedule.SmallestStepSeconds >= 1e-4);
    }

    [Fact]
    public void CBH017_two_close_events_each_start_their_own_segment_and_land_on_time()
    {
        var res = RmsErrorControl.Run(s => ZeroTrace(s, .1), r => r, .1, [.05, .05000005], new RmsErrorControlOptions());
        double[] from = res.Schedule.Windows.Select(w => w.FromSeconds).ToArray();
        Assert.Contains(.05, from);
        Assert.Contains(.05000005, from);
        var ex = res.Schedule.Expand(.1);
        Assert.Equal(.05, RmsStepSchedule.AppliedAt(ex.Times, ex.Steps, .05).TimeSeconds);
        Assert.Equal(.05000005, RmsStepSchedule.AppliedAt(ex.Times, ex.Steps, .05000005).TimeSeconds);
        // The 50 ns segment between them is stepped below the smallest step, which is reported (CBH-016).
        Assert.False(res.ToleranceMet);
    }

    [Fact]
    public void CBH017_an_event_near_a_segment_grid_point_still_replaces_the_grid_point()
    {
        Assert.Equal(new[] { 0.0, .1 + 1e-9, .2, .3 }, RmsErrorControl.Boundaries(.3, [.1 + 1e-9], .1));
    }
}
