using System.Numerics;
using GridSim.Core.Dynamics.Emt;
using GridSim.Core.Dynamics.Emt.FrequencyDependent;
using GridSim.Core.Dynamics.Emt.Hvdc;
using GridSim.Core.Dynamics.Emt.Machines;
using GridSim.Core.Dynamics.Emt.Nodal;
using GridSim.Core.Dynamics.Emt.Nonlinear;
using GridSim.Core.Dynamics.Emt.Partition;
using GridSim.Core.Dynamics.Emt.PowerElectronics;
using GridSim.Core.IO;
using GridSim.Core.Lines;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, EMT batch 7b (2026-12-05): the guards of GridSim.Core.Dynamics.Emt (nodal and partitioned solvers, lines,
/// converters, MMC, LCC and VSC stations, nonlinear elements, machines, the emt3 study). Each test names its tracker id.
/// Every valid input runs exactly as before; these are malformed inputs that used to be accepted, crash with a raw runtime
/// exception, or leave a half-built network behind, and views a caller could cast back to their backing collections.
/// </summary>
public sealed class EmtBatch7bGuardTests
{
    private static NodalNetwork Rc(out int a)
    {
        var net = new NodalNetwork();
        a = net.Node("a");
        net.Add(new NodalVoltageSource("E", a, 1.0, t => 1.0));
        net.Add(NodalBranch.Resistor("R", a, NodalNetwork.Ground, 2.0));
        return net;
    }

    private static NodalProbe[] Va => [new NodalProbe("v", NodalProbeKind.NodeVoltage, "a")];

    // ------------------------------------------------------------------------------------------------ nodal solver

    [Fact]
    public void Bug618_an_element_node_beyond_the_network_is_refused_not_an_index_crash()
    {
        NodalNetwork net = Rc(out int a);
        net.Add(NodalBranch.Resistor("Rbad", a, 5, 1.0));
        Assert.Contains("out of range", Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, Va)).Message);

        var ideal = new NodalNetwork();
        ideal.Node("a");
        ideal.Add(new NodalVoltageSource("E", 3, 0.0, t => 1.0));
        Assert.Contains("out of range", Assert.Throws<ArgumentException>(() => NodalSolver.Run(ideal, 1e-4, 1e-3, Va)).Message);

        PartitionedModel m = PartitionedModel.Create(["P"], false);
        int pa = m.Node("P", "a");
        m.Add("P", new NodalVoltageSource("E", pa, 1.0, t => 1.0));
        m.Add("P", NodalBranch.Resistor("R", pa, 7, 1.0));
        Assert.Throws<ArgumentException>(() => PartitionedEngine.Run(m, 1e-4, 1e-3, [new NodalProbe("v", NodalProbeKind.NodeVoltage, "P/a")]));
    }

    [Fact]
    public void Bug629_infinite_newton_tolerances_are_refused()
    {
        NodalNetwork net = Rc(out _);
        foreach (NewtonPolicy np in new[]
        {
            new NewtonPolicy { VoltageAbsTol = double.PositiveInfinity }, new NewtonPolicy { ResidualAbsTol = double.PositiveInfinity },
            new NewtonPolicy { VoltageRelTol = double.PositiveInfinity }, new NewtonPolicy { ResidualRelTol = double.PositiveInfinity },
        })
            Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, Va, null, new NodalOptions { Newton = np }));
        Assert.Equal(NodalStatus.Completed, NodalSolver.Run(net, 1e-4, 1e-3, Va).Status);
    }

    [Fact]
    public void Bug684_a_run_that_would_retain_too_many_samples_is_refused_before_it_allocates()
    {
        NodalNetwork net = Rc(out _);
        NodalProbe[] probes = [new("v1", NodalProbeKind.NodeVoltage, "a"), new("v2", NodalProbeKind.NodeVoltage, "a"), new("v3", NodalProbeKind.NodeVoltage, "a")];
        // 1e8 steps (under the 2e8 step cap), every step recorded for three probes: 4e8 values.
        Assert.Contains("SampleEvery", Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-6, 100.0, probes)).Message);
        PartitionedModel m = PartitionedModel.Create(["P"], false);
        int pa = m.Node("P", "a");
        m.Add("P", new NodalVoltageSource("E", pa, 1.0, t => 1.0));
        m.Add("P", NodalBranch.Resistor("R", pa, NodalNetwork.Ground, 1.0));
        NodalProbe[] pp = [new("v1", NodalProbeKind.NodeVoltage, "P/a"), new("v2", NodalProbeKind.NodeVoltage, "P/a"), new("v3", NodalProbeKind.NodeVoltage, "P/a")];
        Assert.Throws<ArgumentException>(() => PartitionedEngine.Run(m, 1e-6, 100.0, pp));
    }

    [Fact]
    public void Bug835_undefined_integration_and_event_rules_are_refused()
    {
        NodalNetwork net = Rc(out _);
        Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, Va, null, new NodalOptions { Rule = (IntegrationRule)7 }));
        Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, Va, null, new NodalOptions { EventRule = (NodalEventRule)9 }));

        PartitionedModel m = PartitionedModel.Create(["P"], false);
        int pa = m.Node("P", "a");
        m.Add("P", new NodalVoltageSource("E", pa, 1.0, t => 1.0));
        m.Add("P", NodalBranch.Resistor("R", pa, NodalNetwork.Ground, 1.0));
        Assert.Throws<ArgumentException>(() => PartitionedEngine.Run(m, 1e-4, 1e-3, [new NodalProbe("v", NodalProbeKind.NodeVoltage, "P/a")], null,
            new PartitionedOptions { Nodal = new NodalOptions { Rule = (IntegrationRule)7 } }));

        var emt = new EmtNetwork(1, [new ShuntElement(0, 0, G: 1.0)]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmtEngine(emt, 1e-4, new EmtOptions { Rule = (IntegrationRule)5 }));
    }

    [Fact]
    public void Bug836_a_run_length_that_rounds_to_zero_steps_is_refused()
    {
        NodalNetwork net = Rc(out _);
        Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-3, 1e-13, Va));
        PartitionedModel m = PartitionedModel.Create(["P"], false);
        int pa = m.Node("P", "a");
        m.Add("P", new NodalVoltageSource("E", pa, 1.0, t => 1.0));
        m.Add("P", NodalBranch.Resistor("R", pa, NodalNetwork.Ground, 1.0));
        Assert.Throws<ArgumentException>(() => PartitionedEngine.Run(m, 1e-3, 1e-13, [new NodalProbe("v", NodalProbeKind.NodeVoltage, "P/a")]));
    }

    [Fact]
    public void Bug842_probes_of_a_quantity_an_element_does_not_have_are_refused()
    {
        NodalNetwork net = Rc(out _);
        Assert.Contains("no state", Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, [new NodalProbe("s", NodalProbeKind.ElementState, "R")])).Message);
        Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-4, 1e-3, [new NodalProbe("x", (NodalProbeKind)9, "R")]));
        Assert.Equal(NodalStatus.Completed, NodalSolver.Run(net, 1e-4, 1e-3, [new NodalProbe("i", NodalProbeKind.ElementCurrent, "R")]).Status);

        var ideal = new NodalNetwork();
        int a = ideal.Node("a");
        ideal.Add(new NodalVoltageSource("E", a, 0.0, t => 1.0));
        ideal.Add(NodalBranch.Resistor("R", a, NodalNetwork.Ground, 2.0));
        // an ideal source's current is not measured (it read NaN for the whole run)
        Assert.Throws<ArgumentException>(() => NodalSolver.Run(ideal, 1e-4, 1e-3, [new NodalProbe("ie", NodalProbeKind.ElementCurrent, "E")]));
    }

    [Fact]
    public void Bug860_a_coupled_branch_needs_one_finite_initial_current_per_phase()
    {
        var r = new double[2, 2] { { 1.0, 0.0 }, { 0.0, 1.0 } };
        var l = new double[2, 2] { { 1e-3, 0.0 }, { 0.0, 1e-3 } };
        Assert.Throws<ArgumentException>(() => new NodalCoupledRl("C", [0, 1], [2, 3], r, l, [double.NaN, 0.0]));
        Assert.Throws<ArgumentException>(() => new NodalCoupledRl("C", [0, 1], [2, 3], r, l, [1.0, 2.0, 3.0]));
        _ = new NodalCoupledRl("C", [0, 1], [2, 3], r, l, [1.0, -1.0]);
    }

    [Fact]
    public void Bug857_network_views_cannot_be_cast_back_and_an_emt_network_keeps_its_own_copies()
    {
        NodalNetwork net = Rc(out _);
        Assert.IsNotType<List<NodalElement>>(net.Elements);
        Assert.IsNotType<List<string>>(net.NodeNames);
        Assert.Throws<NotSupportedException>(() => ((IList<NodalElement>)net.Elements).Clear());

        var list = new List<EmtElement> { new ShuntElement(0, 0, G: 1.0) };
        var map = new Dictionary<int, int> { [1] = 0 };
        var emt = new EmtNetwork(1, list, map);
        list.Add(new ShuntElement(1, 0, G: 2.0));
        map[2] = 0;
        Assert.Single(emt.Elements);
        Assert.Single(emt.BusToNode);
    }

    // ------------------------------------------------------------------------------------------------ lines

    [Fact]
    public void Bug621_a_travel_time_beyond_the_history_cap_is_refused_not_an_overflow()
    {
        var net = new NodalNetwork();
        int a = net.Node("a"), b = net.Node("b");
        NodalBergeronLine.Add(net, a, NodalNetwork.Ground, net, b, NodalNetwork.Ground, "L", 300.0, 1.0);
        // 1 s at 1 ns is 1e9 steps: 2 q + 4 wrapped the int ring length
        Assert.Contains("more than", Assert.Throws<ArgumentException>(() => NodalSolver.Run(net, 1e-9, 1e-9, Va)).Message);
    }

    [Fact]
    public void Bug863_a_bergeron_line_with_both_ends_on_one_node_is_refused()
    {
        var net = new NodalNetwork();
        int a = net.Node("a");
        Assert.Throws<ArgumentException>(() => NodalBergeronLine.Add(net, a, NodalNetwork.Ground, net, a, NodalNetwork.Ground, "L", 300.0, 1e-3));
        Assert.Empty(net.Elements);
    }

    [Fact]
    public void Bug862_partitioned_model_lists_are_read_only()
    {
        PartitionedModel m = PartitionedModel.Create(["P", "Q"], false);
        m.AddLine("L", "P", "a", "Q", "b", 300.0, 1e-3);
        Assert.IsNotType<List<NodalBergeronLine>>(m.Lines);
        Assert.Throws<NotSupportedException>(() => ((IList<NodalBergeronLine>)m.Lines).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)m.PartitionNames).Add("X"));
    }

    [Fact]
    public void Bug624_a_modal_transformation_with_a_nan_entry_is_refused()
    {
        FdMode m0 = FdMode.Bergeron("m0", 300.0, 1e-3), m1 = FdMode.Bergeron("m1", 300.0, 1e-3);
        Assert.Throws<ArgumentException>(() => new FdLine("L", [0, 1], [2, 3], [m0, m1], new double[,] { { double.NaN, 0.0 }, { 0.0, 1.0 } }));
        _ = new FdLine("L", [0, 1], [2, 3], [m0, m1], new double[,] { { 1.0, 0.0 }, { 0.0, 1.0 } });
    }

    [Fact]
    public void Bug843_a_line_copies_its_modes_and_refuses_non_finite_residues()
    {
        double[] poles = [-10.0], residues = [1.0];
        var mode = new FdMode("m", new RationalFunction(0.01, poles, residues), new RationalFunction(1.0, [], []), 1e-3);
        var line = new FdLine("L", [0], [1], [mode]);
        poles[0] = 5.0;                                   // an unstable pole after construction
        Assert.Equal(-10.0, line.Modes[0].Yc.Poles[0]);
        line.Modes[0].Yc.Poles[0] = 7.0;                  // the public view is a copy too
        Assert.Equal(-10.0, line.Modes[0].Yc.Poles[0]);

        var bad = new FdMode("m", new RationalFunction(0.01, [-10.0], [double.NaN]), new RationalFunction(1.0, [], []), 1e-3);
        Assert.Throws<ArgumentException>(() => new FdLine("L", [0], [1], [bad]));
        var badD = new FdMode("m", new RationalFunction(double.PositiveInfinity, [], []), new RationalFunction(1.0, [], []), 1e-3);
        Assert.Throws<ArgumentException>(() => new FdLine("L", [0], [1], [badD]));
    }

    [Fact]
    public void Bug844_the_rational_fit_iteration_count_is_bounded()
    {
        double[] w = [1, 2, 3, 4, 5, 6, 7, 8];
        Complex[] data = w.Select(x => new Complex(1.0, 0.1 * x)).ToArray();
        Assert.Throws<ArgumentException>(() => RationalFit.Fit(w, data, 1, int.MaxValue));
        Assert.Throws<ArgumentException>(() => RationalFit.Fit(w, data, 1, RationalFit.MaxIterations + 1));
    }

    [Fact]
    public void Bug864_a_lossy_line_whose_travel_time_overflows_is_refused()
    {
        var p = new LossyLineParameters(1e200, 0.0, 1e200, 1e200);
        Assert.Contains(p.Problems(), x => x.Contains("travel time", StringComparison.Ordinal));
        Assert.Empty(new LossyLineParameters(1000.0, 1e-5, 1e-6, 1e-11).Problems());
    }

    // ------------------------------------------------------------------------------------------------ emt3 study

    private static LineGeometry Overhead() => new(
        [new ConductorData("A", ConductorRole.Phase, -4, 15, 0.07, 0.0116, 0.0149),
         new ConductorData("B", ConductorRole.Phase, 0, 15, 0.07, 0.0116, 0.0149),
         new ConductorData("C", ConductorRole.Phase, 4, 15, 0.07, 0.0116, 0.0149)],
        50.0, 100.0, EarthReturnMethod.EarthIntegral, true);

    [Fact]
    public void Bug845_an_unknown_line_output_end_is_refused()
    {
        Emt3Study Study(string end) => new(1e-5, 1e-3, 1, 50.0, IntegrationRule.Trapezoidal, NodalEventRule.Trapezoidal, new NewtonPolicy(),
            ["S", "R"],
            [new Emt3Source("G", "S", 400_000.0, 50.0, 0.0, 300.0, 0.0)], [],
            [new Emt3Shunt("ZL", "R", 300.0, 0.0, 0.0)],
            [new Emt3Line("L1", "S", "R", 100.0, "bergeron", Overhead(), new FdFitOptions())], [], [], [], [], [],
            [new Emt3Output("i", "current", "L1", "a", end)]);
        Assert.Contains("form", Assert.Throws<ArgumentException>(() => Emt3Runner.Run(Study("form"))).Message);
    }

    [Fact]
    public void Bug851_a_dc_line_from_a_station_to_itself_is_refused()
    {
        var station = new Emt3HvdcStation(10_000.0, 50.0, 0.0, 0.05, 1e-3, 0.05, 5e-3, 0.01, 20_000.0, 5e-3, "average", null, "dc-voltage", 20_000.0,
            1000.0, 60.0, 2, 0.0, 1e6, 20_000.0, 0.0, null);
        var study = new Emt3Study(1e-5, 1e-3, 1, 50.0, IntegrationRule.Trapezoidal, NodalEventRule.Trapezoidal, new NewtonPolicy(),
            [], [], [], [], [], [], [], [], [], [], [new Emt3Output("v", "dc-voltage-positive", "S1", "", "")],
            Hvdc: [new Emt3Hvdc("S1", "vsc", station, null, null), new Emt3Hvdc("DC", "dc-line", null, null, new Emt3DcLine("S1", "S1", 1.0, 300.0, 5e-4, 0.0))]);
        Assert.Contains("both ends", Assert.Throws<ArgumentException>(() => Emt3Runner.Run(study)).Message);
    }

    // ------------------------------------------------------------------------------------------------ VSC, MMC, LCC, bridges

    private static VscStationSpec Vsc() => new()
    {
        GridPeakVolts = 325, GridROhm = .1, GridLHenry = .001, FilterROhm = .1, FilterLHenry = .005, DcNominalVolts = 1000, DcCapF = .02,
        Mode = VscStationMode.Power, SetPoint = 1000,
    };

    [Fact]
    public void Bug622_627_630_631_639_848_a_refused_vsc_station_leaves_the_network_untouched()
    {
        VscStationSpec[] bad =
        [
            Vsc() with { InitialDcVolts = -1.0 },                         // #622
            Vsc() with { InitialDcVolts = double.NaN },                   // #622
            Vsc() with { CurrentLimitAmps = -1.0 },                       // #627 #630
            Vsc() with { SetPoint = double.NaN },                         // #631
            Vsc() with { GridPeakVolts = double.PositiveInfinity },       // #639
            Vsc() with { DcCapF = double.PositiveInfinity },              // #639
            Vsc() with { Mode = (VscStationMode)7 },                      // #848
            Vsc() with { Converter = (VscStationConverter)7, Mmc = new MmcParameters(4, 1e-3, 0.1, 6e-3, 1000) },   // #848
        ];
        foreach (VscStationSpec s in bad)
        {
            var net = new NodalNetwork();
            Assert.Throws<ArgumentException>(() => VscHvdcStation.Add(net, "S", "S/", s, 1e-5));
            Assert.Equal(0, net.NodeCount);
            Assert.Empty(net.Elements);
        }
        Assert.Throws<ArgumentException>(() => VscHvdcStation.Add(new NodalNetwork(), "S", "S/", Vsc(), double.PositiveInfinity));
        VscHvdcStation ok = VscHvdcStation.Add(new NodalNetwork(), "S", "S/", Vsc(), 1e-5);
        Assert.NotNull(ok.Measurement);
    }

    private static (NodalNetwork Net, int P, int N, int[] Ac) DcAc()
    {
        var net = new NodalNetwork();
        int p = net.Node("p"), n = net.Node("n");
        int[] ac = [net.Node("a0"), net.Node("a1"), net.Node("a2")];
        return (net, p, n, ac);
    }

    [Fact]
    public void Bug846_847_995_mmc_kind_size_and_arm_capacitance_are_checked_before_any_arm_is_added()
    {
        var (net, p, n, ac) = DcAc();
        var mp = new MmcParameters(4, 1e-3, 0.1, 6e-3, 1000);
        Assert.Throws<ArgumentException>(() => MmcConverter.Add(net, "M", p, n, ac, mp, (MmcStackKind)5, (t, k) => 0.0));
        Assert.Throws<ArgumentException>(() => MmcConverter.Add(net, "M", p, n, ac, mp with { SubmodulesPerArm = 1_000_000 }, MmcStackKind.Detailed, (t, k) => 0.0));
        Assert.Empty(net.Elements);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetailedArmBank(DetailedArmBank.MaxSubmodules + 1, 1e-3, 1.0));
        Assert.Throws<ArgumentException>(() => new MmcParameters(2, double.Epsilon, 0.1, 6e-3, 1000).Validate("M"));   // C_sm / 2 underflows to 0
        // the arm-average model is not capped (it allocates nothing per sub-module)
        _ = MmcConverter.Add(net, "M", p, n, ac, mp with { SubmodulesPerArm = 1_000_000 }, MmcStackKind.ArmAverage, (t, k) => 0.0);
    }

    [Fact]
    public void Bug849_mmc_arm_and_submodule_views_are_read_only()
    {
        var (net, p, n, ac) = DcAc();
        MmcConverter c = MmcConverter.Add(net, "M", p, n, ac, new MmcParameters(4, 1e-3, 0.1, 6e-3, 1000), MmcStackKind.Detailed, (t, k) => 0.0);
        Assert.IsNotType<List<MmcArm>>(c.Arms);
        Assert.Throws<NotSupportedException>(() => ((IList<MmcArm>)c.Arms).Clear());
        var bank = new DetailedArmBank(8, 1e-3, 1000.0);
        Assert.IsNotType<double[]>(bank.SubmoduleVoltages);
        Assert.Throws<NotSupportedException>(() => ((IList<double>)bank.SubmoduleVoltages)[0] = 5.0);
    }

    [Fact]
    public void Bug625_859_a_refused_lcc_bridge_adds_no_node_or_element()
    {
        LccBridgeSpec ok = new() { LineToLineRmsVolts = 10_000.0, CommutationLHenry = 1e-3 };
        foreach (LccBridgeSpec s in new[]
        {
            ok with { PulseWidthRad = -1.0 }, ok with { PulseWidthRad = double.NaN },                         // #625
            ok with { NeutralReferenceOhm = 0.0 }, ok with { NeutralReferenceOhm = double.PositiveInfinity },  // #859
            ok with { Valve = new ValveParameters(RoffOhm: double.PositiveInfinity) },
        })
        {
            var net = new NodalNetwork();
            int p = net.Node("p"), n = net.Node("n");
            Assert.Throws<ArgumentException>(() => LccBridgeEmt.Add(net, "L", "", p, n, s, t => 0.3));
            Assert.Equal(2, net.NodeCount);
            Assert.Empty(net.Elements);
        }
        var good = new NodalNetwork();
        _ = LccBridgeEmt.Add(good, "L", "", good.Node("p"), good.Node("n"), ok, t => 0.3);
    }

    [Fact]
    public void Bug853_855_bridges_refuse_undefined_valve_kinds_and_non_finite_snubbers_before_adding_valves()
    {
        var (net, p, n, ac) = DcAc();
        Assert.Throws<ArgumentException>(() => TwoLevelBridge.Add(net, "B", p, n, ac, (ValveKind)9, new ValveParameters(), (t, l, u) => true, ""));
        Assert.Throws<ArgumentException>(() => TwoLevelBridge.Add(net, "B", p, n, ac, ValveKind.Diode, new ValveParameters(SnubberOhm: 10.0, SnubberF: double.NaN), null, ""));
        Assert.Throws<ArgumentException>(() => TwoLevelBridge.Add(net, "B", p, n, ac, ValveKind.Diode, new ValveParameters(SnubberOhm: double.PositiveInfinity, SnubberF: 1e-6), null, ""));
        Assert.Empty(net.Elements);
        Assert.Throws<ArgumentException>(() => new NodalValve("V", 0, 1, (ValveKind)9, 1e-3, 1e6, t => true));
        _ = TwoLevelBridge.Add(net, "B", p, n, ac, ValveKind.Diode, new ValveParameters(SnubberOhm: 10.0, SnubberF: 1e-6), null, "");
    }

    // ------------------------------------------------------------------------------------------------ nonlinear, machines, build

    [Fact]
    public void Bug1360_a_characteristic_whose_slope_overflows_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new PiecewiseCurve([(1e-308, 1e308)]));
        Assert.Throws<ArgumentException>(() => new PiecewiseCurve([(1.0, 1.0), (1.0 + 1e-15, 1e308)]));
        Assert.Equal(0.5, new PiecewiseCurve([(1.0, 1.0)]).Value(0.5));
    }

    [Fact]
    public void Bug1402_a_refused_saturable_transformer_adds_no_node_or_element()
    {
        var net = new NodalNetwork();
        var curve = new PiecewiseCurve([(1.0, 1.0), (2.0, 100.0)]);
        Assert.Throws<ArgumentException>(() => SaturableTransformer.AddTo(net, "T", "p", "s",
            new SaturableTransformerData(0.1, 1e-3, 0.1, 1e-3, double.PositiveInfinity, curve)));
        Assert.Throws<ArgumentException>(() => SaturableTransformer.AddTo(net, "T", "p", "s",
            new SaturableTransformerData(0.1, 1e-3, 0.1, 1e-3, 100.0, curve, double.NaN)));
        Assert.Equal(0, net.NodeCount);
        Assert.Empty(net.Elements);
        _ = SaturableTransformer.AddTo(net, "T", "p", "s", new SaturableTransformerData(0.1, 1e-3, 0.1, 1e-3, 100.0, curve));
    }

    [Fact]
    public void Bug865_an_induction_machine_with_an_infinite_circuit_value_is_refused()
    {
        var inf = new InductionMachine(1, "M", InductionPowerCode.Mechanical, 1, 10, 6.6, double.PositiveInfinity, 0.1, 3.5, 0.02, 0.12);
        Assert.Throws<ArgumentException>(() => new InductionMachineEmt("M", 0, 1, 2, new InductionMachineEmtData(inf, 50, 0.4)));
        var xm = new InductionMachine(1, "M", InductionPowerCode.Mechanical, 1, 10, 6.6, 0.02, 0.1, double.PositiveInfinity, 0.02, 0.12);
        Assert.Throws<ArgumentException>(() => new InductionMachineEmt("M", 0, 1, 2, new InductionMachineEmtData(xm, 50, 0.4)));
    }

    [Fact]
    public void Bug861_1403_an_undefined_negative_demand_policy_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        var opts = new EmtBuildOptions([new EmtSourceSpec(m.Generators[0].Bus)], NegativeDemand: (EmtNegativeDemand)7);
        Assert.Throws<ArgumentException>(() => EmtNetwork.FromGridModel(m, opts));
        _ = EmtNetwork.FromGridModel(m, opts with { NegativeDemand = EmtNegativeDemand.Refuse });
    }
}
