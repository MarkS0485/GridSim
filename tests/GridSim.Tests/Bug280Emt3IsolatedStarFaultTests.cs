using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.Nodal;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #280: an emt3 fault to an isolated star point (to_ground false) on one phase joins nothing, so it is refused by name;
/// two phases to the star (a line-to-line fault) and a one-phase fault to ground still run.
/// </summary>
public sealed class Bug280Emt3IsolatedStarFaultTests
{
    private static Emt3Study Study(Emt3Fault fault) => new(1e-4, 0.01, 1, 50, IntegrationRule.Trapezoidal,
        NodalEventRule.Trapezoidal, new NewtonPolicy(),
        ["S", "M"], [new Emt3Source("E", "S", 11000, 50, 0, 0.1, 0)], [new Emt3Branch("B", "S", "M", 0.5, 0.01, 1.5, 0.03)],
        [new Emt3Shunt("C", "M", 0, 1e-6, 0)], [], [], [], [], [], [fault],
        [new Emt3Output("vm", "voltage", "M", "a", "from")], []);

    [Fact]
    public void A_one_phase_fault_to_an_isolated_star_point_is_refused_naming_it()
    {
        var ex = Assert.Throws<ArgumentException>(() => Emt3Runner.Run(Study(new Emt3Fault("F1", "M", "a", 5.0, false, 0.002, null))));
        Assert.Contains("F1: a fault to an isolated star point (to_ground false) needs at least two phases", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_phases_to_the_star_and_one_phase_to_ground_still_run()
    {
        Assert.NotNull(Emt3Runner.Run(Study(new Emt3Fault("F2", "M", "ab", 5.0, false, 0.002, null))));
        Assert.NotNull(Emt3Runner.Run(Study(new Emt3Fault("F3", "M", "a", 5.0, true, 0.002, null))));
    }
}
