using System.Text;
using GridSim.Core.Assets;
using GridSim.Core.Diagnostics;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection;
using GridSim.Core.Protection.Devices;
using GridSim.Core.Protection.Placed;
using GridSim.Core.Protection.ShortCircuit;
using GridSim.Core.Protection.ShortCircuit.Dc;
using GridSim.Core.Protection.ShortCircuit.Iec61363;
using GridSim.Core.Protection.Workflow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, protection batch (2026-12-05): the guards and defensive copies of GridSim.Core.Protection. Each test
/// names its tracker id. Every valid input is computed exactly as before; these cases are malformed inputs that used to be
/// accepted (or caller lists that could be changed after validation).
/// </summary>
public sealed class ProtectionBatchGuardTests
{
    private const double Kv = 132.0;

    /// <summary>Gen (X''d 0.1) at bus 1; line 1-2 (branch 0); line 2-3 (branch 1).</summary>
    private static GridModel Radial(int lastBusId = 3) => new()
    {
        BaseMva = 100.0,
        Buses = new[] { new Bus(1, BusType.Slack, BaseKv: Kv), new Bus(2, BusType.Pq, BaseKv: Kv), new Bus(lastBusId, BusType.Pq, BaseKv: Kv) },
        Generators = new[] { new Generator(Bus: 1, Pg: 0.0, MBase: 100.0, SubtransientXdPu: 0.1) },
        Branches = new[] { new Branch(1, 2, R: 0.0, X: 0.1), new Branch(2, lastBusId, R: 0.0, X: 0.2) },
    };

    private static DeviceSet Parse(params string[] devices) => DeviceSet.Parse(Encoding.UTF8.GetBytes(
        $$"""{ "manifestVersion": "gridsim-devices/1", "devices": [ {{string.Join(",", devices)}} ] }"""));

    private const string Si = """{ "id": "R1", "type": "relay", "branch": { "index": 0, "from": 1, "to": 2, "end": "from" }, "shots": [ { "curve": "iec-si", "pickupA": 1, "timeDial": 0.1 } ] }""";
    private const string Zoned = """{ "id": "Z", "type": "relay", "function": "21", "branch": { "index": 0, "from": 1, "to": 2, "end": "from" }, "vt": { "primaryV": 132000, "secondaryV": 110 }, "shots": [ { "curve": "iec-si", "pickupA": 1 } ], "distance": { "characteristic": "mho", "zones": [ { "reachOhms": 5, "angleDeg": 90, "timeS": 0 } ] } }""";
    private const string Dir = """{ "id": "D", "type": "relay", "function": "67", "branch": { "index": 0, "from": 1, "to": 2, "end": "from" }, "vt": { "primaryV": 132000, "secondaryV": 110 }, "shots": [ { "curve": "iec-si", "pickupA": 1 } ], "directional": { "polarisation": "quadrature", "characteristicAngleDeg": 30 } }""";

    private static BoundDeviceSet Bind(DeviceSet set) => DeviceSetValidator.Bind(set, Radial(), new CurveLibrary());

    // ---- #567 tabulated curve points ----------------------------------------------------------------------------------

    [Fact]
    public void Bug567_a_tabulated_curve_keeps_its_own_read_only_copy_of_the_points()
    {
        var pts = new List<(double CurrentA, double TimeS)> { (100.0, 10.0), (1000.0, 0.1) };
        var src = new CurveSource("synthetic", "t", "p", "u", "l", "2026-12-05", null);
        var c = new TabulatedCurve("T", "test", CurveKind.Operate, src, pts);
        pts[1] = (double.NaN, -1.0);
        pts.Add((5.0, 99.0));
        Assert.Equal(2, c.Points.Count);
        Assert.Equal((1000.0, 0.1), c.Points[1]);
        Assert.False(c.Points is List<(double, double)>);
        Assert.False(c.Points is (double, double)[]);
    }

    // ---- #715 device set snapshot -------------------------------------------------------------------------------------

