using GridSim.Core.Dynamics.Models;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #248 (B213): GGOV1's turbine damping follows the PSS/E / PSLF block diagram: Pmech = Kturb (wf - Wfnl) (lead-lag) - Dm dw,
/// with dw the speed DEVIATION (it was Dm (1 + dw), the per-unit speed). At rest dw = 0, so the damping carries no power and
/// the initial fuel stroke is fsr0 = Pm0 / Kturb + Wfnl whatever Dm (it was (Pm0 + Dm) / Kturb + Wfnl).
/// <para>The governors here have every lag, lead-lag and limiter that could round at rest switched off (Tpelec, Tact, Tb/Tc,
/// Tsa/Tsb, Tfload 0; no load or acceleration limiter; Kpgov 0) and use values whose sums and quotients are exact in binary
/// (Kturb 1.5, Wfnl 0.25, Pm0 0.75: 0.75 / 1.5 = 0.5, 0.5 + 0.25 = 0.75, 0.75 - 0.25 = 0.5, 1.5 * 0.5 = 0.75), so the
/// undisturbed run is checked bit for bit.</para>
/// </summary>
public sealed class Bug248Ggov1SpeedDampingTests
{
    private const double Eps = 2.220446049250313e-16;
    private const double Kturb = 1.5, Wfnl = 0.25, Pm0 = 0.75, Dm = 0.5, R = 0.05, Ki = 1000.0, Dt = 0.01;

    /// <summary>GGOV1 with only the PI integral (Kigov 1000, Kpgov 0), Vmin 0, Vmax 1, rates +-1000 pu/s (never binding
    /// here), and Dm 0.5. Under the old reading fsr0 = (0.75 + 0.5) / 1.5 + 0.25 = 1.083 is above Vmax and the start was
    /// refused; under the diagram fsr0 = 0.75.</summary>
    private static Ggov1 Gov(int rselect, int flag) => new(rselect, flag, R, 0.0, 1.0, -1.0, 0.0, Ki, 0.0, 0.0,
        1.0, 0.0, 0.0, Kturb, Wfnl, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0, Dm, 1000.0, -1000.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
        0.0, 0.0, 1.0, -1.0);

