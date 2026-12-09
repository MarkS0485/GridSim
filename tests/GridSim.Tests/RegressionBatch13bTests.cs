using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GridSim.Core.Abstractions;
using GridSim.Core.Analysis;
using GridSim.Core.Events;
using GridSim.Core.IO;
using GridSim.Core.IO.Json.Schema;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Replay;
using GridSim.Core.Scheduling;
using GridSim.Core.Simulation;
using GridSim.Ui.Hosting;
using GridSim.Ui.Models;
using GridSim.Ui.Presentation;
using GridSim.Ui.Settings;
using GridSim.Ui.Tabs.Cycle;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 13b (2026-12-06): the last code-only batch (first-pass findings, the case editor and the script
/// console). Each test names its tracker id. Valid ordinary inputs give what they gave; these are the inputs that used to be
/// refused as something they are not, accepted as something else, or shown as a state they are not in.
/// </summary>
public sealed class RegressionBatch13bTests
{
    // ------------------------------------------------------------------------------------------------ desktop CYCLE tab (#507)

    [Fact]
    public void Bug507_a_stopped_analysis_cycle_is_shown_as_stopped_not_as_the_last_verdict()
    {
        using var svc = new ResidentCycleService(IeeeCases.Case9(), new CycleOptions());
        using var model = new CycleModel(a => a());
        model.Project(svc);
        Assert.Equal("WAITING FOR FIRST CYCLE", model.Hero);   // healthy and nothing completed: as before

        typeof(ResidentCycleService).GetField("_lastError", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(svc, "analysis cycle failed: NullReferenceException: test");
        model.Project(svc);
        Assert.Equal("ANALYSIS CYCLE STOPPED", model.Hero);
        Assert.Contains("analysis cycle failed: NullReferenceException: test", model.Subtitle, StringComparison.Ordinal);
        Assert.Contains("no cycle completed", model.Subtitle, StringComparison.Ordinal);
        Assert.Equal("not analysed: the cycle stopped", model.Worst);
    }

    // ------------------------------------------------------------------------------------------------ DC, order-zero B' (#508)

    private static GridModel OneBus() => new()
    {
        BaseMva = 100,
        Buses = new[] { new Bus(1, BusType.Slack, Pd: 10) },
        Generators = new[] { new Generator(1, Pg: 10) },
        Branches = Array.Empty<Branch>(),
    };

    [Fact]
    public void Bug508_a_single_bus_dc_case_has_the_trivial_solution_not_a_singular_network()
    {
        GridModel m = OneBus();
        DistributionFactors df = DistributionFactors.Build(m);
        Assert.Equal(1, df.SlackBusId);

        DcPowerFlowResult r = DcPowerFlow.Solve(m);
        Assert.Equal(new[] { 0.0 }, r.VaDeg);
        Assert.Empty(r.FlowMw);
        DcPowerFlowResult opt = DcPowerFlow.Solve(m, 0.1);
        Assert.Equal(r.VaDeg, opt.VaDeg);

        // The batch gives the single solve's answer for it, beside a model with unknowns.
        IReadOnlyList<DcPowerFlowResult> batch = DcPowerFlow.SolveBatch(new[] { m, IeeeCases.Case9() });
        Assert.Equal(r.VaDeg, batch[0].VaDeg);
        Assert.Equal(r.PInjMw, batch[0].PInjMw);
        Assert.Equal(DcPowerFlow.Solve(IeeeCases.Case9()).VaDeg, batch[1].VaDeg);
    }

    // ------------------------------------------------------------------------------------------------ bridge PLAY after a fault (#514)

    private static SimFrame Case9Frame()
    {
        GridModel m = IeeeCases.Case9();
        (IPowerFlowSolver pf, _, _) = SolverSelector.Create(SolverKind.Auto, m);
        PowerFlowResult r = pf.Solve(m);
        return new SimFrame(m, r, 0, 0, 50, r.PInjMw.Where(p => p > 0).Sum(), m.Buses.Sum(b => b.Pd));
    }

    private static void SetField(object o, string name, object? value) =>
        o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(o, value);

    [Fact]
    public void Bug514_play_and_return_to_live_after_a_fault_keep_the_fault_on_the_pill()
    {
        var display = new CountingDisplay();
        var feed = new StatusFeed();
        var session = new BridgeSession(new AppSettings(), display) { Feed = feed };
        // The fields the receive-loop fault handler leaves: the cached frame kept for the held display, faulted, not live.
        SetField(session, "_lastLive", Case9Frame());
        SetField(session, "_bridgeFaulted", true);
        SetField(session, "_bridgeLive", false);
        SetField(session, "_faultPill", "BRIDGE FAULT  *  disconnected  *  right-click the map to reconnect");

        session.SetPaused(true);
        session.SetPaused(false);
        Assert.True(session.IsFaulted);
        Assert.False(session.IsLive);
        Assert.Equal(0, display.Rendered);
        Assert.Equal("BRIDGE FAULT  *  disconnected  *  right-click the map to reconnect", feed.BridgeStatus);

        session.ReturnToLive();
        Assert.False(session.IsLive);
        Assert.Equal(0, display.Rendered);
        Assert.Equal("BRIDGE FAULT  *  disconnected  *  right-click the map to reconnect", feed.BridgeStatus);
    }

    private sealed class CountingDisplay : IBridgeDisplay
    {
        public int Rendered { get; private set; }

        public void Post(Action action) => action();

        public bool RenderFrame(SimFrame frame) { Rendered++; return true; }

        public void ShowTopology(GridModel model) { }

        public void SetOverlay(IReadOnlyDictionary<int, double>? conditionByBus, IReadOnlyDictionary<string, double>? stressByBranch) { }

        public void ClearCurrentFrame() { }

        public void PausedChanged(bool paused) { }

        public SimFrame? CurrentFrame => null;

        public int HostTick => 0;

        public Task ReconnectAsync(ModelSource source) => Task.CompletedTask;
    }

    private sealed class StatusFeed : IBridgeFeed
    {
        public string BridgeStatus { get; private set; } = "";

        public string Clock => "00:00";

        public string Status { get; set; } = "";

        public void Log(string time, string line) { }

        public void AddAlarm(string text, UiColour colour) { }

        public void SetBridgeStatus(string text, UiColour colour) => BridgeStatus = text;

        public void UpdateHud(double? inertiaMwS, double? conditionIndex, double? rocofHeadroomHzS) { }

        public void UpdateMarketData(BridgeProtocol.OperatorBlock? op, BridgeProtocol.MarketBlock? mk, DateTime? tickUtc) { }

        public void MarkStreamLost(string reason) { }

        public void ShowQueryResult(QueryResult qr, string title, bool hasOverlay, bool solveNotConverged) { }

        public void ClearQueryResult() { }

        public void ShowBridgeHint() { }

        public void ClearSelection() { }

        public void ModelChanged() { }
    }

    // ------------------------------------------------------------------------------------------------ schema integers (#515)

    [Theory]
    [InlineData("1", true)]
    [InlineData("-3", true)]
    [InlineData("1.0", true)]
    [InlineData("1.50e1", true)]
    [InlineData("2e3", true)]
    [InlineData("100e-2", true)]
    [InlineData("0.0", true)]
    [InlineData("1.5", false)]
    [InlineData("15e-1", false)]
    [InlineData("1.00000000000000001", false)]
    [InlineData("0.99999999999999999", false)]
    [InlineData("-2.0000000000000000001E0", false)]
    public void Bug515_an_integer_is_judged_on_the_literal_as_written(string literal, bool integral)
    {
        using JsonDocument doc = JsonDocument.Parse(literal);
        Assert.Equal(integral, SchemaValidator.IsIntegral(doc.RootElement));
        Assert.Equal(integral, SchemaValidator.LiteralIsWhole(literal));
    }

    // ------------------------------------------------------------------------------------------------ replay trace repeats (#524)

    [Fact]
    public void Bug524_a_trace_row_that_repeats_a_time_is_refused_before_it_is_interpolated()
    {
        string dir = TestTemp.Under("gridsim-13b-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string trace = Path.Combine(dir, "trace.csv");
        File.WriteAllText(trace, "dtm,f\n2019-08-09 16:52:00,50.0\n2019-08-09 16:52:00,49.9\n2019-08-09 16:52:01,49.8\n");
        GridEvent ev = EventCatalog.Builtin()[0];
        ev = ev with { Outcome = ev.Outcome with { NesoTraceCsvPath = trace } };
        var ex = Assert.Throws<InvalidDataException>(() => ReplayValidator.Validate(ev));
        Assert.Contains("repeats the time of row 0", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ gridsim-script (#829 #830 #1399)

    private static string Configuration() =>
        AppContext.BaseDirectory.Replace('\\', '/').Contains("/bin/Release/", StringComparison.Ordinal) ? "Release" : "Debug";

    private static CliProcess.Result Script(params string[] args)
    {
        string dll = Path.Combine(CliProcess.Root(), "src", "GridSim.Scripting.Console", "bin", Configuration(), "net10.0", "gridsim-script.dll");
        Assert.True(File.Exists(dll), $"{dll} is missing; build the solution first");
        string? host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        return CliProcess.Run(string.IsNullOrWhiteSpace(host) ? "dotnet" : host, new[] { dll }.Concat(args).ToArray());
    }

    private static string NewDir()
    {
        string dir = TestTemp.Under("gridsim-13b-script-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Bug1399_a_known_switch_in_an_option_value_slot_is_a_missing_value()
    {
        string dir = NewDir();
        string script = Path.Combine(dir, "a.gss");
        File.WriteAllText(script, "GRAMMAR 1\nLET a = 1 MW\n");

        CliProcess.Result r = Script("run", script, "--record", "--confine");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--record needs a value", r.StdErr, StringComparison.Ordinal);

        r = Script("repl", "--base-dir", "--confine");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--base-dir needs a value", r.StdErr, StringComparison.Ordinal);

        r = Script("repl", "--record-dir", "--confine");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--record-dir needs a value", r.StdErr, StringComparison.Ordinal);

        // Given properly, the same switches still run.
        string record = Path.Combine(dir, "run.json");
        r = Script("run", script, "--record", record, "--confine");
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.True(File.Exists(record));
    }

    [Fact]
    public void Bug830_the_run_record_never_replaces_the_script_or_a_file_it_read()
    {
        string dir = NewDir();
        string script = Path.Combine(dir, "a.gss");
        File.WriteAllText(script, "GRAMMAR 1\nLOAD CASE \"case9.m\" FREQUENCY 60 HZ\n");
        string caseFile = Path.Combine(dir, "case9.m");
        File.Copy(Path.Combine(CliProcess.Root(), "data", "matpower", "lib", "case9.m"), caseFile);
        byte[] scriptBytes = File.ReadAllBytes(script), caseBytes = File.ReadAllBytes(caseFile);

        CliProcess.Result r = Script("run", script, "--record", script);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("is the script itself", r.StdErr, StringComparison.Ordinal);
        Assert.Equal(scriptBytes, File.ReadAllBytes(script));

        r = Script("run", script, "--record", caseFile);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("is the input \"case9.m\"", r.StdErr, StringComparison.Ordinal);
        Assert.Equal(caseBytes, File.ReadAllBytes(caseFile));

        string record = Path.Combine(dir, "a.run.json");
        r = Script("run", script, "--record", record);
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.Contains("\"schema\": \"gridsim-script-run/1\"", File.ReadAllText(record), StringComparison.Ordinal);
    }

    [Fact]
    public void Bug829_a_session_started_in_a_second_whose_name_is_taken_records_under_a_suffixed_name()
    {
        string dir = NewDir();
        string sessions = Path.Combine(dir, "sessions");
        Directory.CreateDirectory(sessions);
        // Another session holds the name of every second from just before now to two minutes on.
        DateTime now = DateTime.UtcNow;
        for (int s = -2; s <= 120; s++)
            File.WriteAllText(Path.Combine(sessions, $"session-{now.AddSeconds(s).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.gss"), "taken\n");

        CliProcess.Result r = Script("repl", "--base-dir", dir, "--record-dir", sessions);
        Assert.True(r.ExitCode == 0, r.ToString());
        string mine = Assert.Single(Directory.GetFiles(sessions, "session-*-2.gss"));
        Assert.Contains(mine, r.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.ChangeExtension(mine, ".run.json")));
    }
}
