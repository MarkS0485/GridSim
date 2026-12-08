using System;
using System.Collections.Generic;
using GridSim.Core.Dynamics.Emt;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #82: the EMT rest initial-condition solve (InitializeRest, PinFloatingNodes) left travelling-wave (Bergeron) lines out,
/// so a line end was solved as if the line were absent: with a Thevenin source at the sending end that node started at
/// the full EMF instead of EMF x Zc / (Rs + Zc), and an inductor there was seeded from the wrong voltage (a first-step
/// artefact). At t = 0+ a line end is exactly a resistor Zc to ground, so a matched line must behave, at its sending end,
/// exactly like that resistor.
/// </summary>
public class EmtLineRestInitialConditionTests
{
    private const double Zc = 100.0, Tau = 1e-3, Dt = 1e-5;

    private static EmtResult Run(IReadOnlyList<EmtElement> elements, int nodes, double dur)
    {
        var net = new EmtNetwork(nodes, elements);
        var probes = new[] { new EmtProbe("vA", EmtProbeKind.NodeVoltage, 0) };
        return new EmtEngine(net, Dt).Simulate(new EmtCase(net, Dt, dur, probes));
    }

    [Fact]
    public void A_matched_line_end_with_an_inductor_starts_as_its_surge_resistor_would()
    {
        // Source (Rs = Zc, 1 V) -> node A; a 10 mH inductor A-ground; A -> matched Bergeron line -> Zc at the far end.
        var withLine = new List<EmtElement>
        {
            new VoltageSource(1, 0, Rs: Zc, Emf: _ => 1.0),
            new ShuntElement(2, 0, L: 0.01),
            new BergeronLine(3, 0, 1, Zc, Tau),
            new ShuntElement(4, 1, G: 1.0 / Zc),
        };
        // The same sending end with the line replaced by what it is until a wave returns (never, matched): Zc to ground.
        var withResistor = new List<EmtElement>
        {
            new VoltageSource(1, 0, Rs: Zc, Emf: _ => 1.0),
            new ShuntElement(2, 0, L: 0.01),
            new ShuntElement(3, 0, G: 1.0 / Zc),
        };
        EmtResult a = Run(withLine, 2, 0.5e-3);
        EmtResult b = Run(withResistor, 1, 0.5e-3);
        Assert.Equal(b.Points.Count, a.Points.Count);
        for (int k = 0; k < a.Points.Count; k++)
            Assert.True(Math.Abs(a.Points[k].Probe[0] - b.Points[k].Probe[0]) <= 1e-12,
                $"t = {a.Points[k].TSeconds}: line case {a.Points[k].Probe[0]} vs resistor case {b.Points[k].Probe[0]}");
    }

    [Fact]
    public void A_node_reached_only_by_a_line_is_not_pinned_as_floating()
    {
        var elements = new List<EmtElement>
        {
            new VoltageSource(1, 0, Rs: Zc, Emf: _ => 1.0),
            new BergeronLine(2, 0, 1, Zc, Tau),
            new ShuntElement(3, 1, L: 0.01),   // the far end's only other connection is an inductor (open at rest)
        };
        var net = new EmtNetwork(2, elements);
        var engine = new EmtEngine(net, Dt);
        engine.Simulate(new EmtCase(net, Dt, 1e-4, new[] { new EmtProbe("v1", EmtProbeKind.NodeVoltage, 1) }));
        Assert.Equal(0, engine.InitialConditionFloatingNodes);
    }
}
