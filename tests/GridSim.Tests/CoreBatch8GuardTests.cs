using System.Collections.ObjectModel;
using GridSim.Core.Assets;
using GridSim.Core.Assets.Protection;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics;
using GridSim.Core.Estimation;
using GridSim.Core.Estimation.Dse;
using GridSim.Core.Estimation.Security;
using GridSim.Core.Harmonics;
using GridSim.Core.Harmonics.Planning;
using GridSim.Core.Harmonics.Planning.Flicker;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Synchrophasor;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, core batch 8 (2026-12-05): GridSim.Core Assets, Estimation, Harmonics and Synchrophasor. Each test names
/// its tracker id. Every valid input runs exactly as before; these are malformed inputs that used to be accepted, views a
/// caller could cast back to their backing collections, and finite inputs whose intermediate sums overflowed.
/// </summary>
public sealed class CoreBatch8GuardTests
{
    private static void ReadOnlyView<T>(IReadOnlyList<T> view) => Assert.IsType<ReadOnlyCollection<T>>(view);

    private static readonly Dictionary<string, AssetClassProvenance> Prov = new()
    {
        [AssetClass.DefaultKey] = new(ProvenanceTag.CuratedPlaceholder, "test class [VERIFY]"),
    };

    private static AssetClass Gfl(string key, double value) => new("gfl1", AssetKind.GridFollowingInverter, "",
        new Dictionary<string, double> { [key] = value }, new Dictionary<string, AssetClassProvenance>());

    // Two storage units bound to one grid-following class, behind the helpers' synchronous slack.
    private static GridModel TwoBoundUnits() => AssetTestHelpers.Model(
        AssetTestHelpers.Bundle(new[] { AssetTestHelpers.GflClass("gfl") }, new AssetBinding("storage", "gfl")),
        new Generator(Bus: 1, Pg: 100, MBase: 400, Type: "storage"),
        new Generator(Bus: 1, Pg: 50, MBase: 400, Type: "storage"));

    // ------------------------------------------------------------------------------------------------ assets

    [Fact]
    public void Bug543_the_fleet_views_are_read_only()
    {
        AssetDynamicsFleet fleet = AssetDynamicsFleet.Build(TwoBoundUnits(), 50.0);
        Assert.Equal(2, fleet.Count);
        ReadOnlyView(fleet.Assets);
        ReadOnlyView(fleet.DispatchMw);
        Assert.Equal(new[] { 100.0, 50.0 }, fleet.DispatchMw);
    }

    [Fact]
    public void Bug1291_a_refused_dispatch_leaves_every_unit_at_its_previous_output()
    {
        GridModel m = TwoBoundUnits();
        AssetDynamicsFleet fleet = AssetDynamicsFleet.Build(m, 50.0);
        GridModel bad = m.CopyWith(generators: m.Generators.Select((g, i) => i switch
        {
            1 => g with { Pg = 60.0 },
            2 => g with { Pg = double.NaN },
            _ => g,
        }).ToList());
        Assert.Throws<ArgumentOutOfRangeException>(() => fleet.SetDispatch(bad));
        Assert.Equal(new[] { 100.0, 50.0 }, fleet.DispatchMw);   // the first unit was not updated either

        GridModel good = m.CopyWith(generators: m.Generators.Select((g, i) => i == 1 ? g with { Pg = 60.0 } : g).ToList());
        fleet.SetDispatch(good);
        Assert.Equal(new[] { 60.0, 50.0 }, fleet.DispatchMw);
    }

    [Fact]
    public void Bug586_protection_instances_are_a_copy_taken_at_construction()
    {
        var list = new List<ProtectionInstance> { new("d1", "c", 1, 10.0) };
        var model = new ProtectionModel(new AssetClassLibrary(Array.Empty<AssetClass>()), list);
        list.Add(new ProtectionInstance("d2", "c", 99, 10.0));
        Assert.Single(model.Instances);
        ReadOnlyView(model.Instances);
        ProtectionModel again = model with { Instances = list };
        Assert.Equal(2, again.Instances.Count);
        ReadOnlyView(again.Instances);
    }

