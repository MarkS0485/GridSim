using GridSim.Core.Api;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dispatch;
using GridSim.Core.Dynamics;
using GridSim.Core.Events;
using GridSim.Core.Fleet;
using GridSim.Core.Frequency;
using GridSim.Core.Interpose;
using GridSim.Core.Interpose.Protocols;
using GridSim.Core.IO;
using GridSim.Core.Journal;
using GridSim.Core.Lines;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.Physics;
using GridSim.Core.Physics.Experimental;
using GridSim.Core.PowerFlow;
using GridSim.Core.Replay;
using GridSim.Core.Scenarios;
using GridSim.Drivers;
using GridSim.Gda;
using GridSim.Gda.Csv;
using GridSim.Gda.Geo;
using GridSim.Gda.Ltds;
using GridSim.Gda.Neso;
using GridSim.Gpu;
using ILGPU.Runtime.CPU;
using Xunit;
using Complex = System.Numerics.Complex;
using CoreFleetUnit = GridSim.Core.Fleet.FleetUnit;
using GdaFleetUnit = GridSim.Gda.Neso.FleetUnit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 12c (2026-12-06): the second half of GridSim.Gda, GridSim.Drivers, GridSim.Gpu and the smaller Core
/// areas (Numerics, Journal, Api, Interpose, Physics, Lines, Events, Dispatch, Frequency, Scenarios, Fleet). Each test names
/// its tracker id. Valid inputs give what they gave; these are the inputs that used to be cut, wrapped, run as something
/// else or published non-finite, and the shared lists that could be cast back and changed.
/// </summary>
public sealed class RegressionBatch12cGuardTests
{
    private static readonly DateTime T0 = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // ------------------------------------------------------------------------------------------------ Numerics

    [Fact]
    public void Bug1035_a_dense_complex_right_hand_side_of_the_wrong_length_is_refused_not_cut()
    {
        var m = new Complex[2, 2] { { 2, 0 }, { 0, 2 } };
        Assert.Throws<ArgumentException>(() => DenseComplexLuSolver.SolveDense(m, new Complex[3], 2));
        Assert.Throws<ArgumentException>(() => DenseComplexLuSolver.SolveDenseOrNull(m, new Complex[1], 2));
        DenseComplexLu lu = DenseComplexLuSolver.FactorDense(m, 2);
        Assert.Throws<ArgumentException>(() => lu.Solve(new Complex[3]));
        // The right length solves as before.
        Assert.Equal(new Complex(0.5, 0), DenseComplexLuSolver.SolveDense(m, new[] { Complex.One, Complex.One }, 2)[0]);
        Assert.Equal(new Complex(0.5, 0), lu.Solve(new[] { Complex.One, Complex.One })[1]);
    }

    // ------------------------------------------------------------------------------------------------ Gda

    [Fact]
    public void Bug1047_text_after_a_closing_quote_is_refused_not_joined()
    {
        using (CsvTable bad = CsvTable.Create(new StringReader("a,b\n\"1\"2,3\n")))
            Assert.Throws<InvalidDataException>(() => bad.Rows().ToList());
        // Spaces after the closing quote stay allowed (the cell is trimmed), as before.
        using CsvTable ok = CsvTable.Create(new StringReader("a,b\n\"1\" ,3\n"));
        CsvRow row = Assert.Single(ok.Rows());
        Assert.Equal("1", row["a"]);
        Assert.Equal("3", row["b"]);
    }

