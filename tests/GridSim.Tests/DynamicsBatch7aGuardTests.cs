using System.Numerics;
using GridSim.Core.Compliance.GridCode;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.Models.Adaptive;
using GridSim.Core.Dynamics.Models.Iec61400;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, dynamics batch 7a (2026-12-05): the guards of GridSim.Core.Dynamics.Models (machines, exciters, governors,
/// control blocks, the RMS network and studies, IEC 61400 data) and the grid-code converter-trace choice. Each test names its
/// tracker id. Every valid input runs exactly as before; these are malformed inputs that used to be accepted, or results a
/// caller could change by casting them back to their arrays.
/// </summary>
public sealed class DynamicsBatch7aGuardTests
{
    // ------------------------------------------------------------------------------------------------ governors, exciters

    [Fact]
    public void Bug570_tgov1_refuses_a_non_finite_turbine_damping()
    {
        Assert.Equal("turbineDampingPu", Assert.Throws<ArgumentOutOfRangeException>(() => new Tgov1(0.05, 0.5, 1.0, 5.0, turbineDampingPu: double.NaN)).ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tgov1(0.05, 0.5, 1.0, 5.0, turbineDampingPu: double.PositiveInfinity));
        _ = new Tgov1(0.05, 0.5, 1.0, 5.0, turbineDampingPu: -0.5);   // a finite value of either sign is still taken
    }

    [Fact]
    public void Bug600_ieeeg1_refuses_a_negative_governor_lag_instead_of_running_a_pure_gain()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Ieeeg1(0.05, 0.0, -1.0, 0.3, 0.2, 7.0, 0.4, 0.4));
        _ = new Ieeeg1(0.05, 0.0, 0.0, 0.3, 0.2, 7.0, 0.4, 0.4);   // T1 = T2 = 0 is still the pure gain
    }

    [Fact]
    public void Bug608_ieeet1_refuses_an_infinite_te_and_a_nan_kf()
    {
        Assert.Equal("exciterTimeSeconds", Assert.Throws<ArgumentOutOfRangeException>(() => new Ieeet1(50.0, 0.02, 1.0, double.PositiveInfinity, 0.05, 1.0)).ParamName);
        Assert.Equal("feedbackGain", Assert.Throws<ArgumentOutOfRangeException>(() => new Ieeet1(50.0, 0.02, 1.0, 0.2, double.NaN, 1.0)).ParamName);
    }

    [Fact]
    public void Bug803_a_derived_gain_that_overflows_is_refused()
    {
        // GGOV1 Kdgov / Tdgov = 1 / double.Epsilon overflows; IEEEST KS * T5 / T6 = 10 * 1.5 / double.Epsilon likewise.
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => new Ggov1(1, 0, 0.05, 1.0, 0.05, -0.05, 10.0, 2.0, 1.0, double.Epsilon,
            1.0, 0.15, 0.5, 1.5, 0.2, 0.1, 0.0, 0.0, 3.0, 2.0, 0.67, 1.0, 0.0, 0.1, -0.1, 0.0, 0.01, 10.0, 0.1, 0.0, 0.0, 4.0, 5.0, 99.0, -99.0));
        Assert.Equal("tdgov", e.ParamName);
        Assert.Equal("t6", Assert.Throws<ArgumentOutOfRangeException>(
            () => new Ieeest(1, 0.05, 0.0, 0.0, 0.2, 0.05, 0.3, 0.1, 1.5, double.Epsilon, 10.0, 1.0, -1.0, 0.0, 0.0)).ParamName);
        _ = new Ieeest(1, 0.05, 0.0, 0.0, 0.2, 0.05, 0.3, 0.1, 1.5, 2.0, 10.0, 1.0, -1.0, 0.0, 0.0);
    }

    [Fact]
    public void Bug908_a_saturation_fit_that_overflows_is_refused()
    {
        Assert.Throws<ArgumentException>(() => AcExciter.SaturationFit("t", 1.0, 0.0, 2.0, 1e308));
        Assert.Throws<ArgumentException>(() => AcExciter.SaturationFit("t", 2.0, double.PositiveInfinity, 1.0, 0.0));
        (double a, double b) = AcExciter.SaturationFit("t", 4.0, 0.1, 5.3, 0.3);
        Assert.True(double.IsFinite(a) && double.IsFinite(b));
    }

    [Fact]
    public void Bug1036_an_undefined_ac_exciter_variant_is_refused()
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => new AcExciter((AcExciterVariant)7, 0.0, 0.0, 200, 0.02, -10, 10,
            double.NegativeInfinity, double.PositiveInfinity, 0.8, 0.03, 1.0, 0.2, 0.4, 1.0, 4.0, 0.1, 5.3, 0.3));
        Assert.Equal("variant", e.ParamName);
    }

    // ------------------------------------------------------------------------------------------------ control blocks

    [Fact]
    public void Bug610_every_block_refuses_a_negative_or_non_finite_step_and_takes_zero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FirstOrderLag(1.0, 0.5).Step(1.0, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FirstOrderLag(1.0, 0.0).Step(1.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeadLag(0.1, 0.5).Step(1.0, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Washout(1.0).Step(1.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Integrator(1.0).Step(1.0, double.NaN));
        var lag = new FirstOrderLag(1.0, 0.5);
        lag.Initialize(0.25);
        Assert.Equal(0.25, lag.Step(1.0, 0.0), 12);   // a zero step changes nothing
    }

    [Fact]
    public void Bug789_a_nan_lag_limit_is_refused_and_infinities_stay_the_default()
    {
        Assert.Equal("min", Assert.Throws<ArgumentException>(() => new FirstOrderLag(1.0, 0.5, double.NaN, 1.0)).ParamName);
        Assert.Equal("max", Assert.Throws<ArgumentException>(() => new FirstOrderLag(1.0, 0.5, 0.0, double.NaN)).ParamName);
        _ = new FirstOrderLag(1.0, 0.5, double.NegativeInfinity, double.PositiveInfinity);
    }

    // ------------------------------------------------------------------------------------------------ SMIB machines

    private static OneAxisMachine.Parameters One(double h = 4.0, double d = 0.0, double vinf = 1.0) => new(
        InertiaSeconds: h, DampingPu: d, Xd: 1.8, Xdp: 0.3, Xq: 1.7, Tdop: 6.0, ExternalReactance: 0.2, InfiniteBusVoltagePu: vinf);

    [Fact]
    public void Bug571_smib_machine_parameters_must_be_finite()
    {
        Assert.Equal("DampingPu", Assert.Throws<ArgumentOutOfRangeException>(() => One(d: double.NaN)).ParamName);
        Assert.Equal("InertiaSeconds", Assert.Throws<ArgumentOutOfRangeException>(() => One(h: double.PositiveInfinity)).ParamName);
        Assert.Equal("InfiniteBusVoltagePu", Assert.Throws<ArgumentOutOfRangeException>(() => One(vinf: double.NaN)).ParamName);
        Assert.Equal("InfiniteBusVoltagePu", Assert.Throws<ArgumentOutOfRangeException>(() => new TwoAxisMachine.Parameters(
            InertiaSeconds: 4.0, DampingPu: 0.0, Xd: 1.8, Xdp: 0.3, Xq: 1.7, Xqp: 0.55, Tdop: 6.0, Tqop: 0.4,
            ExternalReactance: 0.2, InfiniteBusVoltagePu: double.PositiveInfinity)).ParamName);
        Assert.Equal(0.0, One(vinf: 0.0).InfiniteBusVoltagePu);   // the open-circuit test value is still taken
    }

    [Fact]
    public void Bug1404_smib_simulation_refuses_non_finite_states_forcing_and_reference()
    {
        OneAxisMachine.Parameters p = One();
        Assert.Equal("delta0", Assert.Throws<ArgumentOutOfRangeException>(
            () => OneAxisMachine.Simulate(p, double.NaN, 0.0, 1.1, 0.5, 2.0, 50.0, 0.01, 0.1)).ParamName);
        Assert.Equal("mechanicalPowerPu", Assert.Throws<ArgumentOutOfRangeException>(
            () => OneAxisMachine.Simulate(p, 0.3, 0.0, 1.1, double.PositiveInfinity, 2.0, 50.0, 0.01, 0.1)).ParamName);
        Assert.Equal("f0", Assert.Throws<ArgumentOutOfRangeException>(
            () => OneAxisMachine.Simulate(p, 0.3, 0.0, 1.1, 0.5, 2.0, 0.0, 0.01, 0.1)).ParamName);
        Assert.Throws<ArgumentException>(
            () => OneAxisMachine.Simulate(p, 0.3, 0.0, 1.1, 0.5, 2.0, 50.0, 0.01, 0.1, new Sexs(0.1, 1.0, 100.0, 0.02), double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => TwoAxisMachine.Simulate(new TwoAxisMachine.Parameters(
            InertiaSeconds: 4.0, DampingPu: 0.0, Xd: 1.8, Xdp: 0.3, Xq: 1.7, Xqp: 0.55, Tdop: 6.0, Tqop: 0.4,
            ExternalReactance: 0.2, InfiniteBusVoltagePu: 1.0), 0.3, 0.0, 1.1, double.NaN, 0.5, 2.0, 50.0, 0.01, 0.1));
    }

    [Fact]
    public void Bug996_a_subtransient_reactance_above_its_transient_one_is_refused()
    {
        static SubtransientMachine.Parameters Sub(double xdpp, double xqpp) => new(
            InertiaSeconds: 4.0, DampingPu: 0.0, Xd: 1.8, Xdp: 0.3, Xdpp: xdpp, Xq: 1.7, Xqp: 0.55, Xqpp: xqpp,
            Tdop: 6.0, Tdopp: 0.04, Tqop: 0.4, Tqopp: 0.06, ExternalReactance: 0.2, InfiniteBusVoltagePu: 1.0);
        Assert.Equal("Xdpp", Assert.Throws<ArgumentOutOfRangeException>(() => Sub(0.35, 0.25)).ParamName);
        Assert.Equal("Xqpp", Assert.Throws<ArgumentOutOfRangeException>(() => Sub(0.22, 0.6)).ParamName);
        Assert.Equal(0.3, Sub(0.3, 0.55).Xdpp);   // X'' = X' (the reduction identity) is still taken
    }

    [Fact]
    public void Bug707_flux_decay_refuses_non_finite_machine_data()
    {
        var y = new Complex[1, 1] { { new Complex(0.0, -2.0) } };
        Assert.Equal("efd", Assert.Throws<ArgumentOutOfRangeException>(() => MultiMachineFluxDecay.Simulate(
            new[] { 5.0 }, new[] { 0.0 }, new[] { 0.5 }, new[] { 1.1 }, new[] { 0.3 }, new[] { 1.0 }, new[] { 6.0 }, new[] { double.NaN },
            y, 50.0, 0.01, 0.1)).ParamName);
        Assert.Equal("xdMinusXdpSys", Assert.Throws<ArgumentOutOfRangeException>(() => MultiMachineFluxDecay.Simulate(
            new[] { 5.0 }, new[] { 0.0 }, new[] { 0.5 }, new[] { 1.1 }, new[] { 0.3 }, new[] { double.PositiveInfinity }, new[] { 6.0 }, new[] { 2.0 },
            y, 50.0, 0.01, 0.1)).ParamName);
    }

    // ------------------------------------------------------------------------------------------------ converters

    [Fact]
    public void Bug709_converter_limit_helpers_refuse_an_invalid_k_and_keep_zero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RmsConverterParameters.WithLimit(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => RmsConverterParameters.WithLimit(-1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RmsConverterParameters.GridFormingWithLimit(double.PositiveInfinity));
        Assert.True(RmsConverterParameters.WithLimit(0.0).BlockInDip);
        Assert.Equal(1.2, RmsConverterParameters.GridFormingWithLimit(0.0).Imax);
    }

    [Fact]
    public void Bug1039_a_grid_forming_unit_with_no_virtual_inertia_is_refused()
    {
        RmsConverterParameters gfm = new() { GridForming = true, Imax = 1.2 };
        var unit = new RmsConverterUnit(6, "gfm-h0", 1.0, 0.8, 0.2, Complex.One, gfm with { VirtualInertiaH = 0.0 });
        Assert.Contains("virtual inertia", Assert.Throws<ArgumentOutOfRangeException>(() => new RmsConverterState(unit)).Message, StringComparison.Ordinal);
        Assert.True(new RmsConverterState(unit with { Parameters = gfm }).IsGridForming);
    }

    [Fact]
    public void Bug671_an_undefined_vsc_current_priority_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new Vsc1Data(0.02, 0.02, 1.1, 100.0) { Priority = (VscCurrentPriority)5 }.Validate("t"));
        new Vsc1Data(0.02, 0.02, 1.1, 100.0) { Priority = VscCurrentPriority.Active }.Validate("t");
    }

    // ------------------------------------------------------------------------------------------------ RMS network

    private static (SparseRmsNetwork Net, int[] Terminal, Complex[] YGen, int[] Conv) TwoBus()
    {
        Complex yl = Complex.One / new Complex(0.0, 0.1), yg = Complex.One / new Complex(0.0, 0.25);
        var trip = new List<(int Row, int Col, Complex V)>
        {
            (0, 0, yl), (1, 1, yl), (0, 1, -yl), (1, 0, -yl), (0, 0, yg), (1, 1, new Complex(0.5, 0.0)),
        };
        int[] terminal = { 0 };
        Complex[] yGen = { yg };
        int[] conv = { 1 };
        return (new SparseRmsNetwork(2, trip, terminal, yGen, conv), terminal, yGen, conv);
    }

    [Fact]
    public void Bug681_the_sparse_network_keeps_its_own_arrays_and_checks_its_bus_indices()
    {
        (SparseRmsNetwork net, int[] terminal, Complex[] yGen, int[] conv) = TwoBus();
        Complex[] emf = { Complex.FromPolarCoordinates(1.05, 0.1) };
        Complex[] ic = { new Complex(0.2, -0.1) };
        (Complex[] im1, Complex[] vc1) = net.Solve(emf, ic);
        terminal[0] = 1; yGen[0] = Complex.Zero; conv[0] = 0;   // the caller's arrays change after construction
        (Complex[] im2, Complex[] vc2) = net.Solve(emf, ic);
        Assert.Equal(im1, im2);
        Assert.Equal(vc1, vc2);

        Complex yg = Complex.One / new Complex(0.0, 0.25);
        var trip = new List<(int Row, int Col, Complex V)> { (0, 0, yg), (1, 1, yg) };
        Assert.Throws<ArgumentOutOfRangeException>(() => new SparseRmsNetwork(2, trip, new[] { 2 }, new[] { yg }, Array.Empty<int>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SparseRmsNetwork(2, trip, new[] { 0 }, new[] { yg }, new[] { -1 }));
    }

    [Fact]
    public void Bug926_one_array_for_both_outputs_is_refused()
    {
        SparseRmsNetwork net = TwoBus().Net;
        var both = new Complex[1];
        Assert.Throws<ArgumentException>(() => net.SolveInto(new[] { Complex.One }, new[] { Complex.Zero }, both, both));
    }

    [Fact]
    public void Bug929_the_sparse_network_refuses_mis_sized_inputs()
    {
        SparseRmsNetwork net = TwoBus().Net;
        Assert.Throws<ArgumentException>(() => net.Solve(new Complex[2], new Complex[1]));
        Assert.Throws<ArgumentException>(() => net.Solve(new Complex[1], Array.Empty<Complex>()));
        Assert.Throws<ArgumentException>(() => net.SolveInto(new Complex[1], new Complex[2], new Complex[1], new Complex[1]));
    }

    [Fact]
    public void Bug1041_the_extra_current_vector_must_hold_one_entry_per_machine()
    {
        var y = new Complex[1, 1] { { new Complex(0.0, -2.0) } };
        Assert.Throws<ArgumentException>(() => SubtransientNetworkInterface.Inject(new[] { 1.0 }, new[] { 0.0 }, new[] { 0.1 }, y, new Complex[2]));
        _ = SubtransientNetworkInterface.Inject(new[] { 1.0 }, new[] { 0.0 }, new[] { 0.1 }, y, new Complex[1]);
    }

    [Fact]
    public void Bug692_the_step_schedule_publishes_a_read_only_view()
    {
        var windows = new[] { new RmsStepWindow(0.0, 0.001), new RmsStepWindow(0.5, 0.01) };
        var s = new RmsStepSchedule(windows);
        Assert.False(s.Windows is RmsStepWindow[]);
        Assert.Throws<NotSupportedException>(() => ((IList<RmsStepWindow>)s.Windows)[0] = new RmsStepWindow(0.1, 1.0));
        windows[0] = new RmsStepWindow(0.2, 1.0);   // the caller's array is not the schedule's
        Assert.Equal(0.0, s.Windows[0].FromSeconds);
    }

    // ------------------------------------------------------------------------------------------------ studies

    private static (GridModel Model, PowerFlowResult Pf, List<SubtransientInit.MachineData> Data) Case9()
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(model);
        var data = model.Generators.Select(g => new SubtransientInit.MachineData(H: g.H, Damping: 0.0,
            Xd: 1.0, Xdp: 0.30, Xdpp: 0.22, Xq: 0.65, Xqp: 0.40, Xqpp: 0.22, Tdop: 8.0, Tdopp: 0.03, Tqop: 0.40, Tqopp: 0.05)).ToList();
        return (model, pf, data);
    }

    [Fact]
    public void Bug691_the_rms_event_and_observed_studies_refuse_an_infinite_slip_limit()
    {
        (GridModel m, PowerFlowResult pf, List<SubtransientInit.MachineData> data) = Case9();
        RmsEvent[] ev = { new RmsBusFault(0.1, 7), new RmsFaultClear(0.18, 7) };
        Assert.Equal("slipLimitRad", Assert.Throws<ArgumentOutOfRangeException>(() => RmsTransientStability.StudyEvents(m, pf, data, ev,
            stepSeconds: 0.005, durationSeconds: 0.5, slipLimitRad: double.PositiveInfinity)).ParamName);
        Assert.Equal("slipLimitRad", Assert.Throws<ArgumentOutOfRangeException>(() => RmsTransientStability.StudyEventsObserved(m, pf, data, ev,
            new[] { 7 }, stepSeconds: 0.005, durationSeconds: 0.5, slipLimitRad: double.PositiveInfinity)).ParamName);
    }

    private sealed class HoldField : IRmsFieldController
    {
        private double _efd;
        public void Initialize(double fieldVoltagePu) => _efd = fieldVoltagePu;
        public double EquilibriumErrorPu(double fieldVoltagePu) => 0.0;
        public double Step(double voltageErrorPu, double speedDeviationPu, double dtSeconds) => _efd;
    }

    [Fact]
    public void Bug928_two_exciters_wrapping_one_controller_instance_are_refused()
    {
        (GridModel m, PowerFlowResult pf, List<SubtransientInit.MachineData> data) = Case9();
        var shared = new HoldField();
        List<RmsExciter?> exciters = m.Generators.Select(_ => (RmsExciter?)RmsExciter.FromUser(shared, "USER:hold")).ToList();
        var e = Assert.Throws<ArgumentException>(() => RmsTransientStability.Study(m, pf, data, 7, 0.1, 0.08,
            stepSeconds: 0.005, durationSeconds: 0.5, exciters: exciters));
        Assert.Contains("wraps the same", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug640_the_adaptive_kernel_refuses_an_infinite_slip_limit()
    {
        var y = new Complex[1, 1] { { new Complex(0.0, -2.0) } };
        var topology = new StageListTopology(new DenseMachineNetwork(y), Array.Empty<(double, IRmsNetwork, string)>(), 1);
        var p = new AdaptiveSwingProblem
        {
            H = new[] { 5.0 }, D = new[] { 0.0 }, Pm = new[] { 0.5 }, Eqpp = new[] { 1.1 }, Edpp = new[] { 0.0 }, Delta0 = new[] { 0.3 },
            F0 = 50.0, DurationSeconds = 1.0, SlipLimitRad = double.PositiveInfinity, Topology = topology,
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => AdaptiveSwingKernel.Run(p));
    }

    [Fact]
    public void Bug1292_the_stage_topology_publishes_a_read_only_machine_mask()
    {
        var y = new Complex[1, 1] { { new Complex(0.0, -2.0) } };
        var topology = new StageListTopology(new DenseMachineNetwork(y), Array.Empty<(double, IRmsNetwork, string)>(), 1);
        Assert.False(topology.MachineOut is bool[]);
        Assert.Throws<NotSupportedException>(() => ((IList<bool>)topology.MachineOut)[0] = true);
        Assert.False(topology.MachineOut[0]);
    }

    [Fact]
    public void Bug747_an_unbounded_segment_count_is_refused_before_any_run()
    {
        var o = new RmsErrorControlOptions(SegmentSeconds: 1e-9);
        Assert.Throws<ArgumentException>(() => RmsErrorControl.Run<int>(
            _ => throw new InvalidOperationException("must not run"), _ => throw new InvalidOperationException("must not run"),
            1.0, Array.Empty<double>(), o));
    }

    [Fact]
    public void Bug1448_the_cct_search_refuses_an_invalid_step()
    {
        foreach (double step in new[] { 0.0, -0.01, double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => CctSearch.Run(_ => true, 10, step, 5, 0));
        _ = CctSearch.Run(_ => true, 10, 0.01, 5, 0);
    }

    [Fact]
    public void Bug1042_unwrapping_an_infinite_angle_is_refused_instead_of_looping()
    {
        Assert.Throws<ArgumentException>(() => BusFrequencyMeter.Unwrap(new[] { 0.0, double.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() => BusFrequencyMeter.Unwrap(new[] { double.NegativeInfinity, 0.0 }));
        var a = new[] { 0.0, 3.0, -3.0 };
        BusFrequencyMeter.Unwrap(a);
        Assert.Equal(-3.0 + 2.0 * Math.PI, a[2], 12);
    }

    // ------------------------------------------------------------------------------------------------ IEC 61400

    private static Iec61400Data Iec(Iec61400Protection? protection = null) =>
        Rc5Wp23Iec61400Tests.Unit(Iec61400TurbineType.Type4A, Iec61400QControlMode.ReactivePower, protection: protection);

    private static Iec61400Protection Protection(double tuunder) => new(1.2, 0.85, 1.1, 0.9, Iec61400Table.Constant(1.0),
        Iec61400Table.Constant(tuunder), Iec61400Table.Constant(1.0), Iec61400Table.Constant(1.0), 0.0, 0.01, 1.0);

    [Fact]
    public void Bug656_a_negative_protection_delay_is_a_problem()
    {
        Assert.Contains(Iec61400Data.Problems(Iec(Protection(-0.05))), s => s.StartsWith("tuunder:", StringComparison.Ordinal));
        Assert.DoesNotContain(Iec61400Data.Problems(Iec(Protection(0.0))), s => s.StartsWith("tuunder:", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug657_a_negative_current_limit_table_output_is_a_problem()
    {
        Iec61400Data a = Iec();
        Assert.Contains(Iec61400Data.Problems(a with { CurrentLimit = a.CurrentLimit with { Ipvdl = Iec61400Table.Constant(-0.1) } }),
            s => s.StartsWith("ipvdl:", StringComparison.Ordinal));
        Assert.Contains(Iec61400Data.Problems(a with { CurrentLimit = a.CurrentLimit with { Iqvdl = new Iec61400Table(new[] { 0.0, 1.0 }, new[] { 1.1, -0.2 }) } }),
            s => s.StartsWith("iqvdl:", StringComparison.Ordinal));
        Assert.Empty(Iec61400Data.Problems(a));
    }

    [Fact]
    public void Bug670_a_table_keeps_its_own_copy_of_the_points()
    {
        double[] xs = { 0.0, 1.0 }, ys = { 1.0, 2.0 };
        var t = new Iec61400Table(xs, ys);
        ys[1] = double.NaN; xs[1] = -5.0;
        Assert.Equal(1.5, t.Evaluate(0.5));
        Assert.False(t.Y is double[]);
        Assert.Throws<NotSupportedException>(() => ((IList<double>)Iec61400Table.Constant(1.0).X)[0] = 3.0);
    }

    [Fact]
    public void Bug675_an_undefined_turbine_type_is_a_problem()
    {
        Assert.Contains(Iec61400Data.Problems(Iec() with { Type = (Iec61400TurbineType)9 }), s => s.Contains("is not Type 4A or Type 4B", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug925_an_infinite_tuss_is_a_problem()
    {
        Iec61400Data a = Iec();
        Assert.Contains(Iec61400Data.Problems(a with { QControl = a.QControl with { Tuss = double.PositiveInfinity } }),
            s => s.StartsWith("tuss", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------ grid code

    private static RmsConverterTrace Trace(string name, int bus) => new(name, bus, new[] { 1.0 }, new[] { 0.5 }, new[] { 0.0 },
        new[] { 0.5 }, new[] { 0.0 }, new[] { false });

    [Fact]
    public void Bug560_797_the_unit_s_own_converter_trace_is_chosen_by_name_at_a_shared_bus()
    {
        Generator gen = IeeeCases.Case9().Generators[0] with { Name = "unit-b" };
        int bus = gen.Bus;
        RmsConverterTrace a = Trace("unit-a", bus), b = Trace("unit-b", bus), other = Trace("x", bus + 100);

        Assert.Same(b, GridCodeChecks.OwnConverterTrace(new[] { a, b }, gen, out bool amb1));
        Assert.False(amb1);
        Assert.Same(a, GridCodeChecks.OwnConverterTrace(new[] { other, a }, gen, out bool amb2));   // one trace at the bus: as before
        Assert.False(amb2);
        Assert.Null(GridCodeChecks.OwnConverterTrace(new[] { a, Trace("unit-c", bus) }, gen, out bool amb3));
        Assert.True(amb3);
        Assert.Null(GridCodeChecks.OwnConverterTrace(null, gen, out bool amb4));
        Assert.False(amb4);
    }
}
