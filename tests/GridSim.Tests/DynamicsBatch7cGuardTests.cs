using System.Collections.ObjectModel;
using System.Numerics;
using System.Text;
using GridSim.Core.Assets;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics;
using GridSim.Core.Dynamics.CoSim;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Dynamics.Impedance;
using GridSim.Core.Dynamics.LongTerm;
using GridSim.Core.Dynamics.Plugins;
using GridSim.Core.Dynamics.SmallSignal;
using GridSim.Core.Dynamics.SmallSignal.Full;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.Frequency;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Simulation;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, dynamics batch 7c (2026-12-05): the rest of GridSim.Core.Dynamics (user models, small signal, plug-ins,
/// long term, impedance, distributed, forming, the swing kernel and its callers, co-simulation, frequency limits). Each test
/// names its tracker id. Every valid input runs exactly as before; these are malformed inputs that used to be accepted, and
/// views a caller could cast back to their backing collections.
/// </summary>
public sealed class DynamicsBatch7cGuardTests
{
    private static void ReadOnlyView<T>(IReadOnlyList<T> view) => Assert.IsType<ReadOnlyCollection<T>>(view);

    // ------------------------------------------------------------------------------------------------ user models

    [Fact]
    public void Bug546_a_derived_constant_that_overflows_is_refused_naming_it()
    {
        CompiledModel c = ModelCompiler.Compile(UserModelLibrary.Document("IEEET1"));
        var ex = Assert.Throws<UserModelException>(() => ModelInstance.Create(c, new Dictionary<string, double> { ["Kf"] = 1e300, ["Tf"] = 1e-10 }));
        Assert.Contains(ex.Issues, i => i.Code == "non-finite" && i.Object == "derived KfOverTf");
        Assert.NotNull(ModelInstance.Create(c));   // the document's own values still bind
    }

    [Fact]
    public void Bug658_878_886_887_1296_user_model_lists_are_read_only_views()
    {
        ReadOnlyView(ModelFormat.Roles);
        ReadOnlyView(DeclarativeRelay.MachinePorts);
        ReadOnlyView(UserModelLibrary.Ids);
        ModelDocument d = UserModelLibrary.Document("IEEET1");
        ReadOnlyView(d.Parameters);
        ReadOnlyView(d.Derived);
        ReadOnlyView(d.Inputs);
        ReadOnlyView(d.Outputs);
        ReadOnlyView(d.Blocks);
        ReadOnlyView(d.Blocks[0].Inputs);
        ReadOnlyView(d.Initialisation.Steps);
        CompiledModel c = ModelCompiler.Compile(d);
        ReadOnlyView(c.Order);
        Assert.Equal(c.OrderDigest, ModelCompiler.Compile(UserModelLibrary.Document("IEEET1")).OrderDigest);
        Assert.True(ModelFormat.IsRole("exciter"));
        Assert.True(ModelFormat.IsRole("relay"));
    }

    [Fact]
    public void Bug992_a_non_finite_operating_point_is_refused_before_any_state_is_written()
    {
        ModelInstance m = R408UserModelBlockTests.Make(R408UserModelBlockTests.Single("lag", "\"gain\": 2.0, \"time\": 0.5", init: "[0.0]"));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.Initialize(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.Initialize(double.PositiveInfinity));
        m.Initialize(0.0);
        Assert.True(double.IsFinite(m.Step(1.0, 0.01)));
    }

    [Fact]
    public void Bug1358_dead_band_and_table_refuse_a_NaN_input_instead_of_masking_it()
    {
        ModelInstance db = R408UserModelBlockTests.Make(R408UserModelBlockTests.Single("deadband", "\"lower\": -0.1, \"upper\": 0.2"));
        Assert.Equal("non-finite", Assert.Single(Assert.Throws<UserModelException>(() => db.Step(double.NaN, 0.01)).Issues).Code);
        Assert.Equal(0.0, db.Step(0.1, 0.01));
        ModelInstance tb = R408UserModelBlockTests.Make(R408UserModelBlockTests.Single("table1d", "",
            extra: ", \"table\": { \"x\": [0, 1, 2], \"y\": [0, 10, 12], \"xUnit\": \"pu\", \"yUnit\": \"pu\" }"));
        Assert.Equal("non-finite", Assert.Single(Assert.Throws<UserModelException>(() => tb.Step(double.NaN, 0.01)).Issues).Code);
        Assert.Equal(12.0, tb.Step(5.0, 0.01));
    }

    // ------------------------------------------------------------------------------------------------ small signal

    private static SmallSignalModel Smib() => SmallSignalAssembler.BuildSwingFromCoupling(
        new[] { 3.5, 1e8 }, new double[,] { { 0, 1.732 }, { 1.732, 0 } }, new[] { 1, 2 }, 50.0);

    [Fact]
    public void Bug542_a_right_half_plane_threshold_that_is_not_finite_and_non_negative_is_refused()
    {
        SmallSignalModel m = Smib();
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, -1e-9 })
            Assert.Throws<ArgumentOutOfRangeException>(() => ModalAnalysis.Analyze(m, bad));
        Assert.NotNull(ModalAnalysis.Analyze(m));

        (FullSmallSignalModel fm, _) = FullSmib(FullMachineModel.Classical);
        Assert.Throws<ArgumentOutOfRangeException>(() => FullModalAnalysis.Analyze(fm, new FullModalOptions(RhpTolerance: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FullModalAnalysis.Analyze(fm, new FullModalOptions(RhpTolerance: -1.0)));
    }

    [Fact]
    public void Bug544_an_infinite_residual_gate_or_tolerance_is_refused()
    {
        (FullSmallSignalModel fm, _) = FullSmib(FullMachineModel.Classical);
        Assert.Throws<ArgumentOutOfRangeException>(() => FullModalAnalysis.Analyze(fm, new FullModalOptions(ResidualGate: double.PositiveInfinity)));
        var op = new BandedArnoldiOperator(4, 1, 1, (i, j) => i == j ? 1.0 + i : 0.1);
        Assert.Throws<ArgumentOutOfRangeException>(() => ArnoldiEigen.Compute(op, new Complex(0.5, 0.0), new ArnoldiOptions(1, RelativeTolerance: double.PositiveInfinity)));
    }

    private static (FullSmallSignalModel Model, FullMachineSpec[] Specs) FullSmib(FullMachineModel machine)
    {
        (GridModel model, PowerFlowResult pf) = R412Fixtures.Smib(90.0, 1.0, 0.4);
        FullMachineSpec[] specs =
        {
            new(0, FullMachineModel.Classical, Xdp: R412Fixtures.XInf, InfiniteBus: true),
            new(1, machine, Xdp: 0.3),
        };
        return (FullModelAssembler.Assemble(model, pf, specs), specs);
    }

    [Fact]
    public void Bug875_an_undefined_machine_model_is_refused()
    {
        var ex = Assert.Throws<ArgumentException>(() => FullSmib((FullMachineModel)99));
        Assert.Contains("is not a model", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug880_parsed_machine_bindings_are_read_only_views()
    {
        (GridModel model, _) = R412Fixtures.Smib(90.0, 1.0, 0.4);
        int bus = model.Generators[1].Bus;
        byte[] json = Encoding.UTF8.GetBytes("{ \"format\": \"gridsim-modal-machines/1\", \"machines\": [ { \"bus\": "
            + bus.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", \"xdp\": 0.3, \"coded\": [ \"AcExciter\" ] } ] }");
        FullMachineBindings b = FullMachineBindings.Parse(json, model, _ => null);
        ReadOnlyView(b.Specs);
        ReadOnlyView(b.ModelHashes);
        ReadOnlyView(b.Specs[0].CodedControllers!);
    }

    [Fact]
    public void Bug882_a_band_wider_than_the_matrix_allocates_nothing_for_it()
    {
        var wide = new BandedArnoldiOperator(1, int.MaxValue, int.MaxValue, (i, j) => 2.0);
        Assert.Equal(2.0, wide.Norm1);
        var narrow = new BandedArnoldiOperator(5, 4, 4, (i, j) => i == j ? 3.0 : 0.5);
        var wider = new BandedArnoldiOperator(5, 400, 400, (i, j) => i == j ? 3.0 : 0.5);
        Assert.Equal(narrow.Norm1, wider.Norm1);
    }

    [Fact]
    public void Bug1401_the_swing_coupling_builder_refuses_invalid_physical_inputs()
    {
        double[,] k = { { 0, 1.0 }, { 1.0, 0 } };
        Assert.Throws<ArgumentException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { 0.0, 3.0 }, k, new[] { 1, 2 }, 50.0));
        Assert.Throws<ArgumentException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { -3.0, 3.0 }, k, new[] { 1, 2 }, 50.0));
        Assert.Throws<ArgumentException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { 3.0, 3.0 }, k, new[] { 1 }, 50.0));
        Assert.Throws<ArgumentException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { 3.0, 3.0 }, new double[,] { { 0, double.NaN }, { 1.0, 0 } }, new[] { 1, 2 }, 50.0));
        Assert.Throws<ArgumentException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { 3.0, 3.0 }, k, new[] { 1, 2 }, 50.0, new[] { double.NaN, 0.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SmallSignalAssembler.BuildSwingFromCoupling(new[] { 3.0, 3.0 }, k, new[] { 1, 2 }, double.NaN));
        Assert.Equal(4, Smib().Order);
    }

    // ------------------------------------------------------------------------------------------------ plug-ins

    private sealed class GainGovernor(double k) : IUserGovernor
    {
        private double _pm;
        public void Initialize(double pm0) => _pm = pm0;
        public double Step(double speedDev, double dt) => _pm - k * speedDev;
    }

    private sealed class GovernorFactory : IUserModelFactory
    {
        public string Id => "GAIN_GOV";
        public UserModelRole Role => UserModelRole.Governor;
        public IReadOnlyList<PluginParameter> Parameters { get; } = new[] { new PluginParameter("K", "pu", 1.0, 0.0, 2.0) };
        public object Create(IReadOnlyList<double> parameters) => new GainGovernor(parameters[0]);
    }

    private sealed class NullInjection : IUserInjection
    {
        public (double Re, double Im) NortonAdmittance => (0.0, 0.0);
        public void Initialize(in InjectionStart s) { }
        public (double Re, double Im) Current(double vRe, double vIm) => (0.0, 0.0);
        public void Commit(double vRe, double vIm) { }
        public void Step(double t, double vRe, double vIm, double dt) { }
        public double ActiveCurrent => 0.0;
        public double ReactiveCurrent => 0.0;
        public bool InDip => false;
    }

    private sealed class RoleSixInjectionFactory : IUserModelFactory
    {
        public string Id => "ROLE_SIX";
        public UserModelRole Role => (UserModelRole)6;
        public IReadOnlyList<PluginParameter> Parameters { get; } = Array.Empty<PluginParameter>();
        public object Create(IReadOnlyList<double> parameters) => new NullInjection();
    }

    [Fact]
    public void Bug877_888_plugin_declarations_and_bound_values_are_read_only_views()
    {
        var def = new PluginModelDefinition(new GovernorFactory(), "Fake", "fake.dll", new string('0', 64), PluginContract.Version);
        ReadOnlyView(def.Parameters);
        var bound = new PluginModel(def, new Dictionary<string, double> { ["K"] = 1.5 });
        ReadOnlyView(bound.Values);
        Assert.Equal(1.5, bound.Values[0]);
    }

    [Fact]
    public void Bug1320_a_contract_1_model_held_with_no_role_is_refused_even_when_it_is_an_injection()
    {
        var def = new PluginModelDefinition(new RoleSixInjectionFactory(), "Fake", "fake.dll", new string('0', 64), PluginContract.Version);
        var ex = Assert.Throws<PluginRefusedException>(() => new PluginModel(def));
        Assert.Contains("which no adapter binds", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug879_the_current_culture_string_comparers_are_refused()
    {
        Assert.NotNull(PluginDenylist.CultureRefusal("System.StringComparer", "System.StringComparer", "get_CurrentCulture", Array.Empty<string>()));
        Assert.NotNull(PluginDenylist.CultureRefusal("System.StringComparer", "System.StringComparer", "get_CurrentCultureIgnoreCase", Array.Empty<string>()));
        Assert.Null(PluginDenylist.CultureRefusal("System.StringComparer", "System.StringComparer", "get_Ordinal", Array.Empty<string>()));
        Assert.Null(PluginDenylist.CultureRefusal("System.StringComparer", "System.StringComparer", "get_InvariantCulture", Array.Empty<string>()));
    }

    [Fact]
    public void Bug890_a_parsed_plugin_configuration_is_read_only()
    {
        byte[] json = Encoding.UTF8.GetBytes("{ \"schema\": \"gridsim-plugins/1\", \"assemblies\": [ { \"path\": \"a.dll\", \"sha256\": \""
            + new string('0', 64) + "\", \"models\": [ \"M1\" ] } ] }");
        PluginConfig c = PluginConfig.Parse(json, Path.Combine(AppContext.BaseDirectory, "plugins.json"));
        ReadOnlyView(c.Assemblies);
        ReadOnlyView(c.Assemblies[0].Models);
    }

    // ------------------------------------------------------------------------------------------------ long term

    [Fact]
    public void Bug592_infinite_long_term_tolerances_are_refused()
    {
        var model = new GridModel
        {
            Name = "lt2", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 100.0, BaseKv: 132) },
            Generators = new[] { new Generator(1, Pg: 100.0, Vg: 1.0, MBase: 100, Name: "G1") },
            Branches = new[] { new Branch(1, 2, 0.0, 0.1, Name: "L1") },
        };
        LongTermCase Case() => new(1.0, 10.0, 0.0, new[] { new LongTermUnit(0, 0.05) }, null, Array.Empty<OltcTimerSpec>(),
            Array.Empty<RecoveringLoadSpec>(), Array.Empty<LongTermEvent>());
        Assert.Throws<ArgumentException>(() => QssEngine.Run(model, Case() with { PowerFlowTolerancePu = double.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() => QssEngine.Run(model, Case() with { EquilibriumToleranceMw = double.PositiveInfinity }));
    }

    [Fact]
    public void Bug593_717_agc_refuses_an_overflowing_participation_sum_and_bad_steps_before_moving()
    {
        Assert.Throws<ArgumentException>(() => new AgcModel(0.01, 80.0, null, new[] { 1e308, 1e308 }));
        var agc = new AgcModel(0.01, 80.0, null, new[] { 1.0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => agc.Advance(double.NaN, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => agc.Advance(-1.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => agc.Advance(-1.0, 0.0));
        Assert.Equal(0.0, agc.TotalMw);
        agc.Advance(-1.0, 1.0);
        Assert.Equal(0.8, agc.TotalMw, 12);
    }

    [Fact]
    public void Bug716_load_recovery_refuses_a_non_finite_voltage_before_moving()
    {
        var load = new LoadRecoveryQss(new RecoveringLoadSpec(2, 60.0, 60.0, 0.0, 2.0, 0.0, 2.0), 50.0, 10.0, 1.0);
        double xp = load.XpMw, xq = load.XqMvar;
        Assert.Throws<ArgumentOutOfRangeException>(() => load.Advance(double.NaN, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => load.Advance(double.PositiveInfinity, 1.0));
        Assert.Equal(xp, load.XpMw);
        Assert.Equal(xq, load.XqMvar);
        load.Advance(0.95, 1.0);
        Assert.True(double.IsFinite(load.XpMw));
    }

    // ------------------------------------------------------------------------------------------------ impedance

    private static GridFollowingImpedance Gfl() => GridFollowingImpedance.FromParameters(
        7, new ConverterOperatingPoint(1.02, 0.0, 0.8, 0.2, 1.02 * 0.8, -1.02 * 0.2), ImpedanceModelDetail.PllOuter,
        ProvenanceTag.CuratedPlaceholder, 10.0, 0.707, 0.0);

    [Fact]
    public void Bug963_964_965_the_scan_refuses_a_non_finite_band_an_oversized_grid_and_an_undefined_criterion()
    {
        var ok = new ImpedanceStabilityOptions { FMinHz = 0.1, FMaxHz = 250.0, PointsPerDecade = 10, F0Hz = 50.0, UseCanonicalThevenin = true };
        Assert.Throws<ArgumentException>(() => ImpedanceStabilityScan.Run(ok with { Criterion = (StabilityCriterion)9 }, Gfl()));
        Assert.Throws<ArgumentException>(() => ImpedanceStabilityScan.Run(ok with { FMaxHz = double.PositiveInfinity }, Gfl()));
        Assert.Throws<ArgumentException>(() => ImpedanceStabilityScan.Run(ok with { FMinHz = double.NaN }, Gfl()));
        Assert.Equal("fMax", Assert.Throws<ArgumentOutOfRangeException>(() => ImpedanceStabilityScan.LogGrid(0.1, double.PositiveInfinity, 10)).ParamName);
        Assert.Equal("fMin", Assert.Throws<ArgumentOutOfRangeException>(() => ImpedanceStabilityScan.LogGrid(double.NaN, 250.0, 10)).ParamName);
        Assert.Equal("pointsPerDecade", Assert.Throws<ArgumentOutOfRangeException>(() => ImpedanceStabilityScan.LogGrid(1e-300, 1e300, int.MaxValue)).ParamName);
        Assert.Equal(41, ImpedanceStabilityScan.LogGrid(0.1, 1000.0, 10).Length);
    }

    [Fact]
    public void Bug991_the_canonical_thevenin_refuses_non_finite_strength_inputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.TheveninRx(double.NaN, 10.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.TheveninRx(double.PositiveInfinity, 10.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.TheveninRx(3.0, double.NaN, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.TheveninRx(3.0, -1.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.TheveninRx(3.0, 10.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridImpedanceAssembler.CanonicalThevenin(double.NaN, 10.0, 1.0, 100.0));
        (double r, double x) = GridImpedanceAssembler.TheveninRx(3.0, 10.0, 1.0);
        Assert.True(r > 0.0 && x > 0.0);
    }

    // ------------------------------------------------------------------------------------------------ distributed

    [Fact]
    public void Bug703_a_slip_limit_that_is_not_a_finite_angle_above_zero_is_refused()
    {
        Complex[,] y = { { new Complex(0.0, -2.0) } };
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, 0.0, -1.0 })
        {
            var ex = Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalMultiMachine.Simulate(
                new[] { 5.0 }, new[] { 0.0 }, new[] { 0.5 }, new[] { 1.1 }, new[] { 0.3 }, y, 50.0, 0.01, 0.1, null, bad));
            Assert.Equal("slipLimitRad", ex.ParamName);
        }
    }

    private static GridModel Chain() => new()
    {
        Name = "r060-chain",
        BaseMva = 100,
        Buses = new Bus[] { new(1, BusType.Slack), new(2, BusType.Pq), new(3, BusType.Pq), new(4, BusType.Pq) },
        Generators = new Generator[]
        {
            new(Bus: 1, Pg: 4000, MBase: 5000, H: 5.0, Type: "ccgt"),
            new(Bus: 3, Pg: 1500, MBase: 2000, H: 1.0, Type: "recip"),
            new(Bus: 4, Pg: 800, MBase: 1000, H: 3.0, Type: "hydro"),
        },
        Branches = new Branch[] { new(1, 2, R: 0.0, X: 0.05), new(2, 3, R: 0.0, X: 0.15), new(3, 4, R: 0.0, X: 0.05) },
    };

    [Fact]
    public void Bug939_1330_multi_domain_event_shares_and_times_are_checked()
    {
        GridModel m = Chain();
        var dist = new DistributedConfig();
        (IReadOnlyList<SpeedDomain> domains, _) = DomainAssignment.Assign(m, dist);
        List<SpeedDomain> masses = domains.Where(d => d.IsSwingMass).ToList();
        double[,] k = DomainCoupling.SynchronisingMatrix(m, masses, dist);
        var cfg = new DynamicsConfig { InertiaModel = InertiaModel.Distributed, DurationSeconds = 2 };
        var ev = new[] { new FrequencyEvent(1.0, -300.0) };
        MultiDomainSwing.Result Run(FrequencyEvent[] events, double[] share) =>
            MultiDomainSwing.Simulate(domains, k, new double[3, 3], 6300, events, cfg, dist, new[] { share });
        Assert.Throws<ArgumentException>(() => Run(ev, new[] { 0.5, 0.0, 0.0 }));
        Assert.Throws<ArgumentException>(() => Run(ev, new[] { -1.0, 1.0, 1.0 }));
        Assert.Throws<ArgumentException>(() => Run(ev, new[] { double.NaN, 0.0, 1.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(new[] { new FrequencyEvent(double.NaN, -300.0) }, new[] { 0.0, 0.0, 1.0 }));
        Assert.NotNull(Run(ev, new[] { 0.25, 0.25, 0.5 }));
    }

    // ------------------------------------------------------------------------------------------------ swing family

    [Fact]
    public void Bug597_1382_an_infinite_real_or_virtual_inertia_is_refused()
    {
        var loss = new[] { new FrequencyEvent(1.0, -1000.0) };
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyDynamics.Simulate(double.PositiveInfinity, 30000.0, loss));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyDynamics.Simulate(double.NaN, 30000.0, loss));
        var vsm = new DynamicsConfig { Forming = FormingMode.Vsm, VirtualInertiaMwS = double.PositiveInfinity };
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyDynamics.Simulate(200000.0, 30000.0, loss, vsm));
        Assert.Throws<InvalidOperationException>(() => GridSim.Core.Dynamics.Forming.FormingKernel.EffectiveFormingInertiaMwS(1e308, 1e308));
    }

    [Fact]
    public void Bug1330_an_event_time_that_is_not_finite_is_refused_not_dropped()
    {
        foreach (double t in new[] { double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyDynamics.Simulate(200000.0, 30000.0, new[] { new FrequencyEvent(t, -1000.0) }));
    }

    [Fact]
    public void Bug988_a_batch_run_beyond_the_step_cap_is_refused_before_allocating()
    {
        var cfg = new DynamicsConfig { StepSeconds = 2e-8, DurationSeconds = 30.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyDynamics.Simulate(200000.0, 30000.0, new[] { new FrequencyEvent(1.0, -1000.0) }, cfg));
        Assert.Equal(300, SwingKernel.BatchStepCount(new DynamicsConfig { StepSeconds = 0.1, DurationSeconds = 30.0 }));
    }

    [Fact]
    public void Bug1294_a_service_list_changed_after_construction_changes_nothing()
    {
        var services = new List<SystemResponseService> { new(200.0, 0.2, 0.5, 1.0) };
        var live = new FrequencyIntegrator(200000.0, 30000.0, new DynamicsConfig { SystemResponseServices = services });
        var copy = new FrequencyIntegrator(200000.0, 30000.0, new DynamicsConfig { SystemResponseServices = services.ToArray() });
        services.Clear();
        for (int n = 0; n < 20; n++)
        {
            live.Step(0.1, -1000.0);
            copy.Step(0.1, -1000.0);
            Assert.Equal(BitConverter.DoubleToInt64Bits(copy.FrequencyHz), BitConverter.DoubleToInt64Bits(live.FrequencyHz));
        }
    }

    [Fact]
    public void Bug1010_a_live_step_that_overflows_in_seconds_is_refused_before_anything_moves()
    {
        var sim = new LiveSim(IeeeCases.Case30(), holdSteady: true);
        SimFrame first = sim.Step(1, 1.0);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => sim.Step(2, double.MaxValue));
        Assert.Equal("stepMinutes", ex.ParamName);
        SimFrame next = sim.Step(2, 1.0);
        Assert.Equal(first.Hour + 1.0 / 60.0, next.Hour, 12);
    }

    [Fact]
    public void Bug1332_an_active_rocof_limit_that_is_not_finite_and_non_negative_is_refused()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, -0.5 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyLimits.RequireRocofLimit(bad));
            Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyLimits.AssessTrace(Array.Empty<FrequencySample>(), bad));
            Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyLimits.Assess(FrequencyDynamics.Simulate(200000.0, 30000.0, new[] { new FrequencyEvent(1.0, -1000.0) }), bad));
        }
        FrequencyLimits.RequireRocofLimit(0.0);
        FrequencyLimits.RequireRocofLimit(FrequencyLimits.ActiveRocofLimitHzPerS);
    }

    [Fact]
    public void Bug1333_an_undefined_inertia_model_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InertiaModelSelector.Create((InertiaModel)7));
        Assert.Throws<ArgumentOutOfRangeException>(() => InertiaModelSelector.Resolve((InertiaModel)7));
        Assert.Throws<ArgumentOutOfRangeException>(() => InertiaModelSelector.Label((InertiaModel)7));
        Assert.Equal(InertiaModel.Distributed, InertiaModelSelector.Create(InertiaModel.Distributed).resolved);
        Assert.Equal("Lumped scalar (COI)", InertiaModelSelector.Label(InertiaModel.LumpedScalar));
    }

    // ------------------------------------------------------------------------------------------------ assets, co-simulation

    [Fact]
    public void Bug602_negative_grid_forming_inertia_or_damping_is_a_problem()
    {
        AssetClass Gfm(string key, double v) => new("gfm1", AssetKind.GridFormingInverter, "",
            new Dictionary<string, double> { [key] = v }, new Dictionary<string, AssetClassProvenance>());
        Assert.Contains(AssetClassSupport.Problems(Gfm(AssetParams.DampingMwPerHz, -5.0)), p => p.Contains(AssetParams.DampingMwPerHz, StringComparison.Ordinal));
        Assert.Contains(AssetClassSupport.Problems(Gfm(AssetParams.SynInertiaMwsPerHz, -1.0)), p => p.Contains(AssetParams.SynInertiaMwsPerHz, StringComparison.Ordinal));
        Assert.DoesNotContain(AssetClassSupport.Problems(Gfm(AssetParams.DampingMwPerHz, 5.0)), p => p.Contains("0 or more", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug642_co_simulation_sources_refuse_non_finite_values_and_times()
    {
        Assert.Throws<ArgumentException>(() => new PhasorSide(new Complex(double.NaN, 0.0), new Complex(0.0, 1.0)));
        Assert.Throws<ArgumentException>(() => new PhasorSide(Complex.One, new Complex(0.0, double.PositiveInfinity)));
        Assert.Throws<ArgumentException>(() => new PhasorSide(new Complex(double.PositiveInfinity, 0.0), 50.0, 300.0, 5e-4));
        var side = new PhasorSide(new Complex(0.0, -10000.0), 50.0, 300.0, 5e-4);
        Assert.Throws<ArgumentOutOfRangeException>(() => side.ScheduleSourceChange(double.NaN, Complex.One));
        Assert.Throws<ArgumentOutOfRangeException>(() => side.ScheduleSourceChange(double.PositiveInfinity, Complex.One));
        Assert.Throws<ArgumentException>(() => side.ScheduleSourceChange(0.3, new Complex(double.NaN, 0.0)));
        side.ScheduleSourceChange(0.3, new Complex(0.0, -11000.0));
    }
}