    [Fact]
    public void Bug666_the_accepted_and_refused_key_tables_are_read_only()
    {
        Assert.IsType<ReadOnlyDictionary<string, string>>(AssetClassSupport.RefusedKeys);
        Assert.IsType<ReadOnlySet<string>>(AssetClassSupport.AcceptedKeys(AssetKind.GridFollowingInverter));
        Assert.IsType<ReadOnlySet<string>>(AssetClassSupport.AcceptedKeys(AssetKind.SynchronousMachine));
        Assert.Contains(AssetParams.ActuateTauS, AssetClassSupport.AcceptedKeys(AssetKind.GridFollowingInverter));
    }

    [Fact]
    public void Bug768_a_negative_storage_capacity_is_a_problem_and_zero_is_not()
    {
        Assert.Contains(AssetClassSupport.Problems(Gfl(AssetParams.CapacityMwh, -100.0)), p => p.Contains(AssetParams.CapacityMwh, StringComparison.Ordinal));
        Assert.DoesNotContain(AssetClassSupport.Problems(Gfl(AssetParams.CapacityMwh, 0.0)), p => p.Contains(AssetParams.CapacityMwh, StringComparison.Ordinal));
        Assert.Empty(AssetClassSupport.Problems(Gfl(AssetParams.CapacityMwh, 50.0)));
    }

    [Fact]
    public void Bug893_an_envelope_sweep_refuses_a_class_or_parameter_the_model_does_not_have()
    {
        AssetClass dg = AssetTestHelpers.GflClass("embedded-dg");
        GridModel m = AssetTestHelpers.Model(AssetTestHelpers.Bundle(new[] { dg }, new AssetBinding("storage", "embedded-dg")),
            new Generator(Bus: 1, Pg: 100, MBase: 400, Type: "storage"));
        var loss = new[] { new FrequencyEvent(1.0, -1000.0) };
        foreach (AssetSweepParam p in new[]
                 {
                     new AssetSweepParam("Embedded-DG", AssetParams.RocofTripHzPerS, 0.5, 1.0),   // case differs from the library
                     new AssetSweepParam("no-such-class", AssetParams.RocofTripHzPerS, 0.5, 1.0),
                     new AssetSweepParam("embedded-dg", "rocofTripHzPreS", 0.5, 1.0),             // misspelt parameter
                 })
        {
            var ex = Assert.Throws<ArgumentException>(() =>
                AssetEnvelope.Sweep(m, AssetTestHelpers.BaseDemandMw, loss, new DynamicsConfig(), new[] { p }));
            Assert.Equal("sweep", ex.ParamName);
        }
    }

    [Fact]
    public void Bug894_binding_rules_are_a_read_only_copy()
    {
        var rules = new List<AssetBinding> { new("wind*", "gfl") };
        var set = new AssetBindingSet(rules);
        rules.Clear();
        ReadOnlyView(set.Rules);
        Assert.Equal("gfl", set.Resolve(null, "wind-onshore"));
    }

