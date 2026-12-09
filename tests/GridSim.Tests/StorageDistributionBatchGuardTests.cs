using System.Numerics;
using GridSim.Core.Assets;
using GridSim.Core.Diagnostics;
using GridSim.Core.Distribution;
using GridSim.Core.Distribution.Meshed;
using GridSim.Core.Model;
using GridSim.Core.Storage;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, storage and distribution batch (2026-12-05): the guards and defensive copies of GridSim.Core.Storage and
/// GridSim.Core.Distribution. Each test names its tracker id. Every valid input is computed exactly as before; these cases
/// are malformed inputs that used to be accepted (or caller lists that could be changed after validation).
/// </summary>
public sealed class StorageDistributionBatchGuardTests
{
    private static readonly ChemistryParameters Lfp = BatteryChemistryLibrary.Lfp;

    private static PackModel SmallPack() => new(Lfp, 10, 1, 0.5);

    private static StorageSite Site(double ratedMw = 50) =>
        new("BESS", 1, ratedMw, PackModel.Sized(Lfp, 100e6, 1000, 0.5, ratedPowerW: 50e6), new IdlePolicy());

    // ------------------------------------------------------------------------------------------------ storage

    [Fact]
    public void Bug649_a_cell_refuses_a_nan_soc_and_an_impossible_temperature()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellModel(Lfp, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellModel(Lfp, 0.5, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellModel(Lfp, 0.5, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellModel(Lfp, 0.5, -300.0));
        Assert.Equal(1.0, new CellModel(Lfp, 1.5).Soc);   // an out-of-range number is still clamped, as before
    }

    [Fact]
    public void Bug1033_a_chemistry_with_a_zero_resistance_or_time_constant_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new CellModel(Lfp with { R0 = LookupTable.Constant(0.0) }, 0.5));
        Assert.Throws<ArgumentException>(() => new CellModel(Lfp with { R1 = 0.0 }, 0.5));
        Assert.Throws<ArgumentException>(() => new CellModel(Lfp with { R2 = -1e-3 }, 0.5));
        Assert.Throws<ArgumentException>(() => new CellModel(Lfp with { Tau1 = 0.0 }, 0.5));
        Assert.Throws<ArgumentException>(() => new PackModel(Lfp with { Tau2 = double.NaN }, 1, 1, 0.5));
        foreach (ChemistryParameters c in new[] { BatteryChemistryLibrary.Lfp, BatteryChemistryLibrary.Nmc, BatteryChemistryLibrary.LeadAcid, BatteryChemistryLibrary.VanadiumFlow })
            Assert.Equal(0.5, new CellModel(c, 0.5).Soc);
    }

    [Fact]
    public void Bug884_a_lookup_table_refuses_non_finite_points()
    {
        Assert.Throws<ArgumentException>(() => new LookupTable(new[] { 0.0, 1.0 }, new[] { 1.0, double.NaN }));
        Assert.Throws<ArgumentException>(() => new LookupTable(new[] { 0.0, 1.0 }, new[] { double.PositiveInfinity, 1.0 }));
        Assert.Throws<ArgumentException>(() => new LookupTable(new[] { double.NegativeInfinity, 1.0 }, new[] { 1.0, 2.0 }));
    }

    [Fact]
    public void Bug766_lookup_table_points_cannot_be_cast_back_and_changed()
    {
        var t = new LookupTable(new[] { 0.0, 1.0 }, new[] { 2.0, 4.0 });
        Assert.IsNotType<double[]>(t.X);
        Assert.IsNotType<double[]>(t.Y);
        Assert.Equal(new[] { 2.0, 4.0 }, t.Y);
        Assert.Equal(3.0, t[0.5]);
    }

    [Fact]
    public void Bug1028_a_pack_refuses_a_negative_or_non_finite_rating()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PackModel(Lfp, 1, 1, 0.5, ratedPowerW: -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PackModel(Lfp, 1, 1, 0.5, ratedPowerW: double.NaN));
        Assert.Equal(0.0, new PackModel(Lfp, 1, 1, 0.5, ratedPowerW: 0.0).RatedPowerW);
    }

    [Fact]
    public void Bug538_651_a_pack_step_refuses_a_non_finite_request_or_a_negative_step_before_any_change()
    {
        PackModel pack = SmallPack();
        double soc = pack.Soc, t = pack.TemperatureC;
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.Step(double.NaN, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.Step(1000.0, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.Step(1000.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.Step(1000.0, double.NaN));
        Assert.Equal(soc, pack.Soc);
        Assert.Equal(t, pack.TemperatureC);
        Assert.Equal(0.0, pack.Cell.CapacityFade);
        Assert.False(double.IsNaN(pack.Step(1000.0, 1.0).DcPowerW));
    }

    [Fact]
    public void Bug538_ageing_refuses_a_negative_or_non_finite_step()
    {
        var cell = new CellModel(Lfp, 0.5);
        var ageing = new AgeingModel(Lfp.Ageing);
        Assert.Throws<ArgumentOutOfRangeException>(() => ageing.Advance(cell, 0.0, -86400.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ageing.Advance(cell, double.NaN, 1.0));
        Assert.Equal(0.0, ageing.TotalFade);
        Assert.Equal(0.0, cell.CapacityFade);
    }

    [Fact]
    public void Bug1029_ageing_parameters_outside_their_domain_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new AgeingModel(new AgeingParameters(CyclesTo80Percent: 0)));
        Assert.Throws<ArgumentException>(() => new AgeingModel(new AgeingParameters(CyclesTo80Percent: -6000)));
        Assert.Throws<ArgumentException>(() => new AgeingModel(new AgeingParameters(CalendarFadePerSqrtDay: -0.001)));
        Assert.Throws<ArgumentException>(() => new AgeingModel(new AgeingParameters(DodExponent: double.NaN)));
        Assert.Throws<ArgumentException>(() => new PackModel(Lfp with { Ageing = new AgeingParameters(CyclesTo80Percent: 0) }, 1, 1, 0.5));
        _ = new AgeingModel(new AgeingParameters());
    }

    [Fact]
    public void Bug650_state_of_power_needs_a_positive_horizon_and_a_substep()
    {
        PackModel pack = SmallPack();
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.StateOfPower(10.0, substeps: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.StateOfPower(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pack.StateOfPower(double.NaN));
    }

    [Fact]
    public void Bug986_restoring_a_snapshot_without_ageing_restarts_the_cells_fade_from_zero()
    {
        PackModel pack = SmallPack();
        pack.Cell.CapacityFade = 0.1;
        PackModel snapshot = pack.Clone();                  // the look-ahead copy: no ageing, the cell's fade 0.1
        Assert.Null(snapshot.Ageing);
        pack.RestoreFrom(snapshot);
        Assert.NotNull(pack.Ageing);
        Assert.Equal(0.0, pack.Ageing!.TotalFade);
        Assert.Equal(0.0, pack.Cell.CapacityFade);
    }

    [Fact]
    public void Bug1032_the_schedule_lp_refuses_a_step_that_is_not_positive()
    {
        var env = new StorageEnvelope(1.0, 1.0, 0.0, 10.0, 5.0, 0.9, 0.9);
        double[] prices = { 10.0, 80.0, 20.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageLpScheduler.Solve(env, prices, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageLpScheduler.Solve(env, prices, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageLpScheduler.Solve(env, prices, double.NaN));
    }

    [Fact]
    public void Bug539_the_fleet_keeps_its_own_site_list()
    {
        var sites = new List<StorageSite> { Site() };
        var fleet = new StorageFleet(sites);
        sites.Add(Site());
        sites.Clear();
        Assert.Single(fleet.Sites);
        Assert.Single(fleet.Advance(0, 0.0, 1.0, 45.0, double.NaN));
    }

    [Fact]
    public void Bug1411_the_fleet_refuses_a_site_rating_that_is_negative_or_not_finite()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageFleet(new[] { Site(-1.0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageFleet(new[] { Site(double.NaN) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageFleet(new[] { Site(double.PositiveInfinity) }));
    }

    [Fact]
    public void Bug1026_1412_the_step_records_apply_reads_cannot_be_replaced_by_a_caller()
    {
        var fleet = new StorageFleet(new[] { Site() });
        IReadOnlyList<SiteStepRecord> records = fleet.Advance(0, 0.0, 1.0, 45.0, double.NaN);
        Assert.IsNotType<List<SiteStepRecord>>(records);
        Assert.IsNotType<List<SiteStepRecord>>(fleet.Last);
    }

    // ------------------------------------------------------------------------------------------------ distribution

    private static MultiPhaseModel TwoBus(IReadOnlyList<PhaseBus>? buses = null, IReadOnlyList<PhaseLoad>? loads = null) => new(
        buses ?? new[] { new PhaseBus(1, true, MultiPhaseModel.BalancedNominal()), new PhaseBus(2, false) },
        new[] { new PhaseBranch(1, 2, PhaseImpedance.Diagonal(new Complex(0.01, 0.05))) },
        loads ?? new[] { new PhaseLoad(2, new[] { new Complex(0.01, 0.005), new Complex(0.01, 0.005), new Complex(0.01, 0.005) }) });

    [Fact]
    public void Bug714_an_inverse_that_overflows_is_refused_not_returned_as_nan()
    {
        Assert.Throws<InvalidOperationException>(() => PhaseImpedance.Diagonal(new Complex(1e200, 0.0)).Invert());
        PhaseImpedance y = PhaseImpedance.Diagonal(new Complex(0.01, 0.05)).Invert();
        Assert.True(double.IsFinite(y[0, 0].Real) && double.IsFinite(y[0, 0].Imaginary));
    }

    [Fact]
    public void Bug1313_a_repeated_bus_id_is_refused()
    {
        var buses = new[] { new PhaseBus(1, true, MultiPhaseModel.BalancedNominal()), new PhaseBus(2, false), new PhaseBus(2, false) };
        Assert.Throws<ArgumentException>(() => TwoBus(buses));
    }

    [Fact]
    public void Bug920_a_load_with_an_undefined_model_or_connection_is_refused()
    {
        var s = new[] { new Complex(0.01, 0.0), new Complex(0.01, 0.0), new Complex(0.01, 0.0) };
        Assert.Throws<ArgumentException>(() => TwoBus(loads: new[] { new PhaseLoad(2, s, (PhaseLoadModel)99) }));
        Assert.Throws<ArgumentException>(() => TwoBus(loads: new[] { new PhaseLoad(2, s, PhaseLoadModel.ConstantPower, (PhaseLoadConnection)99) }));
    }

    [Fact]
    public void Bug713_the_model_keeps_its_own_element_lists()
    {
        var buses = new List<PhaseBus> { new(1, true, MultiPhaseModel.BalancedNominal()), new(2, false) };
        MultiPhaseModel m = TwoBus(buses);
        buses.Add(new PhaseBus(3, false));
        Assert.Equal(2, m.Buses.Count);
    }

    [Fact]
    public void Bug916_an_undefined_transformer_connection_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TransformerConnectionModel.TransformVoltage((TransformerConnection)99, MultiPhaseModel.BalancedNominal(), 1.0));
    }

    [Fact]
    public void Bug958_winding_currents_need_a_three_wire_set()
    {
        var ones = new[] { Complex.One, Complex.One, Complex.One };
        Assert.Throws<ArgumentException>(() => TransformerWindings.WyeDeltaWindingCurrents(ones));
        Assert.Throws<ArgumentException>(() => TransformerWindings.OpenDeltaWindingCurrents(ones));
        Assert.Throws<ArgumentException>(() => TransformerWindings.WyeDeltaWindingCurrents(new[] { new Complex(double.NaN, 0), Complex.One, -Complex.One }));
        var a = new Complex(0.83, -0.41);
        var b = new Complex(-0.57, -0.66);
        Assert.Equal(3, TransformerWindings.WyeDeltaWindingCurrents(new[] { a, b, -(a + b) }).Length);
    }

    [Fact]
    public void Bug918_a_non_finite_measured_value_is_refused_by_name()
    {
        MultiPhaseModel m = TwoBus();
        var nan = new ThreePhaseCurrent(1, 2, 0, new Complex(double.NaN, 0.0), 0.01);
        ArgumentException ex = Assert.Throws<ArgumentException>(() => BranchCurrentDsse.Estimate(m, new[] { nan }));
        Assert.Contains("measured value", ex.Message);
    }

    private static readonly AssetClassProvenance Prov = new(ProvenanceTag.CuratedPlaceholder, "[VERIFY] batch guard test");

    private static MultiPhaseFeeder LiftedFeeder() => MultiPhaseGridModelAdapter.FromGridModel(new GridModel
    {
        Name = "two-bus",
        BaseMva = 100.0,
        Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 11.0), new Bus(2, BusType.Pq, Pd: 1.0, Qd: 0.5, BaseKv: 11.0) },
        Generators = new[] { new Generator(Bus: 1, Pg: 0.0) },
        Branches = new[] { new Branch(1, 2, R: 0.01, X: 0.05) },
    }, "two-bus");

    [Fact]
    public void Bug712_provenance_for_an_element_the_feeder_does_not_have_is_refused()
    {
        MultiPhaseFeeder f = LiftedFeeder();
        Assert.False(string.IsNullOrEmpty(MultiPhaseV2Writer.ToJson(f, Prov)));
        MultiPhaseFeeder known = f with { Provenance = new Dist3phProvenance(Prov, new Dictionary<string, AssetClassProvenance> { ["bus:2"] = Prov }) };
        Assert.Contains("\"prov\"", MultiPhaseV2Writer.ToJson(known));
        MultiPhaseFeeder typo = f with { Provenance = new Dist3phProvenance(Prov, new Dictionary<string, AssetClassProvenance> { ["bus:99"] = Prov }) };
        Assert.Throws<ArgumentException>(() => MultiPhaseV2Writer.ToJson(typo));
    }

    [Fact]
    public void Bug1363_a_feeder_base_that_differs_from_its_models_is_refused()
    {
        MultiPhaseFeeder f = LiftedFeeder() with { BaseMva = 50.0 };
        Assert.Throws<InvalidDataException>(() => MultiPhaseV2Writer.ToJson(f, Prov));
    }

    // ------------------------------------------------------------------------------------------------ meshed frame

    private static readonly string[] Abc = ["a", "b", "c"];

    [Fact]
    public void Bug892_an_undefined_bank_connection_is_refused()
    {
        Assert.Throws<ArgumentException>(() =>
            TransformerBanks.Build(BankSpec.Split("T", "A", "B", (BankConnection)99, 11.0, 0.4, 100.0, 1.0, 5.0)));
    }

    [Fact]
    public void Bug1014_an_undefined_regulator_connection_is_refused()
    {
        Assert.Throws<ArgumentException>(() =>
            StepRegulators.Validate(new StepRegulator("X", "S", "L", (RegulatorConnection)99, Abc, [0, 0, 0])));
    }

    [Fact]
    public void Bug528_infinite_compensator_settings_are_refused()
    {
        var inf = new LdcSettings(double.PositiveInfinity, 2.0, 20.0, 600.0, 0.0, 0.0);
        var wideBand = new LdcSettings(120.0, double.PositiveInfinity, 20.0, 600.0, 0.0, 0.0);
        Assert.Throws<ArgumentException>(() => StepRegulators.Validate(new StepRegulator("X", "S", "L", RegulatorConnection.Wye, ["a"], [0], Ldc: [inf])));
        Assert.Throws<ArgumentException>(() => StepRegulators.Validate(new StepRegulator("X", "S", "L", RegulatorConnection.Wye, ["a"], [0], Ldc: [wideBand])));
        StepRegulators.Validate(new StepRegulator("X", "S", "L", RegulatorConnection.Wye, ["a"], [0], Ldc: [new LdcSettings(120.0, 2.0, 20.0, 600.0, 3.0, 9.0)]));
    }

    private static FrameNode[] Nodes() => [new FrameNode("S", Abc), new FrameNode("L", Abc)];

    private static FrameSource[] Sources() =>
        [new FrameSource("S", Abc, [new Complex(230.0, 0.0), new Complex(-115.0, -199.18584287042088), new Complex(-115.0, 199.18584287042088)])];

    [Fact]
    public void Bug1311_a_load_with_an_undefined_connection_is_refused()
    {
        var load = new FrameLoad("L1", "S", (FrameConnection)99, [new FrameLeg("a", null)], [new Complex(1000.0, 0.0)], 230.0,
            GridSim.Core.Distribution.Meshed.Zip.ConstantPower);
        Assert.Throws<ArgumentException>(() => new PhaseFrameModel("m", Nodes(), Sources(), Array.Empty<FrameBranch>(), [load]));
    }

    [Fact]
    public void Bug765_the_phase_frame_model_keeps_its_own_element_lists()
    {
        var s = new Complex(1000.0, 0.0);
        var loads = new List<FrameLoad> { FrameLoad.WyeEarthed("L1", "S", [s, s, s], 230.0) };
        var model = new PhaseFrameModel("m", Nodes(), Sources(), Array.Empty<FrameBranch>(), loads);
        loads.Add(FrameLoad.WyeEarthed("L2", "S", [s, s, s], 230.0));
        Assert.Single(model.Loads);
    }

    [Fact]
    public void Bug739_the_regulated_frame_keeps_its_own_regulators_and_taps()
    {
        int[] taps = [1, 1, 1];
        var regulators = new List<StepRegulator> { new("RG", "S", "L", RegulatorConnection.Wye, Abc, taps) };
        var frame = new RegulatedFrame("m", Nodes(), Sources(), Array.Empty<FrameBranch>(), regulators: regulators);
        taps[0] = 99;   // outside +/-MaxTap: would have reached Build unvalidated
        regulators.Add(new StepRegulator("RG2", "S", "L", RegulatorConnection.Wye, Abc, [0, 0, 0]));
        Assert.Single(frame.Regulators);
        Assert.Equal(1, frame.Regulators[0].Taps[0]);
    }

    [Fact]
    public void Bug767_a_primitive_matrix_at_extreme_scale_is_inverted()
    {
        Complex[,]? big = SmallComplexMatrix.Invert(new Complex[,] { { new Complex(1e200, 0.0) } }, 1);
        Assert.NotNull(big);
        Assert.Equal(1.0 / 1e200, big![0, 0].Real);
        Complex[,]? tiny = SmallComplexMatrix.Invert(new Complex[,] { { new Complex(1e-200, 0.0) } }, 1);
        Assert.NotNull(tiny);
        Assert.Equal(1.0 / 1e-200, tiny![0, 0].Real);
        Assert.Null(SmallComplexMatrix.Invert(new Complex[,] { { Complex.Zero } }, 1));
    }
}
