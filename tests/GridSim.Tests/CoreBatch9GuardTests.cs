using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json.Nodes;
using GridSim.Core.Assets;
using GridSim.Core.Compliance.GridCode;
using GridSim.Core.Diagnostics;
using GridSim.Core.Diagnostics.Incident;
using GridSim.Core.Diagnostics.SupplyChain;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Harmonics.Planning;
using GridSim.Core.IO;
using GridSim.Core.IO.Json;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Qsts;
using GridSim.Core.Scheduling;
using GridSim.Core.Simulation;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, core batch 9 (2026-12-05): GridSim.Core Qsts, Compliance, Simulation, Diagnostics and Scheduling. Each
/// test names its tracker id. Every valid input runs exactly as before; these are malformed inputs that used to be
/// accepted (undefined enum values, non-finite samples, out-of-range settings), views a caller could cast back to their
/// backing collections, and finite inputs whose intermediate sums overflowed.
/// </summary>
public sealed class CoreBatch9GuardTests
{
    private static readonly DateTime Raised = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static void ReadOnlyView<T>(IReadOnlyList<T> view) => Assert.IsType<ReadOnlyCollection<T>>(view);

    private static string Refusal(QstsStudy study, GridModel model) =>
        Assert.Throws<InvalidDataException>(() => study.Validate(model)).Message;

    // ------------------------------------------------------------------------------------------------ QSTS