    [Fact]
    public void Bug715_a_bound_device_set_does_not_follow_changes_to_the_callers_lists()
    {
        PlacedDevice relay = Parse(Si).Devices[0];
        var shots = new List<ShotSetting>(relay.Shots);
        var devices = new List<PlacedDevice> { relay with { Shots = shots } };
        BoundDeviceSet b = Bind(new DeviceSet(devices));
        Assert.Single(b.Devices);

        devices[0] = relay with { Location = relay.Location with { BranchIndex = 99 } };
        devices.Add(relay with { Id = "R2" });
        shots[0] = shots[0] with { PickupA = double.NaN };

        Assert.Single(b.Devices);
        Assert.Equal(0, b.Devices[0].Location.BranchIndex);
        Assert.Equal(1.0, b.Devices[0].Shots[0].PickupA);
        Assert.False(b.Devices is List<PlacedDevice>);
        Assert.False(b.Devices is PlacedDevice[]);
        Assert.False(b.Devices[0].Shots is List<ShotSetting>);
        Assert.False(b.Devices[0].Shots is ShotSetting[]);
    }

    [Fact]
    public void Bug715_distance_zones_are_copied_before_binding()
    {
        PlacedDevice z = Parse(Zoned).Devices[0];
        var zones = new List<DistanceZone>(z.Distance!.Zones);
        BoundDeviceSet b = Bind(new DeviceSet(new[] { z with { Distance = z.Distance with { Zones = zones } } }));
        zones[0] = zones[0] with { ReachOhms = -1.0 };
        Assert.Equal(5.0, b.Devices[0].Distance!.Zones[0].ReachOhms);
        Assert.False(b.Devices[0].Distance!.Zones is List<DistanceZone>);
    }

    // ---- #718 #719 #733 read-only registries --------------------------------------------------------------------------

    [Fact]
    public void Bug718_the_relay_registry_cannot_be_cast_back_to_its_array()
    {
        Assert.False(ProtectionRegistry.All is IProtectionRelay[]);
        Assert.Equal(14, ProtectionRegistry.All.Count);
    }

    [Fact]
    public void Bug719_the_unit_protection_key_and_preset_tables_cannot_be_cast_back_to_arrays()
    {
        Assert.False(UnitProtectionSet.SettingKeys is string[]);
        Assert.False(UnitProtectionSet.SettingKeys is List<string>);
        Assert.False(UnitProtectionSet.RocofPresetNames is string[]);
        Assert.False(UnitProtectionSet.InterfacePresetNames is string[]);
        Assert.Contains("uv1Pu", UnitProtectionSet.SettingKeys);
        Assert.Equal(new[] { "legacy", "legacy-high-impedance", "modern" }, UnitProtectionSet.RocofPresetNames);
    }

    [Fact]
    public void Bug733_resolved_unit_protection_is_read_only_at_both_levels()
    {
        var prov = new AssetClassProvenance(ProvenanceTag.Recorded, "schedule");
        var layer = new UnitProtectionLayer(
            new Dictionary<string, double>(StringComparer.Ordinal) { ["uv1Pu"] = 0.8, ["uv1DelayS"] = 2.5 },
            new Dictionary<string, AssetClassProvenance>(StringComparer.Ordinal) { ["uv1Pu"] = prov, ["uv1DelayS"] = prov });
        var set = new UnitProtectionSet(Array.Empty<UnitProtectionClass>(), new[] { new UnitProtectionAssignment("G1", null, layer) });
        Assert.False(set.Resolved is List<ResolvedUnitProtection>);
        Assert.False(set.Units is List<UnitProtectionAssignment>);
        Assert.False(set.Classes is List<UnitProtectionClass>);
        ResolvedUnitProtection r = Assert.Single(set.Resolved);
        Assert.False(r.Stages is List<UnitRelayStage>);
        Assert.Equal(new[] { "27-1" }, r.Stages.Select(s => s.Device));
    }

    // ---- #731 split-bus ID overflow -----------------------------------------------------------------------------------

