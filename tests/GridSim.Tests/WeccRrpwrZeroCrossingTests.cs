using System;
using System.Numerics;
using GridSim.Core.Dynamics.Models.Wecc;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #310: REGC_B's (and DER_A's) recovery ramp rrpwr bounds a RISING magnitude of active current on either sign, but the
/// test read only the start-of-step sign, so a store charging at -0.05 pu stepped to a +0.9 pu command followed the bare
/// Tg lag with no ramp at all. The move to zero is free; the rise beyond zero is now held to rrpwr per second.
/// </summary>
public class WeccRrpwrZeroCrossingTests
{
    private const double Dt = 0.01;
    private static RegcbParameters P() => new() { Tg = 0.02, Rrpwr = 0.5, Imax = 1.2, Tfltr = 0.02, Iqrmax = 999, Iqrmin = -999, Te = 0.02, Re = 0.0025, Xe = 0.2 };

    [Theory]
    [InlineData(-0.05, 0.9)]    // charging -> discharging
    [InlineData(0.05, -0.9)]    // discharging -> charging
    public void A_command_that_crosses_zero_recovers_beyond_zero_at_rrpwr(double i0, double command)
    {
        var rb = new Regcb(P(), Complex.One, i0, 0.0);
        Assert.Equal(i0, rb.Ip, 15);
        for (int k = 1; k <= 20; k++)
        {
            rb.Step(command, 0.0, Complex.One, 0.0, Dt);
            Assert.Equal(Math.Sign(command) * 0.5 * Dt * k, rb.Ip, 12);   // free to 0 in the first step, then the ramp
        }
    }

    // The limiter both REGC_B (s1) and DER_A (s9) step through, driven directly: (start, unlimited next, rr) -> result.
    [Theory]
    [InlineData(-0.05, 0.9, 0.02, 0.02)]     // crossing up: free to 0, then +rr
    [InlineData(0.05, -0.9, 0.02, -0.02)]    // crossing down
    [InlineData(-0.05, 0.01, 0.02, 0.01)]    // crossing up by less than rr beyond zero: unlimited
    [InlineData(0.3, 0.9, 0.02, 0.32)]       // rising, positive: +rr (as before)
    [InlineData(-0.3, -0.9, 0.02, -0.32)]    // rising magnitude, negative: -rr (as before)
    [InlineData(0.9, 0.1, 0.02, 0.1)]        // falling magnitude: free (as before)
    [InlineData(-0.9, -0.1, 0.02, -0.1)]
    [InlineData(0.0, 0.9, 0.02, 0.02)]       // from exactly zero: the positive-side rule (as before)
    public void The_recovery_ramp_limits_a_rising_magnitude_on_either_sign_and_across_zero(double prev, double next, double rr, double expected)
    {
        Assert.Equal(expected, WeccBlocks.RecoveryRamp(prev, next, rr), 15);
    }

    [Fact]
    public void A_move_to_zero_without_crossing_is_not_rate_limited()
    {
        var rb = new Regcb(P(), Complex.One, -0.05, 0.0);
        rb.Step(0.0, 0.0, Complex.One, 0.0, Dt);
        Assert.Equal(-0.05 * Math.Exp(-Dt / 0.02), rb.Ip, 12);   // the bare Tg lag toward 0
    }
}