    private static double HalfUlp(double x) => 0.5 * (Math.BitIncrement(Math.Abs(x)) - Math.Abs(x));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    public void An_undisturbed_ggov1_with_damping_stays_at_its_initial_values(int rselect, int flag)
    {
        Ggov1 g = Gov(rselect, flag);
        // fsr0 from the diagram at dw = 0: Pm0 = Kturb (fsr0 - Wfnl) - Dm * 0, so fsr0 = Pm0 / Kturb + Wfnl = 0.75 exactly.
        Assert.Equal(0.75, g.EquilibriumStroke(Pm0));
        g.Initialize(Pm0);
        Assert.Equal(0.75, g.ValveStroke);
        Assert.Equal(0.75, g.GovernorOutput);
        for (int n = 0; n < 2000; n++)
        {
            // err = Pref - R fb - 0 = R 0.75 - R 0.75 = 0 exactly (Rselect -1: fb = valve = fsr0; Rselect 1: fb = Pelec = Pm0),
            // so xI, fsr and the valve stay at 0.75 and Pmech = 1.5 (0.75 - 0.25) - 0.5 * 0 = 0.75, bit for bit.
            double pm = g.Step(0.0, Pm0, Dt);
            Assert.Equal(Pm0, pm);
            Assert.Equal(0.75, g.ValveStroke);
            Assert.Equal(0.75, g.GovernorOutput);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Valve_feedback_with_damping_settles_at_the_diagram_steady_state(int flag)
    {
        // Rselect -1 at a held speed deviation dw = 0.01. The integral stops when err = R fsr0 - R valve - dw = 0, so the stroke
        // settles at valve = fsr0 - dw / R = 0.75 - 0.2 = 0.55, and the power at
        //   Pmech = Kturb (wf - Wfnl) - Dm dw,  wf = valve (Flag 0) or valve (1 + dw) (Flag 1):
        //   Flag 0: 1.5 (0.55 - 0.25) - 0.5 * 0.01 = 0.445;  Flag 1: 1.5 (0.55 * 1.01 - 0.25) - 0.005 = 0.45325.
        // (The old reading started at fsr0 = (Pm0 + Dm) / Kturb + Wfnl, above Vmax here, and subtracted Dm (1 + dw).)
        // The loop is valve_{n+1} = valve_n + Ki dt (R fsr0 - R valve_n - dw): its error halves each step (Ki dt R = 0.5), so
        // after 400 steps only rounding is left. At a floating-point rest (or a cycle of an ulp or so) the integral update
        // Ki dt err is at most a couple of ulps of xI, so |err| is at most 4 HalfUlp(xI) / (Ki dt) plus a few roundings of its
        // terms (each below 0.04, so 8 eps), and the stroke is within that divided by R.
        const double dw = 0.01;
        Ggov1 g = Gov(-1, flag);
        g.Initialize(Pm0);
        double pm = Pm0;
        for (int n = 0; n < 400; n++) pm = g.Step(dw, Pm0, Dt);
        double stroke = 0.75 - dw / R;
        double strokeBound = (4 * HalfUlp(g.GovernorOutput) / (Ki * Dt) + 8 * Eps) / R;
        Assert.True(Math.Abs(g.ValveStroke - stroke) <= strokeBound, $"stroke {g.ValveStroke:R} against {stroke:R} (bound {strokeBound:R})");
        double wf = flag == 1 ? stroke * (1.0 + dw) : stroke;
        double want = Kturb * (wf - Wfnl) - Dm * dw;
        double powerBound = Kturb * (1.0 + dw) * strokeBound + 8 * Eps;
        Assert.True(Math.Abs(pm - want) <= powerBound, $"power {pm:R} against {want:R} (bound {powerBound:R})");
        Assert.Equal(flag == 1 ? 0.45325 : 0.445, want, 15);
    }

    [Fact]
    public void Power_feedback_with_damping_moves_the_valve_by_dm_dw_over_kturb()
    {
        // Rselect 1, Flag 0, closed on its own power (Pelec = Pmech) at a held dw = 0.01. The integral stops when
        // err = R Pm0 - R Pmech - dw = 0, so Pmech = Pm0 - dw / R = 0.55 whatever Dm; the valve then carries the damping:
        //   Kturb (valve - Wfnl) - Dm dw = 0.55  =>  valve = (0.55 + 0.5 * 0.01) / 1.5 + 0.25 = 0.62.
        // The loop is p_{n+1} = p_n + Kturb Ki dt (R Pm0 - R p_n - dw): the error falls by 1 - 1.5 * 1000 * 0.01 * 0.05 = 0.25
        // each step. At rest (or in a cycle of an ulp or so) |err| is at most 4 HalfUlp(xI) / (Ki dt) + 8 eps, so the power is
        // within that over R (plus 8 eps of its own roundings) and the valve within the power's bound over Kturb (plus 8 eps).
        const double dw = 0.01;
        Ggov1 g = Gov(1, 0);
        g.Initialize(Pm0);
        double pm = Pm0;
        for (int n = 0; n < 400; n++) pm = g.Step(dw, pm, Dt);
        double powerBound = (4 * HalfUlp(g.GovernorOutput) / (Ki * Dt) + 8 * Eps) / R + 8 * Eps;
        Assert.True(Math.Abs(pm - 0.55) <= powerBound, $"power {pm:R} against Pm0 - dw / R = 0.55 (bound {powerBound:R})");
        double valveBound = powerBound / Kturb + 8 * Eps;
        Assert.True(Math.Abs(g.ValveStroke - 0.62) <= valveBound, $"valve {g.ValveStroke:R} against 0.62 (bound {valveBound:R})");
    }
}
