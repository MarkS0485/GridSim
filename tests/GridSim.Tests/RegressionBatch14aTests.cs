using GridSim.Core.Compliance.GridCode;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Events;
using GridSim.Core.Harmonics.Planning;
using GridSim.Core.Layout;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Synthetic;
using GridSim.Ui.Commands;
using GridSim.Ui.Tabs.AuditLog;
using GridSim.Web.Model;
using GridSim.Web.Realtime;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 14a (2026-12-06): synthetic GB scale, the layout tier table, the UI command and web catalog
/// collections, event loss magnitudes, the grid-code Vctrl oscillation window and FRT recovery window, the realtime feed's
/// skipped-file reasons and the audit-log picker. Each test names its tracker id. Valid ordinary inputs give what they gave.
/// </summary>
public sealed class RegressionBatch14aTests
{
    // ------------------------------------------------------------------------------------------------ synthetic GB (#966)

    [Fact]
    public void Bug966_a_scale_whose_secondary_count_overflows_is_refused()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticGb.Build(new SyntheticGb.Options { Scale = 1e9 }));
        Assert.Contains("too large", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ immutability (#669, #685, #833)

    [Fact]
    public void Bug669_the_tier_table_is_read_only()
    {
        Assert.Equal(new[] { 400.0, 275.0, 132.0, 33.0, 11.0 }, TopologyTiers.TierKv.ToArray());
        Assert.True(((ICollection<double>)TopologyTiers.TierKv).IsReadOnly);
    }

    [Fact]
    public void Bug685_command_collections_cannot_be_cast_back_and_edited()
    {
        var r = new CommandRegistry();
        Assert.IsNotType<List<AppCommand>>(r.Commands);
        Assert.IsNotType<string[]>(CommandGesture.Modifiers);
        Assert.IsNotType<string[]>(CommandGesture.NamedKeys);
        Assert.Equal(new[] { "Ctrl", "Shift", "Alt" }, CommandGesture.Modifiers);
    }

    [Fact]
    public void Bug833_the_case_catalog_publishes_read_only_lists()
    {
        string baseDir = TestTemp.Under("gridsim-14a-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);
        try
        {
            var catalog = new CaseCatalog(baseDir);
            Assert.IsNotType<List<CaseEntry>>(catalog.Entries);
            Assert.IsNotType<List<CaseEntry>>(catalog.EntriesFor(GridSim.Core.Security.OperationRole.Viewer));
            Assert.IsNotType<List<CaseEntry>>(catalog.EntriesFor(GridSim.Core.Security.OperationRole.Operator));
            Assert.IsNotType<List<string>>(catalog.SkippedFolders);
            Assert.Contains(catalog.Entries, e => e.Id == "case9");
        }
        finally { Directory.Delete(baseDir, recursive: true); }
    }

    // ------------------------------------------------------------------------------------------------ event losses (#931)

    [Fact]
    public void Bug931_a_restoration_step_is_not_counted_as_a_loss()
    {
        GridEvent ev = EventCatalog.Builtin()[0] with
        {
            Losses = new[]
            {
                new PowerStep(0.5, -1000.0, "trip", ProvenanceTag.Recorded),
                new PowerStep(1.0, 1500.0, "restoration", ProvenanceTag.Recorded),
            },
        };
        Assert.Equal(1000.0, ev.TotalLossMw);
        Assert.Equal(1000.0, ev.LargestSingleLossMw());
        Assert.Equal(1000.0, ev.RocofSettingLossMw());

        // An event of losses only gives exactly what it gave: the magnitudes of its steps.
        GridEvent lossesOnly = ev with { Losses = new[] { new PowerStep(0.5, -700.25, "a", ProvenanceTag.Recorded), new PowerStep(2.0, -300.5, "b", ProvenanceTag.Recorded) } };
        Assert.Equal(700.25 + 300.5, lossesOnly.TotalLossMw);
        Assert.Equal(700.25, lossesOnly.LargestSingleLossMw());
    }

    // ------------------------------------------------------------------------------------------------ Vctrl oscillation (#798)

    [Fact]
    public void Bug798_an_undersampled_oscillation_window_is_not_evaluated()
    {
        GridCodeExtRequirementSet ext = GridCodeExtRequirements.LoadGb();
        // One sample inside the 5 s window after 90 % is reached (at 1.1 s); the run still extends past the window.
        double[] t = { 0.0, 0.9, 1.0, 1.1, 10.0 };
        double[] q = { 0.0, 0.0, 0.0, 100.0, 100.0 };
        IReadOnlyList<GridCodeCheckResult> rows = StepResponseChecks.JudgeVctrl(ext.Vctrl, t, q, 1.0, false, 100.0, -100.0);
        GridCodeCheckResult osc = Assert.Single(rows, r => r.Case == "oscillation");
        Assert.Equal(RuleOutcome.NotEvaluated, osc.Outcome);
        Assert.Contains("fewer than three samples", osc.Reason, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ FRT recovery window (#559)

    [Fact]
    public void Bug559_an_frt_run_that_ends_before_the_recovery_window_does_not_pass()
    {
        // Rc5Fix4GridCodeTests' single machine on an infinite bus (H = 10 rides through and passes on the default
        // horizon); here the run stops at 1 s, before Trec3 + 1 s after inception.
        var buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pv, BaseKv: 132) };
        var gens = new[]
        {
            new Generator(1, 0.0, MBase: 100, H: 1e6, SubtransientXdPu: 0.1, Name: "grid"),
            new Generator(2, 50.0, MBase: 100, H: 10.0, Pmax: 50, SubtransientXdPu: 0.1, Name: "unit"),
        };
        var model = new GridModel { BaseMva = 100, Buses = buses, Generators = gens, Branches = new[] { new Branch(1, 2, 0.0, 0.2) } };
        Assert.True(new NewtonRaphsonPowerFlow().Solve(model).Converged);
        var request = new GridCodeRequest
        {
            Label = "14a", Code = "gb-ecc", ModuleType = ModuleType.D, Technology = GridCodeTechnology.Synchronous, ConnectionKv = 132,
            Model = model, Data = new[] { Gencls.Data(1e6, 0.0, 0.1), Gencls.Data(10.0, 0.0, 0.1) },
            UnitIndex = 1, PccBus = 2, PlantBuses = Array.Empty<int>(),
            Checks = new GridCodeCheckRequest[] { new FrtEnvelopeRequest(new FrtFault(AtSeconds: 0.1), DurationSeconds: 1.0) },
        };
        GridCodeResult res = GridCodeStudy.Run(request);
        GridCodeCheckResult r = Assert.Single(res.Checks);
        Assert.Equal(RuleOutcome.NotEvaluated, r.Outcome);
        Assert.Contains("the recovery window needs", r.Reason, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ realtime feed (#687)

    [Fact]
    public void Bug687_a_skipped_file_reason_does_not_carry_the_server_path()
    {
        string dir = TestTemp.Under("gridsim-14a-secret-folder");
        string file = Path.Combine(dir, "w1.json");
        string io = ReplayDirectoryWindowFeed.SkipReason(new IOException($"The process cannot access the file '{file}'."), file);
        Assert.DoesNotContain("secret-folder", io, StringComparison.Ordinal);
        Assert.Contains("could not be read (IOException)", io, StringComparison.Ordinal);

        string bad = ReplayDirectoryWindowFeed.SkipReason(new InvalidDataException($"{Path.GetFullPath(file)}: measurement set timestamp is in the future"), file);
        Assert.DoesNotContain("secret-folder", bad, StringComparison.Ordinal);
        Assert.Equal("w1.json: measurement set timestamp is in the future", bad);

        // A message with no path keeps its words exactly.
        Assert.Equal("carries no timestamp", ReplayDirectoryWindowFeed.SkipReason(new InvalidDataException("carries no timestamp"), file));
    }

    // ------------------------------------------------------------------------------------------------ audit-log picker (#935)

    [Fact]
    public async Task Bug935_a_picker_refusal_is_a_verdict_not_an_escaping_exception()
    {
        var model = new AuditLogModel();
        await model.OpenAsync(() => Task.FromException<string?>(new InvalidOperationException("log.jsonl is not a file on this computer.")));
        Assert.Contains("not a file on this computer", model.Verdict, StringComparison.Ordinal);
        Assert.Equal(AuditVerdictTone.Failed, model.Tone);
    }
}