    [Fact]
    public void Bug1419_csv_headers_are_a_read_only_view()
    {
        using CsvTable t = CsvTable.Create(new StringReader("a,b\n1,2\n"));
        Assert.Equal(new[] { "a", "b" }, t.Headers);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)t.Headers).Add("c"));
    }

    [Fact]
    public void Bug1321_a_national_fleet_keeps_its_own_units_and_categories()
    {
        var list = new List<GdaFleetUnit> { new("a", "s", "ccgt", 100, 5) };
        var fleet = new NationalFleet(list);
        list.Add(new GdaFleetUnit("b", "s", "ccgt", 200, 5));
        Assert.Single(fleet.Units);
        Assert.Equal(100.0, fleet.TotalCapacityMw);
        Assert.Throws<NotSupportedException>(() => ((IList<FleetCategory>)fleet.Categories).Clear());
    }

    [Fact]
    public void Bug1322_phase_angle_samples_are_a_read_only_view_in_time_order()
    {
        var s = new PhaseAngleInferedSeries(new[]
        {
            new PhaseAngleSample(T0.AddSeconds(1), 1.0, 50.0, 0.0),
            new PhaseAngleSample(T0, 0.0, 50.0, 0.0),
        });
        Assert.Equal(T0, s.Samples[0].Utc);
        Assert.Throws<NotSupportedException>(() => ((IList<PhaseAngleSample>)s.Samples).Clear());
        Assert.Equal(1.0, s.At(T0.AddSeconds(1)).PhaseDeg);
    }

    [Fact]
    public void Bug1368_a_non_finite_coordinate_in_a_callers_map_is_refused()
    {
        var map = new Dictionary<string, (double Lon, double Lat)> { ["X"] = (double.NaN, 52.0) };
        Assert.Throws<ArgumentException>(() => GeoLocator.Apply(IeeeCases.Case9(), map));
    }

    [Fact]
    public void Bug1417_an_undefined_impedance_convention_is_refused_before_conversion()
    {
        var ds = new LtdsDataset("t", (ImpedanceConvention)7, Array.Empty<LtdsNode>(), Array.Empty<LtdsCircuit>(),
            Array.Empty<LtdsTransformer2>(), Array.Empty<LtdsTransformer3>(), Array.Empty<LtdsDemand>(), Array.Empty<LtdsGeneration>());
        Assert.Throws<ArgumentOutOfRangeException>(() => GdaModelBuilder.Build(ds));
    }

    // ------------------------------------------------------------------------------------------------ Scenarios

    private static GridEvent Event() => new(
        "t", "t", T0, 155_000, 32_000,
        new List<PowerStep> { new(1.0, -1000, "loss", ProvenanceTag.Synthetic) },
        new List<RecordedAction>(),
        new RecordedOutcome(-0.1, 49.5, 49.8, 0, null, ProvenanceTag.Synthetic),
        ProvenanceTag.Synthetic);

    [Fact]
    public void Bug1055_an_empty_sweep_axis_is_refused_not_returned_as_an_empty_success()
    {
        var spec = new ScenarioSpec(Event(), new SweepAxes(Array.Empty<double>(), new[] { DeviceConfig.None }, new[] { Corner.Nominal }),
            new DynamicsConfig(), ReplayTolerance.Default);
        Assert.Throws<ArgumentException>(() => ScenarioEngine.Run(spec));
        Assert.Throws<ArgumentException>(() => ScenarioEngine.Run(spec with { Axes = new SweepAxes(new[] { 100.0 }, Array.Empty<DeviceConfig>(), new[] { Corner.Nominal }) }));

        var h0 = new H0StudySpec(Event(), null!, new[] { 1.0 }, new[] { 0.0 }, Array.Empty<Corner>(), "gfm", "gfl", new DynamicsConfig(), ReplayTolerance.Default);
        Assert.Throws<ArgumentException>(() => H0StudyEngine.Run(h0));
    }

    // ------------------------------------------------------------------------------------------------ Physics

    [Fact]
    public void Bug1271_a_bus_the_wave_cannot_reach_gets_no_wave()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pq), new Bus(3, BusType.Pq) },
            Generators = Array.Empty<Generator>(),
            Branches = new[] { new Branch(1, 2, 0.01, 0.05) },
        };
        WaveField.WaveFieldResult r = WaveField.ComputeFromModes(m, null!, null, sourceBusId: 1);
        Assert.Equal(1.0, r.Nodes[0].Amplitude);
        Assert.True(r.Nodes[1].Amplitude > 0.0 && r.Nodes[1].Amplitude < 1.0);
        Assert.Equal(0.0, r.Nodes[2].Amplitude);   // island: it used to be drawn at the source, at full strength
        Assert.Equal(0.0, r.Nodes[2].PhaseRad);
    }

    [Fact]
    public void Bug1272_an_empty_small_signal_model_is_not_applicable_overall()
    {
        var states = Array.Empty<GridSim.Core.Dynamics.SmallSignal.StateLabel>();
        var empty = new GridSim.Core.Dynamics.SmallSignal.SmallSignalModel(new double[0, 0], states, 50.0, Array.Empty<int>(), new double[0, 0], false);
        Assert.Equal(LawStatus.NotApplicable, SmallSignalConsistency.Evaluate(empty).Status);
    }

    // ------------------------------------------------------------------------------------------------ Dispatch

    [Fact]
    public void Bug1286_a_non_finite_or_negative_loss_allowance_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentOutOfRangeException>(() => Dispatcher.BalanceDetailed(m, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dispatcher.BalanceDetailed(m, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dispatcher.Balance(m, -0.1));
        Assert.True(double.IsFinite(Dispatcher.BalanceDetailed(m, 0.02).SlackTargetMw));
    }

    [Fact]
    public void Bug1378_demand_totals_that_overflow_are_refused_not_written_as_an_infinite_setpoint()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, Pd: 1e308), new Bus(2, BusType.Pq, Pd: 1e308) },
            Generators = new[] { new Generator(1, Pg: 0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.05) },
        };
        Assert.Throws<InvalidDataException>(() => Dispatcher.BalanceDetailed(m, 0.0));
    }

    // ------------------------------------------------------------------------------------------------ Interpose

    [Fact]
    public void Bug1300_an_empty_native_address_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => RtuPointMap.ValidateUniqueAddresses(new[]
        {
            new RtuPointBinding { Address = "IOA:1001" },
            new RtuPointBinding { Address = "  " },
        }, "in-memory"));
    }

    [Fact]
    public void Bug1304_the_second_response_of_an_ambiguous_modbus_id_is_refused_too()
    {
        var p = new ModbusProtocol();
        p.Decode(ModbusTestFrames.ReadRequest(9, 1, 3, 100, 2), QualityFold.Default);
        p.Decode(ModbusTestFrames.ReadRequest(9, 1, 3, 200, 2), QualityFold.Default);   // same id, other block: ambiguous
        Assert.Throws<InvalidDataException>(() => p.Decode(ModbusTestFrames.ReadResponse(9, 1, 3, 1, 2), QualityFold.Default));
        // The other request's response: it used to be mapped by position (MB:U1:3:0 and :1).
        Assert.Throws<InvalidDataException>(() => p.Decode(ModbusTestFrames.ReadResponse(9, 1, 3, 3, 4), QualityFold.Default));
        // A new request under the id is a new transaction and pairs normally.
        p.Decode(ModbusTestFrames.ReadRequest(9, 1, 3, 300, 1), QualityFold.Default);
        Assert.Equal("MB:U1:3:@300", p.Decode(ModbusTestFrames.ReadResponse(9, 1, 3, 7), QualityFold.Default).Single().Address);
    }

    // ------------------------------------------------------------------------------------------------ Api

    [Fact]
    public void Bug1305_a_load_flow_view_refuses_another_models_result()
    {
        GridModel m9 = IeeeCases.Case9();
        PowerFlowResult r9 = new NewtonRaphsonPowerFlow().Solve(m9);
        Assert.True(r9.Converged);
        Assert.Same(r9.LineFlows[3], new LoadFlowView(m9, r9).Branch(3));
        Assert.Throws<ArgumentException>(() => new LoadFlowView(IeeeCases.Case14(), r9));
    }

    [Fact]
    public void Bug1425_an_undefined_element_kind_is_refused_not_listed_as_shunts()
    {
        var editor = new CaseEditor(IeeeCases.Case9());
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.Elements((ElementKind)99));
        _ = editor.Elements(ElementKind.Shunt);
    }

    // ------------------------------------------------------------------------------------------------ Journal

    [WindowsFact("a file held open with FileShare.None blocks its reads on Windows only")]
    public void Bug1318_1319_an_unreadable_snapshot_object_is_not_kept_and_its_read_is_a_refusal()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12c-snap-");
        string objects = dir.File("objects");
        byte[] bytes = "whole object"u8.ToArray();
        string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        string path = JournalSnapshot.ObjectPath(objects, sha);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal("busy", JournalSnapshot.Put(objects, sha, bytes));   // it used to be reported kept
            Assert.Null(JournalSnapshot.Get(objects, sha, out string? why));   // it used to throw
            Assert.StartsWith("snapshot object unreadable", why, StringComparison.Ordinal);
        }
        Assert.Null(JournalSnapshot.Put(objects, sha, bytes));
        Assert.Equal(bytes, JournalSnapshot.Get(objects, sha, out _));
    }

    // ------------------------------------------------------------------------------------------------ Events

    [Fact]
    public void Bug1331_validated_events_are_read_only_snapshots()
    {
        IReadOnlyList<GridEvent> events = EventCatalog.Builtin();
        Assert.Throws<NotSupportedException>(() => ((IList<GridEvent>)events).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<PowerStep>)events[0].Losses).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<RecordedAction>)events[0].RecordedActions).Clear());

        var mine = new List<GridEvent> { Event() };
        IReadOnlyList<GridEvent> validated = EventCatalog.Validate(mine, T0.AddYears(5));
        mine.Clear();
        Assert.Single(validated);
    }

    [Fact]
    public void Bug1409_the_writer_refuses_a_catalog_its_loader_would_refuse()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12c-cat-");
        string path = dir.File("events.json");
        GridEvent bad = Event() with { RecordedActions = null! };
        Assert.Throws<InvalidDataException>(() => EventCatalog.Save(path, new[] { bad }));
        Assert.False(File.Exists(path));
        EventCatalog.Save(path, new[] { Event() });
        Assert.True(File.Exists(path));
    }

    // ------------------------------------------------------------------------------------------------ Fleet

    [Fact]
    public void Bug1323_a_unit_added_to_the_callers_list_after_the_bank_is_built_is_not_indexed()
    {
        var units = new List<CoreFleetUnit> { new(100.0, 10.0) };
        var bank = new FleetUnitBank(new FleetSpec(units));
        units.Add(new CoreFleetUnit(100.0, 10.0));
        double mw = bank.Advance(-0.5, 0.0, 0.02);   // used to throw IndexOutOfRangeException
        Assert.True(double.IsFinite(mw));
    }

    [Fact]
    public void Bug1380_a_directly_built_fleet_gets_the_physical_unit_checks()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetUnitBank(new FleetSpec(new[] { new CoreFleetUnit(-1.0, 10.0) })));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetUnitBank(new FleetSpec(new[] { new CoreFleetUnit(1.0, double.NaN) })));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetUnitBank(new FleetSpec(new[] { new CoreFleetUnit(1.0, 1.0, StaggerSeconds: -0.1) })));
        _ = new FleetUnitBank(FleetSpec.Uniform(3, 300, 30, maxStaggerS: 0.2));
    }

    // ------------------------------------------------------------------------------------------------ Frequency

    [Fact]
    public void Bug1413_a_large_skip_forward_ends_at_the_last_frame_not_the_first()
    {
        var frames = Enumerable.Range(0, 10).Select(i => new FrequencyPoint(T0.AddSeconds(i), 50.0, 0.0)).ToList();
        var rc = new ReplayController(frames);
        rc.Advance(5);
        rc.Advance(int.MaxValue);
        Assert.Equal(9, rc.Index);
        rc.Rewind(int.MaxValue);
        Assert.Equal(0, rc.Index);
    }

    // ------------------------------------------------------------------------------------------------ Lines

    [Fact]
    public void Bug1456_dimensions_that_overflow_the_constants_are_refused_not_published()
    {
        var g = new LineGeometry(new[] { new ConductorData("a", ConductorRole.Phase, 0, 1e308, 0.1, 0.01, 0.01) },
            50.0, 100.0, EarthReturnMethod.PerfectGround, false);
        Assert.Throws<ArgumentException>(() => LineConstantsSolver.Solve(g));
        var ok = new LineGeometry(new[] { new ConductorData("a", ConductorRole.Phase, 0, 15, 0.1, 0.01, 0.01) },
            50.0, 100.0, EarthReturnMethod.PerfectGround, false);
        Assert.NotNull(LineConstantsSolver.Solve(ok));
    }

    // ------------------------------------------------------------------------------------------------ Drivers, Gpu

    private sealed class OneCuda : ICudaDriverApi
    {
        public int Init() => 0;
        public int DriverGetVersion(out int version) { version = 12080; return 0; }
        public int DeviceGetCount(out int count) { count = 1; return 0; }
        public int DeviceGet(out int device, int ordinal) { device = ordinal; return 0; }
        public int DeviceGetName(out string name, int device) { name = "test device"; return 0; }
        public int DeviceTotalMem(out ulong bytes, int device) { bytes = 1UL << 30; return 0; }
        public int DeviceGetAttribute(out int value, CudaAttribute attribute, int device) { value = 1; return 0; }
        public int DeviceGetPciBusId(out string busId, int device) { busId = "0000:01:00.0"; return 0; }
    }

    // An NVML without the max-clock export (an older or partial library).
    private sealed class PartialNvml : INvmlApi
    {
        public int Init() => 0;
        public int Shutdown() => 0;
        public int SystemGetDriverVersion(out string version) { version = "560.00"; return 0; }
        public int DeviceGetHandleByPciBusId(string busId, out IntPtr device) { device = new IntPtr(1); return 0; }
        public int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free) { total = 8; free = 4; return 0; }
        public int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen) { gen = 4; return 0; }
        public int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width) { width = 16; return 0; }
        public int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen) { gen = 4; return 0; }
        public int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz) => throw new EntryPointNotFoundException("nvmlDeviceGetMaxClockInfo");
        public int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts) { milliwatts = 250_000; return 0; }
    }

    [Fact]
    public void Bug1470_a_missing_nvml_export_leaves_the_cuda_device_and_drops_only_that_figure()
    {
        AcceleratorReport r = AcceleratorProbe.Probe(() => new OneCuda(), () => new PartialNvml(), TimeSpan.FromSeconds(10));
        Assert.True(r.CudaPresent);
        CudaDeviceCapabilities d = Assert.Single(r.Devices);
        Assert.Null(d.MaxSmClockMHz);
        Assert.Equal(8UL, d.Bar1TotalBytes);
        Assert.Equal(4UL, d.Bar1FreeBytes);
        Assert.Equal(250.0, d.PowerLimitW);
        Assert.Contains(r.Notes, n => n.Contains("NVML lacks an entry point", StringComparison.Ordinal));
    }

    [Fact]
    public void Bug1317_restaging_a_slot_uploaded_in_the_open_frame_waits_and_keeps_working()
    {
        using var ctx = ILGPU.Context.Create(b => b.CPU());
        using CPUAccelerator acc = ctx.CreateCPUAccelerator(0);
        using var frame = new DeviceFrame(acc, acc.DefaultStream);
        double[] s1 = frame.Staging<double>("x", 2);
        s1[0] = 1.0; s1[1] = 2.0;
        frame.Upload<double>("x");
        double[] s2 = frame.Staging<double>("x", 2);   // same slot, same frame: waits on the stream
        Assert.Same(s1, s2);
        s2[0] = 3.0;
        frame.Upload<double>("x");
        frame.Commit(1);
        Assert.True(frame.IsReady);
    }
}
