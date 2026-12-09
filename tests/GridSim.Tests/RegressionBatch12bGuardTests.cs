using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Api;
using GridSim.Core.Dynamics;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Events;
using GridSim.Core.Frequency;
using GridSim.Core.Harmonics;
using GridSim.Core.Identity;
using GridSim.Core.Interpose;
using GridSim.Core.IO;
using GridSim.Core.Journal;
using GridSim.Core.Licensing;
using GridSim.Core.Lines;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using GridSim.Core.Physics;
using GridSim.Core.Physics.Experimental;
using GridSim.Core.Scenarios;
using GridSim.Core.Stochastic;
using GridSim.Drivers;
using GridSim.Gda;
using GridSim.Gda.Ltds;
using GridSim.Gda.Neso;
using GridSim.Gda.Npg;
using GridSim.Gpu;
using ILGPU;
using ILGPU.Runtime.CPU;
using Parquet;
using Parquet.Schema;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 12b (2026-12-05): GridSim.Gda, GridSim.Drivers, GridSim.Gpu and the smaller Core areas (Numerics,
/// Journal, Api, Physics, Lines, Events, Frequency, Identity, Licensing, Stochastic, Scenarios, Interpose). Each test names
/// its tracker id. Valid inputs give what they gave; these are the inputs that used to hang, wrap, pass vacuously or be
/// read as something else, and the shared tables that could be cast back and changed.
/// </summary>
public sealed class RegressionBatch12bGuardTests
{
    // ------------------------------------------------------------------------------------------------ Numerics

    [Fact]
    public void Bug956_finite_bounds_whose_width_overflows_are_refused_not_called_unbounded()
    {
        var lp = new SparseLpProblem(1, 1, new[] { (0, 0, 1.0) }, new[] { 0.5 }, new[] { 1.0 }, new[] { -1e308 }, new[] { 1e308 });
        var ex = Assert.Throws<ArgumentException>(() => SparseBoundedSimplex.Solve(lp));
        Assert.Contains("width overflows", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ Lines

    private static ConductorData Phase(string n, double x) => new(n, ConductorRole.Phase, x, 15, 0.1, 0.01, 0.01);

    [Fact]
    public void Bug556_an_earth_return_parameter_that_underflows_to_zero_is_refused_not_a_hang()
    {
        // 2 pi f mu0 / rho underflows to 0 at f = 1e-320 Hz; the quadrature's first panel then had width 0 for ever.
        var g = new LineGeometry(new[] { Phase("a", 0) }, 1e-320, 100.0, EarthReturnMethod.EarthIntegral, false);
        Assert.Throws<ArgumentException>(g.Validate);
        Assert.Throws<ArgumentOutOfRangeException>(() => EarthReturn.Integral(20.0, 3.0, 0.0));
    }

    [Fact]
    public void Bug638_an_undefined_earth_return_method_or_conductor_role_is_refused()
    {
        var method = new LineGeometry(new[] { Phase("a", 0) }, 50.0, 100.0, (EarthReturnMethod)5, false);
        Assert.Contains("earth-return method 5", Assert.Throws<ArgumentException>(method.Validate).Message, StringComparison.Ordinal);
        var role = new LineGeometry(new[] { Phase("a", 0), new ConductorData("w", (ConductorRole)9, 3, 20, 0.5, 0.005, 0.005) },
            50.0, 100.0, EarthReturnMethod.PerfectGround, false);
        Assert.Contains("role 9", Assert.Throws<ArgumentException>(role.Validate).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug921_per_unit_conversion_refuses_an_infinite_length_or_base()
    {
        LineConstantsResult res = LineConstantsSolver.Solve(new LineGeometry(
            new[] { Phase("a", -3), Phase("b", 0), Phase("c", 3) }, 50.0, 100.0, EarthReturnMethod.PerfectGround, true));
        (double r, double x, double b) = res.PositiveSequencePerUnit(100, 132, 100);   // the valid case is unchanged
        Assert.True(double.IsFinite(r) && double.IsFinite(x) && double.IsFinite(b));
        Assert.Throws<ArgumentOutOfRangeException>(() => res.PositiveSequencePerUnit(double.PositiveInfinity, 132, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => res.PositiveSequencePerUnit(100, double.PositiveInfinity, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => res.PositiveSequencePerUnit(100, 132, double.PositiveInfinity));
    }

    // ------------------------------------------------------------------------------------------------ Physics

    private static ClassicalMultiMachine.Result TwoMachineRun()
    {
        double[] t = { 0.0, 0.01 };
        var machines = new[]
        {
            new ClassicalMultiMachine.MachineTrace(t, new[] { 0.0, 1.0 }, new[] { 0.0, 0.01 }),
            new ClassicalMultiMachine.MachineTrace(t, new[] { 0.0, -1.0 }, new[] { 0.0, -0.01 }),
        };
        return new ClassicalMultiMachine.Result(machines, true);
    }

    [Fact]
    public void Bug562_a_non_finite_inertia_is_refused_not_scored_as_zero_spread()
    {
        Assert.Throws<ArgumentException>(() => SynchronismFromTrajectory.Classical(TwoMachineRun(), new[] { 1.0, double.PositiveInfinity }, 50.0));
        Assert.Throws<ArgumentException>(() => SynchronismFromTrajectory.Classical(TwoMachineRun(), new[] { 1.0, double.NaN }, 50.0));
        Assert.Throws<ArgumentException>(() => SynchronismFromTrajectory.Classical(TwoMachineRun(), new[] { double.MaxValue, double.MaxValue }, 50.0));
        // Finite inertias score as before.
        Assert.Equal(1.0 * (180.0 / Math.PI), SynchronismFromTrajectory.Classical(TwoMachineRun(), new[] { 1.0, 1.0 }, 50.0).MaxAngleSpreadDeg);
    }

    [Fact]
    public void Bug792_harmonic_kcl_refuses_sources_on_buses_the_model_lacks()
    {
        GridModel model = IeeeCases.Case9();
        var opt = new HarmonicModelOptions { Orders = new[] { 5, 7 } };
        var sources = new[] { HarmonicSourceLibrary.Make("6-pulse", model.Buses[4].Id, 0.8) };
        HarmonicPenetrationResult pen = HarmonicPenetration.Solve(model, sources, opt);
        Assert.Equal(LawStatus.Holds, HarmonicKclCheck.Evaluate(model, sources, pen, opt).Status);
        var dangling = new[] { HarmonicSourceLibrary.Make("6-pulse", 999, 0.8) };
        var ex = Assert.Throws<ArgumentException>(() => HarmonicKclCheck.Evaluate(model, dangling, pen, opt));
        Assert.Contains("999", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug889_the_physics_registry_tables_cannot_be_cast_back_and_changed()
    {
        Assert.False(PhysicsCheckRegistry.HardGateLaws is int[]);
        Assert.Equal(new[] { 1, 2, 3, 6, 8 }, PhysicsCheckRegistry.HardGateLaws);
        Assert.False(PhysicsCheckRegistry.Names is string[]);
        Assert.Equal(10, PhysicsCheckRegistry.Names.Count);
        Assert.False(PhysicsCheckRegistry.ExperimentalLaws is Dictionary<int, string>);
        Assert.Equal("Harmonic KCL (experimental)", PhysicsCheckRegistry.ExperimentalLaws[PhysicsCheckRegistry.HarmonicKclLaw]);
    }

    // ------------------------------------------------------------------------------------------------ Api, Journal policy

    [Fact]
    public void Bug565_the_case_editor_log_and_key_lists_are_read_only_views()
    {
        var ed = new CaseEditor(IeeeCases.Case9());
        ed.Set(ElementKind.Bus, "5", [new("vm", 1.01)]);
        Assert.False(ed.Edits is List<CaseEdit>);
        Assert.NotEmpty(ed.Edits);   // a live view of the log
        Assert.False(ed.Elements(ElementKind.Bus) is List<ElementKey>);
        Assert.Equal(9, ed.Elements(ElementKind.Bus).Count);
    }

    [Fact]
    public void Bug563_742_898_the_collection_expression_tables_are_already_read_only()
    {
        // NOT-A-BUG record: a collection expression typed IReadOnlyList is a compiler-made read-only list, not an array.
        Assert.False(ReplayPolicy.StudyVerbs is string[]);
        Assert.True(((ICollection<string>)ReplayPolicy.StudyVerbs).IsReadOnly);
        Assert.False(ElementKinds.All is ElementKind[]);
        Assert.True(((ICollection<ElementKind>)ElementKinds.All).IsReadOnly);
        Assert.True(((ICollection<ElementField>)ElementAttributes.Of(ElementKind.Bus)).IsReadOnly);
    }

    // ------------------------------------------------------------------------------------------------ Identity, Stochastic

    [Fact]
    public void Bug532_the_electrical_word_list_is_a_read_only_view_in_its_fixed_order()
    {
        Assert.False(ElectricalWords.Words is string[]);
        Assert.Equal(ElectricalWords.Count, ElectricalWords.Words.Count);
        for (int b = 0; b < ElectricalWords.Count; b++) Assert.Equal(ElectricalWords.WordOf((byte)b), ElectricalWords.Words[b]);
    }

    [Fact]
    public void Bug852_an_overlong_word_is_refused_without_the_nearest_word_search()
    {
        string word = new('q', 100_000);
        var ex = Assert.Throws<ElectricalRefException>(() => ElectricalRef.Decode(word + ".ohm", 2));
        Assert.Contains("far longer than any electrical word", ex.Message, StringComparison.Ordinal);
        // A typo of a real word still gets its suggestions.
        Assert.Contains("Nearest:", Assert.Throws<ElectricalRefException>(() => ElectricalRef.Decode("kirchof.ohm", 2)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug568_569_the_sobol_table_and_provenance_domains_cannot_be_changed_by_a_caller()
    {
        string digest = SobolDirectionNumbers.Digest();
        uint[] v = SobolDirectionNumbers.Directions(1);
        v[0] ^= 0xFFFFFFFFu;
        Assert.Equal(digest, SobolDirectionNumbers.Digest());
        Assert.NotEqual(v[0], SobolDirectionNumbers.Directions(1)[0]);

        StochasticProvenance p = StochasticProvenance.Create(0, new[] { "a", "b" }, SamplingMethod.MonteCarlo, 2, new[] { 1.0, 2.0 });
        Assert.False(p.Domains is string[]);
        Assert.Equal(new[] { "a", "b" }, p.Domains);
    }

    // ------------------------------------------------------------------------------------------------ Licensing

    [Fact]
    public void Bug533_concurrent_mark_updates_leave_the_latest_date()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-mark-");
        string path = dir.File(LicenceClock.MarkFileName);
        var start = new DateOnly(2026, 1, 1);
        DateOnly[] days = Enumerable.Range(0, 200).Select(i => start.AddDays((i * 37) % 200)).ToArray();
        Parallel.ForEach(days, d => LicenceClock.AdvanceMark(path, d));
        Assert.Equal(start.AddDays(199), LicenceClock.ReadMark(path));
        LicenceClock.AdvanceMark(path, start);   // never backward
        Assert.Equal(start.AddDays(199), LicenceClock.ReadMark(path));
    }

    [Fact]
    public void Bug1020_a_gate_refuses_a_negative_bus_limit_rather_than_lifting_the_cap()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LicenceGate(Entitlement.FreeDefault with { BusLimit = -1 }));
        Assert.Equal(Entitlement.FreeDefault.BusLimit, new LicenceGate(Entitlement.FreeDefault).Entitlement.BusLimit);
    }

    // ------------------------------------------------------------------------------------------------ Frequency

    [Fact]
    public void Bug720_a_non_finite_frequency_sample_is_refused_by_every_trace_helper()
    {
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var trace = new[] { new FrequencySample(t0, 50.0), new FrequencySample(t0.AddSeconds(1), double.NaN), new FrequencySample(t0.AddSeconds(2), 49.9) };
        Assert.Throws<InvalidDataException>(() => RocofUpsampler.Summarize(trace));
        Assert.Throws<InvalidDataException>(() => RocofUpsampler.Upsample(trace, 10).ToList());
        Assert.Throws<InvalidDataException>(() => RocofUpsampler.Rocof(trace).ToList());
        var inf = new[] { new FrequencySample(t0, double.PositiveInfinity) };
        Assert.Throws<InvalidDataException>(() => RocofUpsampler.Summarize(inf));
    }

    [Fact]
    public void Bug1013_a_nan_playback_rate_is_refused()
    {
        var frames = new[] { new FrequencyPoint(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 50.0, 0.0) };
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReplayController(frames, double.NaN));
        var rc = new ReplayController(frames);
        Assert.Throws<ArgumentOutOfRangeException>(() => rc.SetSpeed(double.NaN));
        Assert.Equal(50.0, rc.SlicesPerSecond);
        rc.SetSpeed(double.PositiveInfinity);   // an infinity still clamps
        Assert.Equal(ReplayController.MaxSlicesPerSecond, rc.SlicesPerSecond);
    }

    // ------------------------------------------------------------------------------------------------ Journal

    [Fact]
    public void Bug782_a_snapshot_hash_that_is_not_hex_is_refused_before_any_path_is_made()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-snap-");
        string objects = Path.Combine(dir.Path, "store", "objects");
        string bad = "ab" + Path.Combine("..", "..", "..", "outside.txt").PadRight(62, 'x');
        Assert.Throws<ArgumentException>(() => JournalSnapshot.Put(objects, bad, new byte[] { 1, 2, 3 }));
        Assert.False(Directory.Exists(objects));
    }

    [Fact]
    public void Bug937_a_snapshot_object_larger_than_the_store_keeps_is_reported_without_reading_it()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-big-");
        string objects = Path.Combine(dir.Path, "objects");
        string sha = new('a', 64);
        string path = JournalSnapshot.ObjectPath(objects, sha);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var fs = new FileStream(path, FileMode.CreateNew)) fs.SetLength(JournalSnapshot.MaxBytes + 1);
        Assert.Null(JournalSnapshot.Get(objects, sha, out string? why));
        Assert.Equal("snapshot object damaged (larger than the store keeps)", why);
    }

    [Fact]
    public void Bug786_a_recorded_peak_near_the_long_range_saturates_the_estimate()
    {
        Assert.Equal(long.MaxValue, ReplayScheduler.Estimate(long.MaxValue));
        Assert.Equal(long.MaxValue, ReplayScheduler.Estimate(long.MaxValue - 1000));
        Assert.Equal(ReplayScheduler.MinEstimateBytes, ReplayScheduler.Estimate(-4));
        Assert.Equal(ReplayScheduler.MinEstimateBytes, ReplayScheduler.Estimate(0));
        Assert.Equal(1000L << 20, ReplayScheduler.Estimate(800L << 20));   // 1.25 x an ordinary peak, as before
        // Two saturated jobs never run together inside a finite budget.
        var jobs = new[] { new ReplayJob(0, 1, 10, long.MaxValue), new ReplayJob(1, 2, 10, long.MaxValue) };
        int running = 0, peak = 0;
        ReplayScheduler.Run(jobs, 2, 1L << 34, _ =>
        {
            int now = Interlocked.Increment(ref running);
            int seen;
            do { seen = Volatile.Read(ref peak); } while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);
            Thread.Sleep(50);
            Interlocked.Decrement(ref running);
            return 0;
        }, _ => false);
        Assert.Equal(1, peak);
    }

    // ------------------------------------------------------------------------------------------------ Events, Interpose, Scenarios

    [Fact]
    public void Bug856_an_undefined_recorded_action_kind_is_refused_at_load()
    {
        GridEvent ev = EventCatalog.Builtin().First(e => e.RecordedActions.Count > 0);
        GridEvent bad = ev with { RecordedActions = ev.RecordedActions.Select((a, i) => i == 0 ? a with { Kind = (RecordedActionKind)99 } : a).ToArray() };
        var ex = Assert.Throws<InvalidDataException>(() => EventCatalog.Validate(new[] { bad }));
        Assert.Contains("kind 99", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug871_an_rtu_binding_with_an_undefined_enum_value_is_refused_at_load()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-rtu-");
        string path = dir.File("map.json");
        File.WriteAllText(path, """{ "schema": "gridsim-rtu-pointmap/1", "bindings": [ { "address": "IOA:1001", "kind": "VmPu", "bus": 4 } ] }""");
        Assert.Single(RtuPointMap.Load(path).Bindings);
        File.WriteAllText(path, """{ "schema": "gridsim-rtu-pointmap/1", "bindings": [ { "address": "IOA:1001", "kind": 99, "bus": 4 } ] }""");
        Assert.Contains("kind 99", Assert.Throws<InvalidDataException>(() => RtuPointMap.Load(path)).Message, StringComparison.Ordinal);
        File.WriteAllText(path, """{ "schema": "gridsim-rtu-pointmap/1", "bindings": [ { "address": "IOA:1001", "kind": "VmPu", "bus": 4, "wordOrder": 7 } ] }""");
        Assert.Contains("wordOrder 7", Assert.Throws<InvalidDataException>(() => RtuPointMap.Load(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug923_an_undefined_scenario_corner_is_refused_not_run_as_nominal()
    {
        var cfg = new DynamicsConfig();
        Assert.Same(cfg, ScenarioCorners.Apply(cfg, Corner.Nominal));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScenarioCorners.Apply(cfg, (Corner)7));
    }

    // ------------------------------------------------------------------------------------------------ Drivers, Gpu

    private sealed class FailingCuda : ICudaDriverApi
    {
        public bool CountFails { get; init; }
        public int Init() => 0;
        public int DriverGetVersion(out int version) { version = 12080; return 0; }
        public int DeviceGetCount(out int count) { count = CountFails ? 7 : 1; return CountFails ? 3 : 0; }
        public int DeviceGet(out int device, int ordinal) { device = ordinal; return 0; }
        public int DeviceGetName(out string name, int device) { name = "test device"; return 0; }
        public int DeviceTotalMem(out ulong bytes, int device) { bytes = 1UL << 30; return 0; }
        public int DeviceGetAttribute(out int value, CudaAttribute attribute, int device)
        {
            value = 0;
            return attribute == CudaAttribute.MultiprocessorCount ? 1 : 0;   // one query fails
        }
        public int DeviceGetPciBusId(out string busId, int device) { busId = ""; return 0; }
    }

    private sealed class NoNvml : INvmlApi
    {
        public int Init() => 1;
        public int Shutdown() => 0;
        public int SystemGetDriverVersion(out string version) { version = ""; return 1; }
        public int DeviceGetHandleByPciBusId(string busId, out IntPtr device) { device = IntPtr.Zero; return 1; }
        public int DeviceGetBar1MemoryInfo(IntPtr device, out ulong total, out ulong free) { total = free = 0; return 1; }
        public int DeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen) { gen = 0; return 1; }
        public int DeviceGetCurrPcieLinkWidth(IntPtr device, out uint width) { width = 0; return 1; }
        public int DeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen) { gen = 0; return 1; }
        public int DeviceGetMaxClockInfo(IntPtr device, NvmlClock clock, out uint mhz) { mhz = 0; return 1; }
        public int DeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts) { milliwatts = 0; return 1; }
    }

    [Fact]
    public void Bug867_failed_cuda_queries_are_noted_not_reported_as_measured_zeros()
    {
        AcceleratorReport counted = AcceleratorProbe.Probe(() => new FailingCuda { CountFails = true }, () => new NoNvml(), TimeSpan.FromSeconds(10));
        Assert.Contains(counted.Notes, n => n.Contains("cuDeviceGetCount returned 3", StringComparison.Ordinal));
        Assert.DoesNotContain(counted.Notes, n => n.Contains("reports no device", StringComparison.Ordinal));
        Assert.Empty(counted.Devices);

        AcceleratorReport attr = AcceleratorProbe.Probe(() => new FailingCuda(), () => new NoNvml(), TimeSpan.FromSeconds(10));
        Assert.Single(attr.Devices);
        Assert.Contains(attr.Notes, n => n.Contains(nameof(CudaAttribute.MultiprocessorCount), StringComparison.Ordinal));
    }

    [Fact]
    public void Bug722_a_pair_screen_row_start_near_int_max_is_refused_not_wrapped()
    {
        PairScreenProblem p = PairScreenProblem.Build(S10TestSupport.LoadMatpower("lib/case30.m").Model, PairScreenMode.NMinus2);
        using var ctx = Context.Create(b => b.CPU());
        using CPUAccelerator acc = ctx.CreateCPUAccelerator(0);
        using var gpu = new GpuPairScreenBackend(acc, new object(), "ilgpu-cpu");
        gpu.Bind(p);
        Assert.Throws<ArgumentOutOfRangeException>(() => gpu.Submit(0, int.MaxValue, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => gpu.Submit(0, p.CandidateCount, 1, 1));
    }

    // ------------------------------------------------------------------------------------------------ Gda

    [Fact]
    public void Bug477_newest_file_tie_break_does_not_depend_on_listing_order()
    {
        string[] names = { "tec-register-05-may-2026.csv", "TEC-register-05-may-2026.csv" };
        Assert.Equal(GdaPaths.PickNewest(names), GdaPaths.PickNewest(Enumerable.Reverse(names)));
        // Distinct dates are unaffected.
        Assert.Equal("tec-register-06-may-2026.csv", GdaPaths.PickNewest(new[] { "tec-register-05-may-2026.csv", "tec-register-06-may-2026.csv" }));
    }

    private const string TecHeader =
        "Project Name,Customer Name,Connection Site,Stage,MW Connected,MW Increase / Decrease,Cumulative Total Capacity (MW),MW Effective From,Project Status,Agreement Type,HOST TO,Plant Type,Project ID,Project Number,Gate\n";

    [Fact]
    public void Bug478_a_tec_register_without_a_required_column_is_refused_not_read_as_zero()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-tec-");
        string ok = dir.File("tec-ok.csv");
        File.WriteAllText(ok, TecHeader + "Synthetic Unit,C,Site,1,100,100,100,,Built,,NGET,Gas,P1,1,\n");
        Assert.Single(NesoReader.Tec(ok));

        string renamed = dir.File("tec-renamed.csv");
        File.WriteAllText(renamed, TecHeader.Replace("MW Connected,", "MW Connected (MW),", StringComparison.Ordinal)
            + "Synthetic Unit,C,Site,1,100,100,100,,Built,,NGET,Gas,P1,1,\n");
        Assert.Contains("'MW Connected'", Assert.Throws<InvalidDataException>(() => NesoReader.Tec(renamed)).Message, StringComparison.Ordinal);

        string stub = dir.File("tec-stub.csv");
        File.WriteAllText(stub, "stub\n");   // a header-only stub has no rows to check
        Assert.Empty(NesoReader.Tec(stub));
    }

    /// <summary>A two-bus GDA-shaped model (a GSP slack and one load), as FrequencyRiskPresenterTests writes.</summary>
    private static GridModel TwoBus() => new()
    {
        BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132, Name: "GSP"), new Bus(2, BusType.Pq, Pd: 50, BaseKv: 132) },
        Branches = new[] { new Branch(1, 2, 0.01, 0.1) },
        Generators = Array.Empty<Generator>(),
    };

    [Fact]
    public void Bug479_the_gda_writer_refuses_a_model_with_a_device_it_does_not_emit()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-writer-");
        GridModel m = TwoBus().CopyWith(staticVarCompensators: new[] { new StaticVarCompensator(2, -100, 100, 0, 0.95, 1.05, "SVC1") });
        string outDir = Path.Combine(dir.Path, "case");
        var ex = Assert.Throws<InvalidDataException>(() => GdaModelWriter.WriteDirectory(m, outDir));
        Assert.Contains("1 static var compensator(s)", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public void Bug868_a_gda_write_leaves_no_staging_files()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-stage-");
        string outDir = Path.Combine(dir.Path, "case");
        GdaModelWriter.WriteDirectory(TwoBus(), outDir);
        Assert.DoesNotContain(Directory.EnumerateFiles(outDir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.Contains(Directory.EnumerateFiles(outDir), f => Path.GetFileName(f) == "buses.json");
    }

    /// <summary>Minimal NPg RAWData CSVs (the N184 shape); <paramref name="circuitHeader"/> and <paramref name="loadHeader"/>
    /// replace the defaults.</summary>
    private static void NpgCsv(string root, string? circuitHeader = null, string? loadHeader = null, string? loadRow = null)
    {
        string raw = Path.Combine(root, "NorthernPowerGrid", "RAWData");
        void Write(string dataset, string csv)
        {
            Directory.CreateDirectory(Path.Combine(raw, dataset));
            File.WriteAllText(Path.Combine(raw, dataset, dataset + ".csv"), csv);
        }
        Write("LTDS_Appendix_3_Circuit_Data",
            (circuitHeader ?? "License,S/S Group,S/S or Busbar Name Node 1,S/S or Busbar Name Node 2,Operating Voltage (kV),Positive Sequence Impedance R (% on 100 MVA Base),Positive Sequence Impedance X (% on 100 MVA Base),Susceptance B (% on 100 MVA Base),Rating (MVA),Circuit Length (km)") + "\n" +
            "NPG,Test,GRID A,WHITBY,66,1,5,0.1,60,10\n");
        Write("LTDS_Appendix_4_Transformer_Data",
            "License,S/S Group,S/S or Busbar Name Node,Primary Voltage (kV),Secondary Voltage (kV),Vector Group,Positive Sequence Impedance R (% on 100 MVA Base),Positive Sequence Impedance X (% on 100 MVA Base),Zero Sequence Reactance X (% on 100 MVA Base),Minimum Tap %,Maximum Tap %,Transformer Rating (MVA)\n" +
            "NPG,Test,WHITBY,66,11.5,Dyn11,1,20,18,-10,10,20\n");
        Write("LTDS_Appendix_5_Load_Information",
            (loadHeader ?? "S/S Group,S/S or Busbar Name,Voltage Level (kV),2024/25 Net (Observed) Maximum Load (MVA),2024/25 Net (Observed) Maximum Load (PF),Firm Capacity (MVA)") + "\n" +
            (loadRow ?? "Test,WHITBY,66,5,0.95,10") + "\n");
    }

    [Fact]
    public void Bug572_an_npg_circuit_table_without_its_reactance_column_is_refused()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-npg-x-");
        NpgCsv(dir.Path, circuitHeader: "License,S/S Group,S/S or Busbar Name Node 1,S/S or Busbar Name Node 2,Operating Voltage (kV),Positive Sequence Impedance R (% on 100 MVA Base),Positive Sequence Reactance (% on 100 MVA Base),Susceptance B (% on 100 MVA Base),Rating (MVA),Circuit Length (km)");
        var ex = Assert.Throws<InvalidDataException>(() => NpgSource.Load(dir.Path, preferParquet: false));
        Assert.Contains("Positive Sequence Impedance X", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1012_a_lower_case_mva_vintage_header_keeps_its_own_power_factor_column()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-npg-pf-");
        NpgCsv(dir.Path,
            loadHeader: "S/S Group,S/S or Busbar Name,Voltage Level (kV),2024/25 Net (Observed) Maximum Load (mva),2024/25 Net (Observed) Maximum Load (PF),Firm Capacity (MVA)",
            loadRow: "Test,WHITBY,66,5,0.81,10");
        LtdsDataset ds = NpgSource.Load(dir.Path, preferParquet: false);
        LtdsDemand d = Assert.Single(ds.Demand);
        Assert.Equal(0.81, d.PowerFactor);
        Assert.Equal(5 * 0.81, d.MaxDemandMw);
    }

    [Fact]
    public async Task Bug531_a_non_finite_npg_parquet_cell_is_refused_as_the_csv_cell_is()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-npg-nan-");
        string pq = Path.Combine(dir.Path, "NorthernPowerGrid", "Parquet", "LTDS_Appendix_3_Circuit_Data");
        Directory.CreateDirectory(pq);
        var text = new[] { "License", "S/S Group", "S/S or Busbar Name Node 1", "S/S or Busbar Name Node 2" }
            .Select(n => new DataField<string>(n)).ToArray();
        var nums = new[] { "Operating Voltage (kV)", "Positive Sequence Impedance R (% on 100 MVA Base)", "Positive Sequence Impedance X (% on 100 MVA Base)", "Rating (MVA)" }
            .Select(n => new DataField<double>(n)).ToArray();
        string?[][] textValues = { new[] { "NPG" }, new[] { "Test" }, new[] { "GRID A" }, new[] { "WHITBY" } };
        double[][] numValues = { new[] { 66.0 }, new[] { double.NaN }, new[] { 5.0 }, new[] { 60.0 } };
        var schema = new ParquetSchema(text.Cast<Field>().Concat(nums).ToArray());
        await using (Stream s = File.Create(Path.Combine(pq, "part-0.parquet")))
        {
            await using ParquetWriter w = await ParquetWriter.CreateAsync(schema, s);
            using ParquetRowGroupWriter rg = w.CreateRowGroup();
            for (int i = 0; i < text.Length; i++) await rg.WriteAsync((DataField)text[i], textValues[i]);
            for (int i = 0; i < nums.Length; i++) await rg.WriteAsync((DataField)nums[i], new ReadOnlyMemory<double>(numValues[i]));
        }
        var ex = Assert.Throws<InvalidDataException>(() => NpgSource.Load(dir.Path, preferParquet: true));
        Assert.Contains("is not a finite number", ex.Message, StringComparison.Ordinal);
    }
}