    [Fact]
    public void Bug896_a_class_keeps_the_parameters_it_was_built_with()
    {
        var p = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [AssetParams.ActuateTauS] = 0.25 };
        var prov = new Dictionary<string, AssetClassProvenance>(Prov);
        var cls = new AssetClass("gfl1", AssetKind.GridFollowingInverter, "", p, prov);
        p[AssetParams.ActuateTauS] = double.NaN;
        prov.Clear();
        Assert.Equal(0.25, cls.Param(AssetParams.ActuateTauS, 0.0));
        Assert.Equal(0.25, cls.Param("ACTUATETAUS", 0.0));   // the given dictionary's comparer is kept
        Assert.IsNotType<Dictionary<string, double>>(cls.Params);
        Assert.True(cls.Provenance.ContainsKey(AssetClass.DefaultKey));
        AssetClass changed = cls with { Params = new Dictionary<string, double> { [AssetParams.ActuateTauS] = 0.5 } };
        Assert.Equal(0.5, changed.Param(AssetParams.ActuateTauS, 0.0));
        Assert.Equal(0.25, cls.Param(AssetParams.ActuateTauS, 0.0));
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(-0.01)]
    public void Bug897_a_back_test_tolerance_must_be_finite_and_not_negative(double bad)
    {
        FrequencyResponse sim = FrequencyDynamics.Simulate(40_000, 30_000, new[] { new FrequencyEvent(1.0, -1000.0) });
        var recorded = new RecordedFrequencyTrace(new List<(double, double)> { (0.0, 50.0), (1.0, 49.9), (2.0, 49.8) });
        Assert.Throws<ArgumentOutOfRangeException>(() => AssetValidation.Compare(sim, recorded, new ValidationTolerance(NadirHz: bad)));
        Assert.Throws<ArgumentOutOfRangeException>(() => AssetValidation.Compare(sim, recorded, new ValidationTolerance(RocofHzPerS: bad)));
        Assert.Throws<ArgumentOutOfRangeException>(() => AssetValidation.Compare(sim, recorded, new ValidationTolerance(NadirTimeS: bad)));
        _ = AssetValidation.Compare(sim, recorded);   // the default tolerances still run
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.02)]
    [InlineData(double.PositiveInfinity)]
    public void Bug901_a_protection_stage_refuses_a_bad_step_length_and_keeps_its_dwell(double dt)
    {
        var eval = new ProtectionEvaluator(new ProtectionStage(MonitoredQuantity.Frequency, ThresholdSense.Below, 49.0, 0.04, ProtectionAction.TripInfeed));
        Assert.Equal(ProtectionEdge.None, eval.Step(new AssetStepContext(48.0, 0, 0, 0.02, 0.0), 48.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => eval.Step(new AssetStepContext(48.0, 0, 0, dt, 0.02), 48.0));
        Assert.Equal(ProtectionEdge.Fired, eval.Step(new AssetStepContext(48.0, 0, 0, 0.02, 0.02), 48.0));   // 2 x 20 ms, as if no bad step
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-60.0)]
    public void Bug901_a_line_thermal_model_refuses_a_bad_tick_and_keeps_its_state(double dt)
    {
        var cable = new AssetClass("cable", AssetKind.Line, "", new Dictionary<string, double>
        {
            [AssetParams.ThermalTauMin] = 1.0,
            [AssetParams.DerateAtFullThermal] = 0.2,
        }, Prov);
        var line = new LineThermalDynamics(cable, "L1");
        line.Advance(new AssetStepContext(50, 0, 0, 60.0, 0.0, 1.0, 0.8));
        double before = line.ThermalState;
        Assert.Throws<ArgumentOutOfRangeException>(() => line.Advance(new AssetStepContext(50, 0, 0, dt, 60.0, 1.0, 0.8)));
        Assert.Equal(before, line.ThermalState);
    }

    [Theory]
    [InlineData(-100.0)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    public void Bug1030_a_soc_bucket_needs_a_capacity_above_zero(double capacity)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new SocBucket(capacity, 0.0, 1.0, 0.5));
        Assert.Equal("capacityMwh", ex.ParamName);
    }

    [Fact]
    public void Bug1295_an_undefined_asset_kind_is_not_supported()
    {
        Assert.False(AssetClassSupport.IsSupportedKind((AssetKind)99));
        Assert.True(AssetClassSupport.IsSupportedKind(AssetKind.GridFollowingInverter));
        var odd = new AssetClass("odd", (AssetKind)99, "", new Dictionary<string, double>(), Prov);
        Assert.Throws<InvalidDataException>(() => new AssetClassLibrary(new[] { odd }));
    }

    [Fact]
    public void Bug1297_a_stage_with_an_undefined_enum_is_refused()
    {
        var ok = new ProtectionStage(MonitoredQuantity.Frequency, ThresholdSense.Below, 49.0, 0.0, ProtectionAction.TripInfeed);
        _ = new ProtectionEvaluator(ok);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProtectionEvaluator(ok with { Quantity = (MonitoredQuantity)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProtectionEvaluator(ok with { Sense = (ThresholdSense)7 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProtectionEvaluator(ok with { Action = (ProtectionAction)99 }));
    }

    [Fact]
    public void Bug1357_a_nan_parameter_is_a_problem_and_an_infinite_threshold_is_not()
    {
        Assert.Contains(AssetClassSupport.Problems(Gfl(AssetParams.ActuateTauS, double.NaN)), p => p.Contains("'actuateTauS' to NaN", StringComparison.Ordinal));
        Assert.Empty(AssetClassSupport.Problems(Gfl(AssetParams.RocofTripHzPerS, double.PositiveInfinity)));   // a stage switched off
    }

    [Theory]
    [InlineData(ProvenanceTag.Counterfactual)]
    [InlineData(ProvenanceTag.UnvalidatedAtScale)]
    public void Bug1440_an_output_provenance_tag_is_refused_as_a_class_input(ProvenanceTag tag)
    {
        var cls = new AssetClass("gfl1", AssetKind.GridFollowingInverter, "", new Dictionary<string, double>(),
            new Dictionary<string, AssetClassProvenance> { [AssetClass.DefaultKey] = new(tag, "a result") });
        Assert.Contains(cls.ValidateProvenance(), e => e.Contains("an output tag", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => new AssetClassLibrary(new[] { cls }).ValidateOrThrow());
        Assert.Empty(new AssetClass("gfl2", AssetKind.GridFollowingInverter, "", new Dictionary<string, double>(), Prov).ValidateProvenance());
    }

    [Fact]
    public void Bug1443_passive_plant_refuses_a_result_whose_flows_are_not_the_models_branches()
    {
        var cable = new AssetClass("cable-test", AssetKind.Line, "", new Dictionary<string, double>
        {
            [AssetParams.ThermalTauMin] = 1.0,
            [AssetParams.DerateAtFullThermal] = 0.2,
        }, Prov);
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 33), new Bus(2, BusType.Pq, BaseKv: 33), new Bus(3, BusType.Pq, BaseKv: 33) },
            Generators = new[] { new Generator(1, 0) },
            Branches = new[]
            {
                new Branch(1, 2, 0.02, 0.05, RateAMva: 50, Name: "L12"),
                new Branch(1, 3, 0.02, 0.05, RateAMva: 50, Name: "L13"),
            },
            AssetDynamics = new AssetDynamicsModel(new AssetClassLibrary(new[] { cable }), new AssetBindingSet(new[] { new AssetBinding("line", "cable-test") })),
        };
        PowerFlowResult Result(params LineFlow[] flows) => new()
        {
            Converged = true, Iterations = 1, MaxMismatch = 0,
            BusIds = new[] { 1, 2, 3 }, Vm = new[] { 1.0, 1.0, 1.0 }, VaDeg = new double[3],
            PInjMw = new double[3], QInjMvar = new double[3],
            LineFlows = flows, TotalLossMw = 0, TotalLossMvar = 0,
        };
        PassivePlantFleet fleet = PassivePlantFleet.Build(m);
        var swapped = Result(new LineFlow(1, 3, 40, 0, -40, 0, 0, 0), new LineFlow(1, 2, 5, 0, -5, 0, 0, 0));
        Assert.Throws<InvalidOperationException>(() => fleet.Advance(60.0, 0.0, swapped, m));
        // The same flows in the model's order (one reported from its far end) are read as before.
        var aligned = Result(new LineFlow(2, 1, -5, 0, 5, 0, 0, 0), new LineFlow(1, 3, 40, 0, -40, 0, 0, 0));
        Assert.Equal(2, fleet.Advance(60.0, 0.0, aligned, m).Count);
    }

    // ------------------------------------------------------------------------------------------------ estimation

    [Fact]
    public void Bug527_the_row_cap_is_applied_before_any_entry_is_read()
    {
        string path = TestTemp.NewFile();
        File.WriteAllText(path, "{ \"schema\": \"" + MeasurementSet.SchemaId + "\", \"takenUtc\": \"2024-03-01T00:00:00Z\", " +
            "\"measurements\": [ { \"kind\": \"VmPu\" }, { \"kind\": \"VmPu\" } ] }");
        var ex = Assert.Throws<InvalidDataException>(() => MeasurementSet.Load(path, maxMeasurements: 1));
        Assert.Contains("holds 2 measurements, above the 1 limit", ex.Message, StringComparison.Ordinal);
        // Under the cap the same file is still refused for its missing values, as before.
        var missing = Assert.Throws<InvalidDataException>(() => MeasurementSet.Load(path));
        Assert.Contains("missing 'value'", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug551_distrust_policy_views_are_read_only()
    {
        var control = new DistrustedSources(new[] { "scada" });
        Assert.IsType<ReadOnlySet<string>>(control.Sources);
        Assert.True(control.IsDistrusted("SCADA"));
        ReadOnlyView(DistrustedSourceSetting.ReservedSources);
    }

    [Fact]
    public void Bug555_a_rocof_filter_refuses_an_overflowing_noise_or_step_and_keeps_its_state()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrequencyRocofFilter(rocofProcessStd: 1e200));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrequencyRocofFilter(freqProcessStd: 1e200));
        var f = new FrequencyRocofFilter();
        FrequencyRocofEstimate first = f.Step(49.95, 0.01, 1.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Step(49.9, 0.01, 1e308));
        var g = new FrequencyRocofFilter();
        Assert.Equal(first, g.Step(49.95, 0.01, 1.0));
        Assert.Equal(g.Step(49.94, 0.01, 1.0), f.Step(49.94, 0.01, 1.0));   // the refused step left f where g is
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    public void Bug971_the_fdia_screen_refuses_a_bad_physical_law_tolerance(double tol)
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        EstimationResult est = new WlsStateEstimator().Estimate(model, WlsEstimatorTests.ExactFullSet(model, truth));
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => FdiaScreen.Screen(model, est, physicsTolMva: tol));
        Assert.Equal("physicsTolMva", ex.ParamName);
    }

    [Fact]
    public void Bug1027_an_undefined_phase_angle_mode_is_refused()
    {
        var ex = Assert.Throws<ArgumentException>(() => PhaseAngleFeed.ToMeasurements(IeeeCases.Case9(), Array.Empty<PhaseAngleObs>(),
            new PhaseAngleOptions { Mode = (PhaseAngleReference)99, TargetUtc = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc) }));
        Assert.Contains("Mode", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(double.NaN, 3.0, "suspectThreshold")]
    [InlineData(double.PositiveInfinity, 3.0, "suspectThreshold")]
    [InlineData(-1.0, 3.0, "suspectThreshold")]
    [InlineData(3.0, double.NaN, "testThreshold")]
    [InlineData(3.0, -1.0, "testThreshold")]
    public void Bug1326_hti_identification_refuses_bad_thresholds(double suspect, double test, string param)
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        MeasurementSet set = WlsEstimatorTests.ExactFullSet(model, truth);
        EstimationResult est = new WlsStateEstimator().Estimate(model, set, new EstimationOptions { DetectBadData = false });
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => HypothesisTestingBadData.Identify(model, set, est, suspect, test));
        Assert.Equal(param, ex.ParamName);
    }

    [Fact]
    public void Bug1396_a_recursive_filter_refuses_a_window_older_than_its_state()
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        var t0 = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        MeasurementSet At(DateTime t) => SyntheticMeasurements.Sample(model, truth, new SyntheticMeasurementOptions { NoiseScale = 0, TakenUtc = t });
        var ekf = new KalmanStateEstimator(model);
        ekf.Step(At(t0), 1.0);
        Assert.Throws<InvalidDataException>(() => ekf.Step(At(t0.AddSeconds(-1)), 1.0));
        DseEstimate same = ekf.Step(At(t0), 0.0);   // an equal stamp is accepted
        Assert.Equal(t0, same.StateTimeUtc);
        ekf.Step(At(t0.AddSeconds(1)), 1.0);
    }

    [Fact]
    public void Bug1462_noise_floor_analysis_refuses_bad_thresholds()
    {
        var none = Array.Empty<MeasurementResidual>();
        Assert.Throws<ArgumentOutOfRangeException>(() => NoiseFloorAnalysis.Characterise(none, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => NoiseFloorAnalysis.Characterise(none, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NoiseFloorAnalysis.Characterise(none, 0.25, 0));
        _ = NoiseFloorAnalysis.Characterise(none);
    }

    [Fact]
    public void Bug1463_synthetic_measurement_options_must_describe_a_valid_set()
    {
        GridModel model = IeeeCases.Case9();
        PowerFlowResult truth = new NewtonRaphsonPowerFlow().Solve(model);
        foreach (SyntheticMeasurementOptions bad in new[]
                 {
                     new SyntheticMeasurementOptions { VmSigmaPu = -0.004 },
                     new SyntheticMeasurementOptions { InjSigmaMw = double.NaN },
                     new SyntheticMeasurementOptions { FlowSigmaMw = 0.0 },
                     new SyntheticMeasurementOptions { NoiseScale = -1.0 },
                     new SyntheticMeasurementOptions { VmCoverage = 1.5 },
                     new SyntheticMeasurementOptions { FlowCoverage = double.NaN },
                 })
            Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticMeasurements.Sample(model, truth, bad));
        Assert.NotEmpty(SyntheticMeasurements.Sample(model, truth, new SyntheticMeasurementOptions { NoiseScale = 0, VmCoverage = 0 }).Measurements);
    }

    // ------------------------------------------------------------------------------------------------ harmonics

    [Fact]
    public void Bug537_a_present_but_malformed_when_is_a_rule_file_problem()
    {
        const string Head = "{\"schema\":\"gridsim-connection-rules/1\",\"id\":\"x\",\"rules\":[{\"id\":\"r1\",\"topic\":\"t\",\"quantity\":\"q\",\"comparison\":\"<=\"";
        foreach (string when in new[] { ",\"when\":{}", ",\"when\":\"x\"" })
        {
            var ex = Assert.Throws<FormatException>(() => ConnectionRuleSet.Parse(Head + when + "}]}"));
            Assert.Contains("rules[0]: when must be an array of conditions", ex.Message, StringComparison.Ordinal);
        }
        Assert.Single(ConnectionRuleSet.Parse(Head + ",\"when\":[]}]}").Rules);
        Assert.Single(ConnectionRuleSet.Parse(Head + "}]}").Rules);
    }

    [Fact]
    public void Bug659_674_harmonic_default_order_sets_are_read_only()
    {
        ReadOnlyView(HarmonicModelOptions.DefaultOrders);
        ReadOnlyView(ConverterHarmonicSources.StudyOrders);
        Assert.Same(ConverterHarmonicSources.StudyOrders, ConverterHarmonicSources.StudyOptions.Orders);
        Assert.Equal(Enumerable.Range(2, 49), ConverterHarmonicSources.StudyOrders);
    }

    [Fact]
    public void Bug1308_a_three_phase_source_copies_its_vectors_and_needs_three_finite_phases()
    {
        var a = new[] { new System.Numerics.Complex(0.5, 0), System.Numerics.Complex.Zero, System.Numerics.Complex.Zero };
        var src = new ThreePhaseHarmonicSource(1, "test", new Dictionary<int, System.Numerics.Complex[]> { [5] = a });
        a[0] = new System.Numerics.Complex(9, 9);
        Assert.Equal(0.5, src.InjectionAt(5)[0].Real);
        src.InjectionAt(5)[0] = new System.Numerics.Complex(7, 7);
        Assert.Equal(0.5, src.InjectionAt(5)[0].Real);
        Assert.Throws<ArgumentException>(() => new ThreePhaseHarmonicSource(1, "t", new Dictionary<int, System.Numerics.Complex[]> { [5] = new System.Numerics.Complex[2] }));
        Assert.Throws<ArgumentException>(() => new ThreePhaseHarmonicSource(1, "t", new Dictionary<int, System.Numerics.Complex[]> { [5] = new System.Numerics.Complex[4] }));
        Assert.Throws<ArgumentException>(() => new ThreePhaseHarmonicSource(1, "t", new Dictionary<int, System.Numerics.Complex[]>
            { [5] = new[] { new System.Numerics.Complex(double.NaN, 0), System.Numerics.Complex.Zero, System.Numerics.Complex.Zero } }));
    }

    [Fact]
    public void Bug1309_1310_k_factor_refuses_non_finite_currents_and_survives_a_huge_finite_one()
    {
        Assert.Throws<ArgumentException>(() => HarmonicIndices.KFactor(new HarmonicSource(1, "t", double.NaN, new[] { new HarmonicComponent(5, 20) })));
        Assert.Throws<ArgumentException>(() => HarmonicIndices.KFactor(new HarmonicSource(1, "t", 1.0, new[] { new HarmonicComponent(5, double.PositiveInfinity) })));
        // 1e200 % of a unit fundamental: the 5th dominates completely, so K is 25 (it used to be inf / inf = NaN).
        Assert.Equal(25.0, HarmonicIndices.KFactor(new HarmonicSource(1, "t", 1.0, new[] { new HarmonicComponent(5, 1e200) })));
        Assert.Equal(1.0, HarmonicIndices.KFactor(new HarmonicSource(1, "t", 1.0, Array.Empty<HarmonicComponent>())));
    }

    [Fact]
    public void Bug1314_an_undefined_filter_kind_is_refused()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => FilterDesign.Design(new FilterDesignRequest((FilterKind)99, 11.0, 2.0, 4.7)));
        Assert.Equal("req", ex.ParamName);
        Assert.Equal(FilterKind.CType, FilterDesign.Design(new FilterDesignRequest(FilterKind.CType, 11.0, 2.0, 4.7, 2.0)).Kind);
    }

    [Fact]
    public void Bug1315_an_undefined_g55_technology_is_refused()
    {
        var odd = new[] { new G55Equipment("x", (G55Technology)99, 10.0) };
        Assert.Throws<ArgumentException>(() => G55StagedAssessment.Stage1C(odd, 1.0));
        Assert.Throws<ArgumentException>(() => G55StagedAssessment.Stage2A(odd, 100.0));
        Assert.Equal(G55Outcome.Pass, G55StagedAssessment.Stage1C(new[] { new G55Equipment("x", G55Technology.ActiveFrontEnd, 10.0) }, 1.0).Outcome);
    }

    [Fact]
    public void Bug1459_power_sums_of_huge_finite_values_stay_finite()
    {
        Assert.Equal(1e200, P28Assessment.PltFromPst(new[] { 1e200 }));
        Assert.Equal(1e103, P28Assessment.Summation(new[] { 1e103 }, 3.0));
        Assert.Equal(1e103, G55Limits.AggregateWithExponent(new[] { 1e103 }, 3.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => G55Limits.AggregateWithExponent(new[] { 1.5e308, 1.5e308 }, 1.0));   // 3e308 is no double
        Assert.Equal(3.0, G55Limits.AggregateWithExponent(new[] { 1.0, 2.0 }, 1.0));   // ordinary sums unchanged
    }

    // ------------------------------------------------------------------------------------------------ synchrophasor

    private static readonly Doc15Frames.Pmu Pmu7 = new(7, "STN_A", new[] { Doc15Frames.Voltage });

    private static PmuConfig Pmu7Config() => C37118ConfigParser.Parse(Doc15Frames.Config(1_000_000, 1_700_000_000, Pmu7)).Pmus.Single();

    [Fact]
    public void Bug683_a_data_frame_followed_by_more_bytes_is_malformed()
    {
        PmuConfig pmu = Pmu7Config();
        byte[] data = Doc15Frames.Data(1_700_000_001, 0, new[] { (230_000f, 0f) });
        Assert.Equal(FrameDecodeStatus.Ok, C37118Decoder.DecodeData(data, 1_000_000, pmu).Status);
        byte[] longer = data.Concat(new byte[] { 0x00, 0x01 }).ToArray();
        Assert.Equal(FrameDecodeStatus.Malformed, C37118Decoder.DecodeData(longer, 1_000_000, pmu).Status);
        var cfg = new C37118ConfigFrame(1_000_000, 50, new[] { pmu });
        Assert.Equal(FrameDecodeStatus.Ok, C37118Decoder.DecodeData(data, cfg).Status);
        Assert.Equal(FrameDecodeStatus.Malformed, C37118Decoder.DecodeData(data.Concat(data).ToArray(), cfg).Status);
    }

    [Fact]
    public void Bug686_a_data_frame_of_protocol_version_0_is_malformed()
    {
        PmuConfig pmu = Pmu7Config();
        byte[] data = Doc15Frames.Data(1_700_000_001, 0, new[] { (230_000f, 0f) });
        data[1] = (byte)(data[1] & 0xF0);   // version nibble 0
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(data.Length - 2), C37118Crc.Compute(data.AsSpan(0, data.Length - 2)));
        Assert.Equal(FrameDecodeStatus.Malformed, C37118Decoder.DecodeData(data, 1_000_000, pmu).Status);
        Assert.Equal(FrameDecodeStatus.Malformed, C37118Decoder.DecodeData(data, new C37118ConfigFrame(1_000_000, 50, new[] { pmu })).Status);
    }

    [Fact]
    public void Bug689_699_a_config_frame_with_one_idcode_twice_is_refused_and_a_parsed_one_is_read_only()
    {
        var other = new Doc15Frames.Pmu(7, "STN_B", new[] { Doc15Frames.Voltage });
        Assert.Throws<C37118FrameException>(() => C37118ConfigParser.Parse(Doc15Frames.Config(1_000_000, 1_700_000_000, Pmu7, other)));
        C37118ConfigFrame two = C37118ConfigParser.Parse(Doc15Frames.Config(1_000_000, 1_700_000_000, Pmu7, other with { IdCode = 8 }));
        Assert.Equal(new[] { 7, 8 }, two.Pmus.Select(p => p.IdCode));
        ReadOnlyView(two.Pmus);
        ReadOnlyView(two.Pmus[0].PhasorUnits!);
    }

    [Fact]
    public void Bug1016_a_live_receive_has_a_capture_byte_limit()
    {
        var o = new C37118LiveOptions(1, TimeSpan.FromSeconds(1));
        Assert.Equal(InputFileLimits.DefaultMaxBytes, o.MaxCaptureBytes);
        o.Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => (o with { MaxCaptureBytes = 0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (o with { MaxCaptureBytes = long.MaxValue }).Validate());
    }

    private static readonly DateTime T0 = new(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static PmuSample Sample(int id, DateTime t) => new(id, t, new[] { new Phasor(id, 0) }, 50.0, 0.0);

    [Fact]
    public void Bug540_a_negative_wait_window_is_refused_and_zero_is_kept()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PhasorDataConcentrator(new[] { 1 }, TimeSpan.FromSeconds(-1)));
        var pdc = new PhasorDataConcentrator(new[] { 1 }, TimeSpan.Zero);
        Assert.True(pdc.Ingest(Sample(1, T0)));
        Assert.Single(pdc.Flush(T0));
    }

    [Fact]
    public void Bug1021_a_buffered_sample_keeps_the_phasors_it_was_given()
    {
        var pdc = new PhasorDataConcentrator(new[] { 1 }, TimeSpan.FromMilliseconds(40));
        PmuSample s = Sample(1, T0);
        pdc.Ingest(s);
        s.Phasors[0] = new Phasor(99, 99);
        PdcSuperframe f = Assert.Single(pdc.FlushAll());
        Assert.Equal(1.0, f.Samples[1].Phasors[0].Real);
    }

    [Fact]
    public void Bug1022_a_local_time_sample_is_aligned_on_its_utc_instant()
    {
        DateTime local = T0.ToLocalTime();
        var pdc = new PhasorDataConcentrator(new[] { 1, 2 }, TimeSpan.FromMilliseconds(40));
        pdc.Ingest(Sample(1, T0));
        pdc.Ingest(Sample(2, local));
        PdcSuperframe f = Assert.Single(pdc.FlushAll());
        Assert.Equal(T0, f.TimeUtc);
        Assert.Empty(f.Dropped);
    }

    [Fact]
    public void Bug1392_flush_all_drains_even_with_the_longest_wait_window()
    {
        var pdc = new PhasorDataConcentrator(new[] { 1 }, TimeSpan.MaxValue);
        pdc.Ingest(Sample(1, T0));
        Assert.Empty(pdc.Flush(T0.AddDays(1)));   // an ordinary flush still waits
        Assert.Single(pdc.FlushAll());
        Assert.Empty(pdc.FlushAll());
    }
}
