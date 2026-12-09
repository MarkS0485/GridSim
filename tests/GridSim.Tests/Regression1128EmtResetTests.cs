using GridSim.Core.Dynamics.Emt.Hvdc;
using GridSim.Core.Dynamics.Emt.Machines;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Dynamics.Models;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28 (CBH-018, CBH-019): <c>NodalSolver.Run</c> resets every element to its initial state, so a second run on the
/// same network must give the bits of the first run and of a freshly built network, sample for sample, t = 0 included.
/// </summary>
public sealed class Regression1128EmtResetTests
{
    private static void AssertBitEqual(double[] expected, double[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(BitConverter.DoubleToInt64Bits(expected[i]) == BitConverter.DoubleToInt64Bits(actual[i]),
                FormattableString.Invariant($"{what}[{i}]: expected {expected[i]:R}, got {actual[i]:R}"));
    }

    private static NodalNetwork BuildMachine()
    {
        var p = new SubtransientMachine.Parameters(InertiaSeconds: 3.5, DampingPu: 0, Xd: 1.8, Xdp: .3, Xdpp: .2, Xq: 1.7, Xqp: .5, Xqpp: .2,
            Tdop: 6, Tdopp: .04, Tqop: .5, Tqopp: .05, ExternalReactance: .1, InfiniteBusVoltagePu: 1, Saturation: null, LeakageReactance: .15);
        var net = new NodalNetwork();
        int[] nodes = [net.Node("a"), net.Node("b"), net.Node("c")];
        var m = net.Add(new SynchronousMachineEmt("G", nodes[0], nodes[1], nodes[2], -1, new(p, 100, 13.8, 50, .003)));
        m.InitialiseNoLoad(1);
        for (int k = 0; k < 3; k++)
        {
            int ph = k;
            net.Add(new NodalVoltageSource("V" + k, nodes[k], 0, t => 13800 * Math.Sqrt(2.0 / 3) * Math.Cos(2 * Math.PI * 50 * t - ph * 2 * Math.PI / 3)));
        }
        return net;
    }

    [Fact]
    public void CBH018_a_second_run_of_a_machine_network_repeats_the_first_run_bit_for_bit_including_t0()
    {
        NodalProbe[] probes =
        [
            new("field", NodalProbeKind.ElementState, "G", 3), new("power", NodalProbeKind.ElementState, "G", 6),
            new("voltage", NodalProbeKind.ElementState, "G", 7), new("ia", NodalProbeKind.ElementCurrent, "G"),
        ];
        NodalNetwork net = BuildMachine();
        var first = NodalSolver.Run(net, 1e-5, .001, probes);
        var second = NodalSolver.Run(net, 1e-5, .001, probes);
        var fresh = NodalSolver.Run(BuildMachine(), 1e-5, .001, probes);
        Assert.Equal(NodalStatus.Completed, first.Status);
        Assert.Equal(NodalStatus.Completed, second.Status);
        for (int k = 0; k < probes.Length; k++)
        {
            AssertBitEqual(fresh.Series[k], first.Series[k], probes[k].Name + " first run vs fresh network");
            AssertBitEqual(first.Series[k], second.Series[k], probes[k].Name + " second run vs first run");
        }
    }

    [Fact]
    public void CBH019_a_second_and_third_run_of_a_vsc_station_repeat_the_first_run_bit_for_bit()
    {
        var spec = new VscStationSpec
        {
            GridPeakVolts = 325, GridROhm = .1, GridLHenry = .001, FilterROhm = .1, FilterLHenry = .005, DcNominalVolts = 1000, DcCapF = .02,
            Mode = VscStationMode.Power, SetPoint = 1000,
        };
        NodalProbe[] probes = [new("filterCurrent", NodalProbeKind.ElementCurrent, "S.f0"), new("dcVoltage", NodalProbeKind.NodeVoltage, "S/dc.p")];
        var net = new NodalNetwork();
        VscHvdcStation.Add(net, "S", "S/", spec, 1e-5);
        var r1 = NodalSolver.Run(net, 1e-5, .002, probes);
        var r2 = NodalSolver.Run(net, 1e-5, .002, probes);
        var r3 = NodalSolver.Run(net, 1e-5, .002, probes);
        var freshNet = new NodalNetwork();
        VscHvdcStation.Add(freshNet, "S", "S/", spec, 1e-5);
        var fresh = NodalSolver.Run(freshNet, 1e-5, .002, probes);
        Assert.Equal(NodalStatus.Completed, r1.Status);
        for (int k = 0; k < probes.Length; k++)
        {
            AssertBitEqual(fresh.Series[k], r1.Series[k], probes[k].Name + " first run vs fresh network");
            AssertBitEqual(r1.Series[k], r2.Series[k], probes[k].Name + " second run vs first run");
            AssertBitEqual(r1.Series[k], r3.Series[k], probes[k].Name + " third run vs first run");
        }
    }

    [Fact]
    public void CBH019_the_dc_voltage_mode_outer_loop_also_restarts_from_its_initial_state()
    {
        var spec = new VscStationSpec
        {
            GridPeakVolts = 325, GridROhm = .1, GridLHenry = .001, FilterROhm = .1, FilterLHenry = .005, DcNominalVolts = 1000, DcCapF = .02,
            Mode = VscStationMode.DcVoltage, SetPoint = 990, InitialDcVolts = 1000,
        };
        NodalProbe[] probes = [new("filterCurrent", NodalProbeKind.ElementCurrent, "S.f0"), new("dcVoltage", NodalProbeKind.NodeVoltage, "S/dc.p")];
        var net = new NodalNetwork();
        VscHvdcStation.Add(net, "S", "S/", spec, 1e-5);
        var r1 = NodalSolver.Run(net, 1e-5, .002, probes);
        var r2 = NodalSolver.Run(net, 1e-5, .002, probes);
        for (int k = 0; k < probes.Length; k++) AssertBitEqual(r1.Series[k], r2.Series[k], probes[k].Name + " second run vs first run");
    }
}