    [Fact]
    public void Bug731_a_fault_along_a_line_is_refused_when_no_bus_id_is_left()
    {
        GridModel m = Radial(int.MaxValue);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => FaultAlongLine.Build(m, 1, 0.5));
        Assert.Contains("no bus ID is left", ex.Message, StringComparison.Ordinal);
        // The ends of the line need no new bus and still work.
        Assert.Equal(int.MaxValue, FaultAlongLine.Build(m, 1, 1.0).FaultBusId);
        // An ordinary model still takes max + 1.
        Assert.Equal(4, FaultAlongLine.Build(Radial(), 1, 0.5).FaultBusId);
    }

    // ---- #838 #840 assessment guards ----------------------------------------------------------------------------------

    private static GridModel Loaded() => new()
    {
        BaseMva = 100,
        Name = "site-relay",
        Buses = new[] { new Bus(1, BusType.Slack, Vm: 1.0, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 128, Qd: 30, BaseKv: 132) },
        Generators = new[] { new Generator(1, 0, Vg: 1.0, Qmin: -300, Qmax: 300) },
        Branches = new[] { new Branch(1, 2, 0.005, 0.03, 0.0, RateAMva: 100, Name: "CRITICAL") },
    };

    [Fact]
    public void Bug838_a_per_asset_override_that_names_no_branch_is_refused()
    {
        GridModel m = Loaded();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(r.Converged);
        var typo = new ProtectionSettings { PerAsset = new Dictionary<string, ProtectionSettings> { ["CRITICL"] = new ProtectionSettings { ThermalPickupFraction = 1.5 } } };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => ProtectionAssessment.Assess(m, r, typo));
        Assert.Contains("'CRITICL' names no branch", ex.Message, StringComparison.Ordinal);
        // The right name is used, as before.
        var ok = new ProtectionSettings { PerAsset = new Dictionary<string, ProtectionSettings> { ["CRITICAL"] = new ProtectionSettings { ThermalPickupFraction = 1.5 } } };
        Assert.DoesNotContain(ProtectionAssessment.Assess(m, r, ok).Operating, v => v.Device == "49");
        // A map with its own comparer resolves by that comparer.
        var ci = new ProtectionSettings { PerAsset = new Dictionary<string, ProtectionSettings>(StringComparer.OrdinalIgnoreCase) { ["critical"] = new ProtectionSettings { ThermalPickupFraction = 1.5 } } };
        Assert.DoesNotContain(ProtectionAssessment.Assess(m, r, ci).Operating, v => v.Device == "49");
    }

    [Theory]
    [InlineData(double.NaN, 49.0, 50.0)]
    [InlineData(0.5, double.NaN, 50.0)]
    [InlineData(0.5, 49.0, double.PositiveInfinity)]
    public void Bug840_assess_refuses_a_non_finite_trajectory(double rocof, double min, double max)
    {
        GridModel m = Loaded();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.Throws<ArgumentException>(() => ProtectionAssessment.Assess(m, r, null, new ProtectionTrajectory(rocof, min, max)));
    }

    // ---- #850 #1019 undefined enums -----------------------------------------------------------------------------------

    [Fact]
    public void Bug850_an_undefined_device_type_is_refused_at_bind()
    {
        PlacedDevice d = Parse(Si).Devices[0] with { Type = (DeviceType)99 };
        DeviceSetException ex = Assert.Throws<DeviceSetException>(() => Bind(new DeviceSet(new[] { d })));
        Assert.Contains("device type 99", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1019_undefined_distance_and_directional_enums_are_refused_at_bind()
    {
        PlacedDevice z = Parse(Zoned).Devices[0];
        Assert.Contains("characteristic 7", Assert.Throws<DeviceSetException>(() =>
            Bind(new DeviceSet(new[] { z with { Distance = z.Distance! with { Characteristic = (DistanceCharacteristic)7 } } }))).Message, StringComparison.Ordinal);
        Assert.Contains("loops 7", Assert.Throws<DeviceSetException>(() =>
            Bind(new DeviceSet(new[] { z with { Distance = z.Distance! with { Loops = (DistanceLoops)7 } } }))).Message, StringComparison.Ordinal);
        PlacedDevice d = Parse(Dir).Devices[0];
        Assert.Contains("polarisation 7", Assert.Throws<DeviceSetException>(() =>
            Bind(new DeviceSet(new[] { d with { Directional = d.Directional! with { Polarisation = (Polarisation)7 } } }))).Message, StringComparison.Ordinal);
        // The defined values still bind.
        Assert.Equal(2, Bind(Parse(Zoned, Dir)).Devices.Count);
    }

    // ---- #1004 #1017 breaker ratings ----------------------------------------------------------------------------------

    private static Iec60909.Duty Duty() => Iec60909.FromThevenin(1.1, Kv, theveninRPu: 0.02, theveninXPu: 0.20, 100.0, f0Hz: 50.0, faultDurationSeconds: 2.0);

    [Theory]
    [InlineData(double.PositiveInfinity, 100.0, 40.0, 40.0, 1.0)]
    [InlineData(145.0, double.PositiveInfinity, 40.0, 40.0, 1.0)]
    [InlineData(145.0, 100.0, double.PositiveInfinity, 40.0, 1.0)]
    [InlineData(145.0, 100.0, 40.0, double.PositiveInfinity, 1.0)]
    [InlineData(145.0, 100.0, 40.0, 40.0, 0.0)]
    [InlineData(145.0, 100.0, 40.0, 40.0, double.NaN)]
    [InlineData(145.0, 100.0, 40.0, 40.0, -0.5)]
    [InlineData(145.0, 0.0, 40.0, 40.0, 1.0)]
    public void Bug1004_1017_a_non_finite_or_non_positive_rating_is_refused(double kv, double making, double breaking, double ith, double seconds)
    {
        var rating = new Iec60909.BreakerRating(kv, making, breaking, ith, seconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => Iec60909.CheckBreaker(Duty(), rating, 132.0));
        PlacedDevice cb = Parse("""{ "id": "CB", "type": "breaker", "branch": { "index": 0, "from": 1, "to": 2, "end": "from" }, "rating": { "ratedVoltageKv": 145, "makingPeakKa": 100, "breakingSymKa": 40, "shortTimeWithstandKa": 40, "shortTimeSeconds": 1 } }""").Devices[0];
        Assert.Throws<DeviceSetException>(() => Bind(new DeviceSet(new[] { cb with { Rating = rating } })));
        Assert.Single(Bind(new DeviceSet(new[] { cb })).Devices);   // the valid rating binds
    }

    [Fact]
    public void Bug1004_a_valid_rating_is_still_referred_to_the_fault_duration()
    {
        // 20 kA over 0.5 s referred to a 2 s fault is 10 kA (equal energy): the thermal margin is 10 - Ith.
        Iec60909.Duty d = Duty();
        Iec60909.BreakerAdequacy a = Iec60909.CheckBreaker(d, new Iec60909.BreakerRating(145.0, 1e9, 1e9, 20.0, 0.5), 132.0);
        Assert.Equal(20.0 * Math.Sqrt(0.5 / 2.0) - d.ThermalIthKa, a.ThermalMarginKa, 12);
    }

    // ---- #1006 #1329 #1328 objective and interval ---------------------------------------------------------------------

    [Fact]
    public void Bug1006_1329_an_undefined_objective_is_refused()
    {
        var bad = (ShortCircuitObjective)7;
        Assert.Throws<ArgumentOutOfRangeException>(() => Iec60909.VoltageFactor(132.0, bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => Iec60909.ThreePhase(Radial(), 2, bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => FaultAlongLine.Currents(Radial(), 2, bad));
        BoundDeviceSet b = Bind(Parse(Si));
        Assert.Throws<ArgumentOutOfRangeException>(() => ShortCircuitTrace.Run(b, FaultSpec.AtBus(2), bad, 0.4));
        Assert.Equal(1.10, Iec60909.VoltageFactor(132.0, ShortCircuitObjective.Maximum));
        Assert.Equal(1.00, Iec60909.VoltageFactor(132.0, ShortCircuitObjective.Minimum));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Bug1328_the_trace_refuses_a_negative_or_non_finite_interval(double cti)
    {
        BoundDeviceSet b = Bind(Parse(Si));
        Assert.Throws<ArgumentOutOfRangeException>(() => ShortCircuitTrace.Run(b, FaultSpec.AtBus(2), ShortCircuitObjective.Maximum, cti));
        Assert.Null(ShortCircuitTrace.Run(b, FaultSpec.AtBus(2), ShortCircuitObjective.Maximum, 0.0).NotEvaluated);
    }

    // ---- #1341 #1342 IEC 61660 ----------------------------------------------------------------------------------------

    private static DcNetwork Battery() => DcNetwork.Parse(
        """{"schema":"gridsim-dc-network/1","branches":[],"sources":[{"name":"B","kind":"battery","node":"1","eV":24,"rOhm":0.1,"lH":0.01}],"fault":{"node":"1","rOhm":0}}""");

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    public void Bug1341_a_non_finite_or_negative_making_limit_fails_the_study(double making)
    {
        DcResult r = Iec61660.Compute(Battery(), new DcOptions(new[] { 0.01 }, 1e-4, 0.2, BreakerMakingA: making));
        Assert.Equal(DcStatus.Failed, r.Status);
        Assert.Contains(r.Reasons, s => s.Contains("making current", StringComparison.Ordinal));
        Assert.Equal(DcStatus.Ok, Iec61660.Compute(Battery(), new DcOptions(new[] { 0.01 }, 1e-4, 0.2, BreakerMakingA: 1000.0)).Status);
    }

    [Fact]
    public void Bug1342_an_overflowing_step_count_is_refused_before_conversion()
    {
        DcResult r = Iec61660.Compute(Battery(), new DcOptions(new[] { 0.01 }, 1e-300, 1e300));
        Assert.Equal(DcStatus.Incomplete, r.Status);
        Assert.Contains(r.Reasons, s => s.Contains("steps are needed", StringComparison.Ordinal));
    }

    // ---- #1384 IEC 61363 peak -----------------------------------------------------------------------------------------

    [Fact]
    public void Bug1384_a_non_finite_waveform_sample_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Iec61363Waveform.Peak(_ => double.NaN, 50.0, 0.02));
        Assert.Throws<ArgumentException>(() => Iec61363Waveform.Peak(t => t > 0.01 ? double.PositiveInfinity : 1.0, 50.0, 0.02));
        (double peak, _) = Iec61363Waveform.Peak(_ => 1.0, 50.0, 0.02);
        Assert.Equal(1.0, peak);
    }

    // ---- #1408 #1410 sequence of events -------------------------------------------------------------------------------

    private static CascadeResult OneTrip() => new(
        new[] { new CascadeStep(1, "51", "Time overcurrent", "L12", From: 1, To: 2, TripTimeS: 2.4, Reason: "r", ResolveConverged: true, OverloadedBranchesAfter: 0) },
        FinalConverged: true, StopReason: "settled");

    [Fact]
    public void Bug1408_a_nan_timed_alarm_is_refused_at_the_cross_reference()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            SequenceOfEvents.CrossReference(OneTrip(), new[] { new AlarmEvent(double.NaN, "51", 1, 2) }));
        Assert.Contains("not a finite number", ex.Message, StringComparison.Ordinal);
        Assert.True(SequenceOfEvents.CrossReference(OneTrip(), new[] { new AlarmEvent(2.4, "51", 1, 2) }).FullyConsistent);
    }

    [Fact]
    public void Bug1410_an_alarm_log_over_the_input_limit_is_refused()
    {
        string dir = TestTemp.Under("gridsim-1410-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "alarms.csv");
            File.WriteAllText(path, AlarmLogCsv.Header + "\n2.4,51,1,2,trip\n");
            Assert.Single(AlarmLogCsv.Load(path));
            using (InputFileLimits.Scope(16))
                Assert.ThrowsAny<IOException>(() => AlarmLogCsv.Load(path));
            Assert.Throws<FileNotFoundException>(() => AlarmLogCsv.Load(Path.Combine(dir, "missing.csv")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- #1447 87T direct evaluation ----------------------------------------------------------------------------------

    [Fact]
    public void Bug1447_an_unsupported_vector_group_is_not_evaluated_on_the_direct_api()
    {
        var m = new GridModel
        {
            BaseMva = 100.0,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132.0), new Bus(2, BusType.Pq, BaseKv: 132.0), new Bus(3, BusType.Pq, BaseKv: 33.0) },
            Generators = new[] { new Generator(Bus: 1, Pg: 0.0, MBase: 100.0, SubtransientXdPu: 0.1) },
            Branches = new[]
            {
                new Branch(1, 2, R: 0.01, X: 0.1, X0: 0.3),
                new Branch(2, 3, R: 0.0, X: 0.2, PhaseShiftDeg: 30.0, IsTransformer: true, FromWinding: WindingConnection.WyeGrounded, ToWinding: WindingConnection.Delta),
            },
        };
        var d = new PlacedDevice("T", DeviceType.Relay, "87", new DeviceLocation(1, 2, 3, "from"), 1.0, 1.0, 0.0, 0.0,
            Array.Empty<ShotSetting>(), null, Array.Empty<double>(), null, null)
        {
            TransformerDifferential = new TransformerDifferentialSetting("Xy7", 60.0, 0.2, 0.3, 2.0, 0.8),
        };
        FaultPhasors f = FaultPhasors.Build(m, FaultSpec.AtBus(3), FaultType.ThreePhase);
        Assert.Null(f.NotEvaluated);
        Assert.Null(TransformerDifferential.Evaluate(f, d, out string? why));
        Assert.Contains("vector group 'Xy7' is not supported", why!, StringComparison.Ordinal);
        // A supported group evaluates as before.
        PlacedDevice ok = d with { TransformerDifferential = d.TransformerDifferential! with { VectorGroup = "YNd1" } };
        Assert.NotNull(TransformerDifferential.Evaluate(f, ok, out string? none));
        Assert.Null(none);
    }
}