    [Fact]
    public void Bug819_bug1048_undefined_qsts_enum_values_are_refused()
    {
        GridModel m = IeeeCases.Case9();
        var basic = new QstsStudy { StepSeconds = 60, Steps = 1 };
        basic.Validate(m);   // the valid study still runs

        Assert.Contains("is not a defined control mode", Refusal(basic with { Mode = (QstsControlMode)99 }, m), StringComparison.Ordinal);
        Assert.Contains("oltcCoordination 7 is not a defined coordination", Refusal(basic with { OltcCoordination = (OltcCoordination)7 }, m), StringComparison.Ordinal);
        Assert.Contains("interpolation 5 is not defined",
            Refusal(basic with { Profiles = new[] { new QstsProfile("p", 60, new[] { 1.0, 1.0 }, (QstsInterpolation)5) } }, m), StringComparison.Ordinal);
        Assert.Contains("sequence 9 is not defined",
            Refusal(basic with { OltcDefault = new OltcTiming(Sequence: (OltcSequence)9) }, m), StringComparison.Ordinal);
        Assert.Contains("characteristic 9 is not defined",
            Refusal(basic with { OltcDefault = new OltcTiming(Characteristic: (OltcCharacteristic)9) }, m), StringComparison.Ordinal);
        Assert.Contains("inverter function 42 is not defined",
            Refusal(basic with { Pv = new[] { new QstsPvUnit("pv1", 5, 1.0, 1.0, null, new InverterSettings(Function: (InverterFunction)42)) } }, m), StringComparison.Ordinal);
        Assert.Contains("inverter priority 42 is not defined",
            Refusal(basic with { Pv = new[] { new QstsPvUnit("pv1", 5, 1.0, 1.0, null, new InverterSettings(Priority: (InverterPriority)42)) } }, m), StringComparison.Ordinal);
        Assert.Contains("storage mode 42 is not defined",
            Refusal(basic with { Storage = new[] { new QstsStorageUnit("st1", 5, 1.0, 2.0, 0.5, 0.1, 0.9, 0.95, 0.95, (StorageMode)42) } }, m), StringComparison.Ordinal);
        Assert.Contains("control 42 is not defined",
            Refusal(basic with { Capacitors = new[] { new QstsCapacitor("c1", 5, 10.0, 0, 1, 0, (CapacitorControl)42, 0.95, 1.05) } }, m), StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1436_a_load_binding_with_an_empty_bus_list_is_refused()
    {
        var study = new QstsStudy
        {
            StepSeconds = 60, Steps = 1,
            Profiles = new[] { new QstsProfile("p", 60, new[] { 1.0 }) },
            Loads = new[] { new QstsLoadBinding(Array.Empty<int>(), "p") },
        };
        Assert.Contains("an empty bus list binds the profile to nothing", Refusal(study, IeeeCases.Case9()), StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1347_a_var_controlled_bank_on_an_out_of_service_branch_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Branch[] branches = m.Branches.ToArray();
        branches[0] = branches[0] with { Name = "L-open", InService = false };
        branches[1] = branches[1] with { Name = "L-closed" };
        GridModel edited = m.CopyWith(branches: branches);
        var study = new QstsStudy
        {
            StepSeconds = 60, Steps = 1,
            Capacitors = new[] { new QstsCapacitor("c1", 5, 10.0, 0, 1, 0, CapacitorControl.Var, 5.0, 1.0, MonitoredBranch: "L-open") },
        };
        Assert.Contains("monitored branch 'L-open' is out of service", Refusal(study, edited), StringComparison.Ordinal);
        // The same bank on an in-service branch raises no such problem.
        QstsStudy inService = study with { Capacitors = new[] { study.Capacitors[0] with { MonitoredBranch = "L-closed" } } };
        inService.Validate(edited);
    }

    private static HostingStudy Hosting() => new() { MaxMw = 10, ToleranceMw = 0.1, Base = new QstsStudy { StepSeconds = 60, Steps = 1 } };

    private static string HostingRefusal(HostingStudy s) =>
        Assert.Throws<InvalidDataException>(() => HostingCapacity.Run(IeeeCases.Case9(), s, () => new NewtonRaphsonPowerFlow())).Message;

    [Fact]
    public void Bug1379_infinite_hosting_allowances_are_refused()
    {
        Assert.Contains("allowedViolationSeconds must be finite",
            HostingRefusal(Hosting() with { Method = HostingMethod.Qsts, AllowedViolationSeconds = double.PositiveInfinity }), StringComparison.Ordinal);
        Assert.Contains("tapIncreasePercent must be finite",
            HostingRefusal(Hosting() with { Method = HostingMethod.Qsts, TapIncreasePercent = double.PositiveInfinity }), StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1435_hosting_selections_must_be_defined_and_judge_something()
    {
        Assert.Contains("resource 9 is not defined", HostingRefusal(Hosting() with { Resource = (HostedResource)9 }), StringComparison.Ordinal);
        Assert.Contains("method 9 is not defined", HostingRefusal(Hosting() with { Method = (HostingMethod)9 }), StringComparison.Ordinal);
        Assert.Contains("criterion 99 is not a defined constraint",
            HostingRefusal(Hosting() with { Criteria = new HashSet<HostingConstraint> { (HostingConstraint)99 } }), StringComparison.Ordinal);
        Assert.Contains("criteria must name at least one constraint",
            HostingRefusal(Hosting() with { Criteria = new HashSet<HostingConstraint> { HostingConstraint.None } }), StringComparison.Ordinal);
        Assert.Contains("criteria must name at least one constraint",
            HostingRefusal(Hosting() with { Criteria = new HashSet<HostingConstraint>() }), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ compliance

    [Fact]
    public void Bug561_a_non_finite_end_sample_of_the_injected_frequency_is_refused()
    {
        var tgov = new Tgov1Data(0.05, 0.5, 1.0, 1.0, 0.0, 0.0, 1.0);
        Assert.Throws<InvalidOperationException>(() => FrequencyInjection.Run(tgov, 0.8, t => t > 0.995 ? double.NaN : 49.7, 50.0, 0.01, 1.0));
        FrequencyInjection.Run(tgov, 0.8, _ => 49.7, 50.0, 0.01, 1.0);   // a finite injection still runs
    }

    [Fact]
    public void Bug788_bug1277_non_finite_step_response_samples_are_not_judged()
    {
        GridCodeExtRequirementSet ext = GridCodeExtRequirements.LoadGb();
        double[] t = { 0.0, 1.0, 2.0, 3.0, 4.0, 5.0 };

        Assert.Throws<ArgumentException>(() => StepResponseMetrics.SettlingSeconds(t, new[] { 1.0, 1.1, double.NaN, 1.1, 1.1, 1.1 }, 0.0, 1.1, 0.01));

        var avr = new OpenCircuitTrace(t, new[] { 1.0, 1.1, double.NaN, 1.1, 1.1, 1.1 }, 1.0);
        IReadOnlyList<GridCodeCheckResult> avrRows = StepResponseChecks.JudgeAvr(ext.Avr, avr);
        Assert.Equal(2, avrRows.Count);
        Assert.All(avrRows, r => Assert.Equal(RuleOutcome.NotEvaluated, r.Outcome));

        double[] q = { 0.0, 0.0, 50.0, double.NaN, 100.0, 100.0 };
        IReadOnlyList<GridCodeCheckResult> vRows = StepResponseChecks.JudgeVctrl(ext.Vctrl, t, q, 1.0, false, 100.0, -100.0);
        Assert.DoesNotContain(vRows, r => r.Outcome == RuleOutcome.Pass);
        Assert.All(vRows, r => Assert.Equal(RuleOutcome.NotEvaluated, r.Outcome));
    }

    [Fact]
    public void Bug802_an_empty_ffci_envelope_is_refused_at_parse()
    {
        JsonNode root = JsonNode.Parse(GridCodeExtRequirements.Bytes(GridCodeExtRequirements.GbId))!;
        root["ffci"]!["envelope"]!["points"] = new JsonArray();
        byte[] bytes = Encoding.UTF8.GetBytes(root.ToJsonString());
        var ex = Assert.Throws<InvalidDataException>(() => GridCodeExtRequirements.Parse(bytes));
        Assert.Contains("ffci.envelope.points must hold at least one point", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1276_a_non_finite_ffci_current_is_not_judged()
    {
        FfciRequirement req = GridCodeExtRequirements.LoadGb().Ffci;
        double[] t = { 0.0, 0.1, 0.12, 0.15, 0.2, 0.25 };
        double[] v = { 1.0, 0.2, 0.2, 0.2, 0.2, 0.2 };
        double[] iq = { 0.0, 0.0, double.NaN, double.NaN, double.NaN, double.NaN };
        GridCodeCheckResult r = FfciCheck.Evaluate(req, t, v, iq, clearSeconds: 10.0);
        Assert.Equal(RuleOutcome.NotEvaluated, r.Outcome);
    }

    [Fact]
    public void Bug1058_a_non_finite_uq_corner_is_a_violation()
    {
        var table = new ReactiveLimitTable("Table 8", new[] { "sync" }, new[] { new ReactiveLimitRow("GB", "GB", 0.95, 0.225) });
        var profile = new UqProfile(new[] { new UqCorner(1.0, double.PositiveInfinity, double.PositiveInfinity) }, "test");
        IReadOnlyList<string> problems = RfgRanges.ValidateUqProfile(profile, table, "GB");
        Assert.Contains(problems, p => p.Contains("not a finite number", StringComparison.Ordinal));
        // A finite profile inside the row still passes.
        Assert.Empty(RfgRanges.ValidateUqProfile(new UqProfile(new[] { new UqCorner(1.0, -0.3, 0.4) }, "test"), table, "GB"));
    }

    [Fact]
    public void Bug1353_long_fault_step_counts_that_overflow_together_are_refused()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(m);
        var ex = Assert.Throws<ArgumentException>(() => LongFaultCheck.RunStaged(m, pf, Array.Empty<SubtransientInit.MachineData>(), 5, 5,
            atSeconds: 1.5e9, dipSeconds: 1.0e9, targetPu: 0.5, stageSeconds: 1.0, stepSeconds: 1.0, afterSeconds: 1.0, maxPasses: 1));
        Assert.Contains("together exceed the largest number of steps", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1355_the_rocof_settings_check_refuses_a_non_positive_limit()
    {
        var stages = new[] { new GridCodeRelayStage("r1", "81R", 0.0, 0.5) };
        Assert.Throws<ArgumentOutOfRangeException>(() => GridCodeChecks.RocofSettings(-5.0, 0.5, "x", stages));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridCodeChecks.RocofSettings(1.0, double.NaN, "x", stages));
        Assert.Equal(RuleOutcome.Fail, GridCodeChecks.RocofSettings(1.0, 0.5, "x", stages)[0].Outcome);
    }

    // ------------------------------------------------------------------------------------------------ simulation

    [Fact]
    public void Bug930_a_negative_or_non_finite_load_factor_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentOutOfRangeException>(() => GridScenario.AtLoad(m, -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridScenario.AtLoad(m, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => GridScenario.AtLoad(m, double.PositiveInfinity));
        GridScenario.AtLoad(m, 1.0);   // an ordinary factor still scales
    }

    [Fact]
    public void Bug591_with_an_asset_fleet_the_generator_order_cannot_change()
    {
        GridModel gb = JsonGridLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "data", "gb-synthetic"));
        var sim = new LiveSim(gb, holdSteady: true, dynamicsConfig: LiveSim.AuthoredBundleConfig(gb));
        Assert.NotNull(sim.AssetFleet);
        Generator[] all = gb.AllGenerators.ToArray();
        int a = -1, b = -1;
        for (int i = 0; i < all.Length && b < 0; i++)
        {
            if (!all[i].InService) continue;
            if (a < 0) { a = i; continue; }
            if (all[i].Bus != all[a].Bus || !string.Equals(all[i].Name, all[a].Name, StringComparison.Ordinal)) b = i;
        }
        Assert.True(b > a && a >= 0, "two distinguishable in-service units");
        (all[a], all[b]) = (all[b], all[a]);
        Assert.Throws<InvalidOperationException>(() => sim.ReplaceNetwork(gb.CopyWith(generators: all, generatorsAreWholeFleet: true)));
    }

    [Fact]
    public void Bug1289_the_gfl_class_must_be_grid_following()
    {
        var gens = new List<Generator>
        {
            new(1, Pg: 20_000, MBase: 10_000, H: 4.0, Name: "sync", Type: "ccgt"),
            new(1, Pg: 2_000, MBase: 3_000, H: 0, Name: "w1", Type: "wind"),
            new(1, Pg: 800, MBase: 1_500, H: 0, Name: "s1", Type: "storage"),
        };
        AssetClass gfl = AssetTestHelpers.GflClass("gfl-test", rocofTripHzPerS: 1.0);
        AssetClass gfm = AssetTestHelpers.GfmClass("gfm-test", synInertiaMwsPerHz: 1600.0, dampingMwPerHz: 200.0);
        AssetDynamicsModel bundle = AssetTestHelpers.Bundle(
            new[] { gfl, gfm }, new AssetBinding("wind*", "gfl-test"), new AssetBinding("storage", "gfm-test"));
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new List<Bus> { new(1, BusType.Slack, BaseKv: 400, Name: "GB") },
            Generators = gens,
            Branches = Array.Empty<Branch>(),
            AssetDynamics = bundle,
        };
        var ex = Assert.Throws<InvalidDataException>(() => GridInertiaTransforms.SetGfmFraction(m, 0.5, "gfm-test", "gfm-test"));
        Assert.Contains("not a grid-following inverter", ex.Message, StringComparison.Ordinal);
        GridInertiaTransforms.SetGfmFraction(m, 0.5, "gfm-test", "gfl-test");   // the proper pair still tags
    }

    private static string MakeReplayRun(TrackedTempDir root, string csv)
    {
        string dir = Path.Combine(root.Path, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "exports"));
        var trace = new SolveTrace();
        GridModel model = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(model, new PowerFlowOptions { Trace = trace });
        foreach (int idx in new[] { 0, 3 })
        {
            var meta = new SolveExportMeta("case9", "cpu", "c", "2026-07-02T00:00:00Z", 1.0, "test");
            SolveExport.WriteJson(Path.Combine(dir, "exports", $"state-{idx:D6}.json"), model, r, trace, meta);
        }
        File.WriteAllText(Path.Combine(dir, "state-estimate.csv"), csv);
        return dir;
    }

    [Fact]
    public void Bug596_bug1377_the_replay_cursor_does_not_wrap_and_its_frames_are_read_only()
    {
        using var root = TestTemp.NewDir("gs-batch9-replay-");
        PresolvedReplay replay = PresolvedReplay.Load(MakeReplayRun(root,
            "index,time_utc,gen_mw,demand_mw\n0,2024-06-01T09:00:00Z,320.0,315.0\n3,2024-06-01T12:30:00Z,321.0,316.0\n"));
        Assert.Equal(2, replay.Count);
        ReadOnlyView(replay.Frames);
        replay.Advance(1);
        replay.Advance(int.MaxValue);   // 1 + int.MaxValue wrapped negative and the cursor went to frame 0
        Assert.Equal(1, replay.Index);
        replay.Rewind(int.MinValue);    // -int.MinValue is int.MinValue: a forward step, clamped at the end
        Assert.Equal(1, replay.Index);
        replay.Rewind(int.MaxValue);
        Assert.Equal(0, replay.Index);
    }

    [Fact]
    public void Bug1442_a_sidecar_with_no_frame_key_column_is_refused()
    {
        using var root = TestTemp.NewDir("gs-batch9-replay-");
        string dir = MakeReplayRun(root, "frame,time_utc,gen_mw\n0,2024-06-01T09:00:00Z,320.0\n");
        var ex = Assert.Throws<InvalidDataException>(() => PresolvedReplay.Load(dir));
        Assert.Contains("names no 'tick' or 'index' column", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ diagnostics

    [Fact]
    public void Bug808_recorder_provenance_only_moves_down()
    {
        using var root = TestTemp.NewDir("gs-batch9-audit-");
        AuditRunRecorder rec = AuditRunRecorder.Start(Path.Combine(root.Path, "audit.log"), "tester", "estimate", ProvenanceTag.Synthetic);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => { rec.Provenance = ProvenanceTag.Recorded; });
            Assert.Throws<ArgumentOutOfRangeException>(() => { rec.Provenance = (ProvenanceTag)99; });
            Assert.Equal(ProvenanceTag.Synthetic, rec.Provenance);
            rec.Provenance = ProvenanceTag.CuratedPlaceholder;   // weaker input tag: allowed
            rec.Provenance = ProvenanceTag.Counterfactual;       // output tag: allowed
            Assert.Throws<ArgumentOutOfRangeException>(() => { rec.Provenance = ProvenanceTag.Synthetic; });
            Assert.Equal(ProvenanceTag.Counterfactual, rec.Provenance);
        }
        finally
        {
            rec.Finish(0);
        }
    }

    [Fact]
    public void Bug810_bug813_bug1273_enforcement_tables_and_logs_are_read_only_views()
    {
        ReadOnlyView(RestrictionReview.Reviewed);
        ReadOnlyView(ComplianceManifest.Controls);
        var log = new AuditLog();
        log.Append(Raised, null, ProvenanceTag.Synthetic, "one");
        ReadOnlyView(log.Entries);
        Assert.Single(log.Entries);
    }

    [Fact]
    public void Bug809_telemetry_denylists_cannot_be_cast_back_to_arrays()
    {
        // Collection expressions typed IReadOnlyList<string> compile to a read-only synthesized type, not a string[].
        foreach (IReadOnlyList<string> table in new[] { TelemetryGuard.DeniedVariables, TelemetryGuard.DeniedAgentAssemblyPrefixes, TelemetryGuard.DeniedAssemblyPrefixes })
        {
            Assert.False(table is string[]);
            Assert.True(table is ICollection<string> { IsReadOnly: true });
        }
    }

    [Fact]
    public void Bug936_a_severity_override_cannot_go_below_the_baseline()
    {
        var sink = new BufferedIncidentSink();
        var router = new IncidentRouter(sink);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            router.Raise(Raised, SecurityEventKind.AuditChainBroken, "chain broken", severityOverride: SecuritySeverity.Info));
        Assert.Empty(sink.Reports);
        IncidentReport same = router.Raise(Raised, SecurityEventKind.AuditChainBroken, "chain broken", severityOverride: SecuritySeverity.Critical);
        Assert.Equal(SecuritySeverity.Critical, same.Severity);
    }

    [Fact]
    public void Bug1441_publish_refuses_a_report_create_did_not_build()
    {
        var sink = new BufferedIncidentSink();
        var router = new IncidentRouter(sink);
        IncidentReport report = IncidentReport.Create(Raised, IncidentCategory.AccessDenied, SecuritySeverity.Low, "denied");
        Assert.Throws<ArgumentException>(() => router.Publish(report with { Id = "forged" }));
        Assert.Throws<ArgumentException>(() => router.Publish(report with { Severity = SecuritySeverity.Critical }));
        Assert.Empty(sink.Reports);
        router.Publish(report);
        Assert.Single(sink.Reports);
    }

    [Fact]
    public void Bug1373_the_writer_refuses_an_entry_the_verifier_would_reject()
    {
        using var root = TestTemp.NewDir("gs-batch9-auditlog-");
        string path = Path.Combine(root.Path, "audit.log");
        using (AuditLogWriter w = AuditLogWriter.Open(path))
        {
            Assert.Throws<ArgumentException>(() => w.Append(Raised, null, ProvenanceTag.Synthetic, new string('a', 4 * 1024 * 1024)));
            Assert.Equal(0, w.Count);
            w.Append(Raised, null, ProvenanceTag.Synthetic, "ok");
            Assert.Equal(1, w.Count);
        }
        using (AuditLogWriter again = AuditLogWriter.Open(path))
            Assert.Equal(1, again.Count);
    }

    // ------------------------------------------------------------------------------------------------ scheduling

    private static AnalysisJob Job(string id, JobPriority priority, double seed = 1.0) =>
        new() { Id = id, Name = id, Priority = priority, SeedCoreMs = seed, Run = (_, _) => null };

    [Fact]
    public void Bug1285_bug1268_undefined_priorities_and_bad_seed_costs_are_refused()
    {
        var opt = new CycleOptions { Workers = 1 };
        Assert.Throws<ArgumentException>(() => new CycleScheduler(opt, new[] { Job("x", (JobPriority)7) }));
        Assert.Throws<ArgumentException>(() => new CycleScheduler(opt, new[] { Job("x", JobPriority.Low, double.NaN) }));
        Assert.Throws<ArgumentException>(() => new CycleScheduler(opt, new[] { Job("x", JobPriority.Low, -5.0) }));
        Assert.Throws<ArgumentException>(() => new CycleScheduler(opt, new[] { Job("x", JobPriority.High, double.PositiveInfinity) }));
        _ = new CycleScheduler(opt, new[] { Job("h", JobPriority.High), Job("l", JobPriority.Low, 0.0) });
    }

    [Fact]
    public void Bug1458_a_window_too_long_for_a_timer_runs_with_no_deadline()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(r.Converged);
        var frame = new SimFrame(m, r, 0.0, 0, 50.0, 0.0, 0.0);
        var scheduler = new CycleScheduler(new CycleOptions { Workers = 1, WindowMs = double.MaxValue }, new[] { Job("h", JobPriority.High) });
        CycleResult result = scheduler.RunCycle(frame, () => new NewtonRaphsonPowerFlow(), 0.0);
        Assert.Equal(1, result.HighCompleted);
    }

    [Fact]
    public void Bug1427_the_cycle_runner_refuses_a_bad_step_before_any_tick()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CycleRunner(IeeeCases.Case9(), new CycleOptions(), stepMinutes: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CycleRunner(IeeeCases.Case9(), new CycleOptions(), stepMinutes: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CycleRunner(IeeeCases.Case9(), new CycleOptions(), stepMinutes: double.MaxValue));
    }
}
