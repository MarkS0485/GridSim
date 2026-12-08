using System;
using System.Numerics;
using GridSim.Core.Dynamics.Models;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #272: the DYN-04 / R252 start check (a solved operating point the unit's limits would move at t = 0 is refused by name)
/// covered grid-following converters only. A grid-forming unit whose solved current is above Imax x rating, or whose
/// initial EMF behind the virtual reactance is outside [0.5, 1.5] pu, is now refused the same way.
/// </summary>
public class GridFormingStartCheckTests
{
    private static RmsConverterParameters Gfm(double imax = 1.2) => new() { GridForming = true, Imax = imax };

    [Fact]
    public void A_grid_forming_unit_dispatched_above_its_current_limit_is_refused_by_name()
    {
        // 2 pu at 1 pu voltage on a 1 pu rating with Imax 1.2: 2 pu of current against a 1.2 pu limit.
        var unit = new RmsConverterUnit(4, "gfm-a", 1.0, 2.0, 0.0, Complex.One, Gfm());
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => new RmsConverterState(unit));
        Assert.Contains("grid-forming converter gfm-a at bus 4", e.Message, StringComparison.Ordinal);
        Assert.Contains("above its limit", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_grid_forming_unit_whose_initial_emf_is_above_the_clamp_is_refused_by_name()
    {
        // Q export 1.0 pu at 1 pu through Xv = 0.6: I0 = conj(j1 / 1) = -j1, E0 = V + I0 / y = 1 + (-j1)(j0.6) = 1.6 pu, above 1.5; |I0| = 1 pu, inside 1.2.
        var unit = new RmsConverterUnit(5, "gfm-b", 1.0, 0.0, 1.0, Complex.One, Gfm() with { VirtualReactancePu = 0.6 });
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => new RmsConverterState(unit));
        Assert.Contains("internal EMF", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_grid_forming_unit_inside_its_limits_still_starts()
    {
        var unit = new RmsConverterUnit(6, "gfm-c", 1.0, 0.8, 0.2, Complex.One, Gfm());
        var st = new RmsConverterState(unit);
        Assert.True(st.IsGridForming);
    }
}
