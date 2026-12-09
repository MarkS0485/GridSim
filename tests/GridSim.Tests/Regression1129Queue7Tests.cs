using System.Text.Json;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, pass 7). Each test fails without its fix.
/// </summary>
public sealed class Regression1129Queue7Tests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-q7-" + Guid.NewGuid().ToString("N"));

    public Regression1129Queue7Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    // #438: modal-full opened machines.json through SideFile.OpenRead only, which follows any link; a link in the --models
    // folder to a device or network path is now refused before it is opened. On Windows a link needs a privilege the test
    // may not have; then nothing is checked there (the Linux run covers the rule).
    [Fact]
    public void Bug438_modal_full_refuses_a_machines_link_to_a_device_or_network_path()
    {
        string models = P("models");
        Directory.CreateDirectory(models);
        try { File.CreateSymbolicLink(Path.Combine(models, "machines.json"), OperatingSystem.IsWindows() ? @"\\host\share\machines.json" : "/dev/zero"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.True(OperatingSystem.IsWindows(), "a link could not be made: " + ex.Message);
            return;
        }
        CliProcess.Result r = CliProcess.RunBuilt("modal-full", "case9", "--models", models);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("network or device path", r.StdErr, StringComparison.Ordinal);
    }

    private const string PartitionStudy = """
        {
          "schema": "gridsim-emt-partition/1",
          "time_step_s": 5e-5,
          "duration_s": 0.01,
          "sources": [ { "name": "ea", "node": "a1", "r_ohm": 0.5, "amplitude_v": 9000, "frequency_hz": 50 } ],
          "branches": [ { "name": "la", "kind": "series-rl", "from": "a1", "to": "gnd", "r_ohm": 5, "l_h": 0.02 } ],
          "outputs": [ { "name": "va", "kind": "voltage", "target": "TARGET" } ]
        }
        """;

    // #439: emt-partition read an output target with Str, so a voltage target 'GND' escaped the ground-word check that every
    // node name gets (it was reported as a missing node).
    [Theory]
    [InlineData("GND")]
    [InlineData("Ground")]
    public void Bug439_emt_partition_voltage_target_ground_word_is_checked(string target)
    {
        string file = P("partition.json");
        File.WriteAllText(file, PartitionStudy.Replace("TARGET", target, StringComparison.Ordinal));
        CliProcess.Result r = CliProcess.RunBuilt("emt-partition", file);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("ground is written 'gnd' or 'ground'", r.StdErr, StringComparison.Ordinal);
    }

    // cli-b-009 (#121): breaking-change validate named each re-run's scratch folder after the entry's seq only, so two
    // journal lines with one seq (a copied line) shared one folder. Each now has its own.
    [Fact]
    public void Cli_b_009_two_journal_lines_with_one_seq_get_their_own_scratch_folders()
    {
        string work = P("work");
        Directory.CreateDirectory(work);
        string journal = P(Path.Combine("j", "journal.jsonl"));
        Assert.Equal(0, JournalTestSupport.Run(work, "--journal", journal, "pf", "case9", "--json", "pf.json").ExitCode);
        JournalTestSupport.FromAnotherBuild(journal);
        string line = File.ReadAllLines(journal).Single(l => l.Length > 0);
        File.AppendAllText(journal, line + "\n");
        string scratch = P("scr");
        CliProcess.Result r = JournalTestSupport.Run(_dir, "breaking-change", "validate", "--journal", journal, "--scratch", scratch, "--keep-scratch", "--parallel", "1");
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.True(Directory.Exists(Path.Combine(scratch, "1-0")), r.ToString());
        Assert.True(Directory.Exists(Path.Combine(scratch, "1-1")), r.ToString());
        Assert.False(Directory.Exists(Path.Combine(scratch, "1")), r.ToString());
    }

    // cli-c-018 (#281): the early-verb block took --frequency-hz before dynamics-study saw it, so its refusal never fired
    // (the flag was silently ignored); the usage line left out three of the verb's options.
    [Theory]
    [InlineData("--frequency-hz", "50")]
    [InlineData("--frequency-hz=60", null)]
    public void Cli_c_018_dynamics_study_refuses_frequency_hz(string flag, string? value)
    {
        var args = new List<string> { "dynamics-study", P("missing.json"), flag };
        if (value is not null) args.Add(value);
        CliProcess.Result r = CliProcess.RunBuilt(args.ToArray());
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--frequency-hz would change how the RAW case is read", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_c_018_dynamics_study_usage_names_every_option()
    {
        CliProcess.Result r = CliProcess.RunBuilt("dynamics-study", P("missing.json"), "--bogus", "x");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("[--unit-protection <file>] [--model-assignments <file> [--model-plugins <file>]]", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-007 (#253): bench --estimate dropped a positional that is not a JSON case folder and ran the --cases list.
    [Theory]
    [InlineData("case14")]
    [InlineData("no-such-folder")]
    public void Cli_c_007_bench_estimate_refuses_a_positional_that_is_not_a_case_folder(string positional)
    {
        CliProcess.Result r = JournalTestSupport.Run(_dir, "bench", "--estimate", "--runs", "1", "--cases", "case14", positional);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"'{positional}' is not a JSON case folder", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-008 (#254): stress took a zero or negative --from, a --step that repeats load points after rounding and an
    // unbounded point count; chain took any --ramp-pct and ignored it outside --mode ramp.
    [Theory]
    [InlineData("stress", "case9", "--from", "0", "--to", "1")]
    [InlineData("stress", "case9", "--from", "-0.5", "--to", "1")]
    [InlineData("stress", "case9", "--from", "1", "--to", "1.1", "--step", "0.00001")]
    [InlineData("stress", "case9", "--from", "1", "--to", "100", "--step", "0.0001")]
    [InlineData("chain", "case9", "--steps", "2", "--ramp-pct", "5")]
    [InlineData("chain", "case9", "--steps", "2", "--mode", "daily", "--ramp-pct", "5")]
    [InlineData("chain", "case9", "--steps", "4", "--mode", "ramp", "--ramp-pct", "-50")]
    public void Cli_c_008_stress_and_chain_refuse_bad_load_flags(params string[] args)
    {
        CliProcess.Result r = JournalTestSupport.Run(_dir, args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.False(Directory.Exists(Path.Combine(_dir, "results")), r.ToString());
    }

    // cli-c-012 (#270): the half-inertia line always runs the plain lumped swing; after an --asset-dynamics run it now says
    // so. A plain lumped trip prints the line as before.
    [Fact]
    public void Cli_c_012_trip_half_inertia_line_names_its_model_after_an_asset_run()
    {
        CliProcess.Result assets = CliProcess.RunBuilt("trip", "--dir", Path.Combine(CliProcess.Root(), "data", "gb-synthetic"), "--asset-dynamics");
        Assert.True(assets.ExitCode == 0, assets.ToString());
        Assert.Contains("), plain lumped swing (no asset fleet, no speed domains; not the model above): RoCoF", assets.StdOut, StringComparison.Ordinal);
        CliProcess.Result plain = CliProcess.RunBuilt("trip", "case9");
        Assert.True(plain.ExitCode == 0, plain.ToString());
        Assert.Contains("...at HALF the inertia (", plain.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("plain lumped swing", plain.StdOut, StringComparison.Ordinal);
    }

    // cli-c-023 (#287): hosting refused bad flag values only in Core after the case load (exit 1), and never checked
    // --reverse-allowance-mw. They are usage errors before the load.
    [Theory]
    [InlineData("--max-mw", "0", "--max-mw must be above 0")]
    [InlineData("--tolerance-mw", "20", "--tolerance-mw must be below --max-mw")]
    [InlineData("--mva-per-mw", "0.5", "--mva-per-mw must be at least 1")]
    [InlineData("--load-pf", "2", "--load-pf must be in (0, 1]")]
    [InlineData("--allowed-violation-s", "-1", "--allowed-violation-s must be 0 or more")]
    [InlineData("--tap-increase-pct", "-1", "--tap-increase-pct must be 0 or more")]
    [InlineData("--snapshots", "-1:1", "--snapshots multipliers must be finite and 0 or more")]
    [InlineData("--reverse-allowance-mw", "-1", "--reverse-allowance-mw must be 0 or more")]
    public void Cli_c_023_hosting_refuses_bad_flag_values_before_the_load(string flag, string value, string expected)
    {
        var args = new List<string> { "hosting", "case33bw.m", flag, value };
        if (flag == "--tolerance-mw") args.AddRange(["--max-mw", "10"]);
        CliProcess.Result r = CliProcess.RunBuilt(args.ToArray());
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: hosting: " + expected, r.StdErr, StringComparison.Ordinal);
    }

    // final-021 (#408): with --post-fault-rating the outage_details table was created first, so --csv <file> held it and the
    // outages table moved to <stem>-outages.csv. The named file is the outages table whatever the flags.
    [Fact]
    public void Final_021_nminus1_csv_main_table_is_outages_with_a_post_fault_rating()
    {
        string csv = P("n1.csv");
        CliProcess.Result r = CliProcess.RunBuilt("nminus1", "case9", "--post-fault-rating", "B", "--csv", csv);
        Assert.True(r.ExitCode is 0 or 3, r.ToString());
        Assert.StartsWith("outage,status,", File.ReadAllLines(csv)[0], StringComparison.Ordinal);
        Assert.True(File.Exists(P("n1-outage_details.csv")), r.ToString());
        Assert.False(File.Exists(P("n1-outages.csv")), r.ToString());
    }

    // final-022 (#409): screen --csv wrote True/False and numbers rounded to F1..F4; it now writes the CLI's CSV conventions
    // (lower-case booleans, round-trip numbers).
    [Fact]
    public void Final_022_screen_csv_uses_lower_case_booleans_and_round_trip_numbers()
    {
        string csv = P("screen.csv");
        CliProcess.Result r = CliProcess.RunBuilt("screen", "uk", "--csv", csv);
        Assert.True(r.ExitCode is 0 or 3, r.ToString());
        string[] rows = File.ReadAllLines(csv);
        Assert.True(rows.Length > 1, r.ToString());
        foreach (string row in rows.Skip(1))
        {
            string[] cells = row.Split(',');
            for (int c = cells.Length - 3; c < cells.Length; c++) Assert.True(cells[c] is "true" or "false", row);
            double rocof = double.Parse(cells[^5], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(cells[^5], rocof.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private const string OneRelay = """
    { "manifestVersion": "gridsim-devices/1", "devices": [
      { "id": "R2", "type": "relay", "branch": { "index": 1, "from": 4, "to": 5, "end": "from" },
        "shots": [ { "curve": "ieee-vi", "pickupA": 50, "timeDial": 0.1 } ] } ] }
    """;

    // cli-c-026 (#294): sc-trace checked neither --fraction against [0, 1] nor --branch against the case; protection-eval
    // and fault-line do (exit 2).
    [Theory]
    [InlineData("--branch", "0", "--fraction", "1.5", "--fraction expected a number in [0, 1]")]
    [InlineData("--branch", "99", "--fraction", "0.5", "--branch 99: case")]
    public void Cli_c_026_sc_trace_checks_fraction_and_branch(string f1, string v1, string f2, string v2, string expected)
    {
        string dev = P("devices.json");
        File.WriteAllText(dev, OneRelay);
        CliProcess.Result r = CliProcess.RunBuilt("sc-trace", "case9", "--devices", dev, f1, v1, f2, v2);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains(expected, r.StdErr, StringComparison.Ordinal);
    }

    // studies-023 (#387): an IEC 61400 number error named only the unit ('iec61400[0]: tufilt must be ...'), not which of
    // measurement.tufilt and protection.tufilt was wrong.
    [Fact]
    public void Studies023_iec61400_number_errors_name_the_sub_object()
    {
        var member = (Dictionary<string, object>)Rc5Wp23Iec61400Tests.StudyMember("4A", withMechanical: false);
        member["measurement"] = new { tufilt = "x", tpfilt = 0.01, tqfilt = 0.01 };
        JsonElement e = JsonDocument.Parse(JsonSerializer.Serialize(member)).RootElement;
        var ex = Assert.Throws<InvalidDataException>(() => GridSim.Core.Analysis.DynamicsStudy.Iec61400StudyFile.Unit(e, "iec61400[0]"));
        Assert.Contains("iec61400[0].measurement: tufilt must be a finite number", ex.Message, StringComparison.Ordinal);
    }

    // corerest-027 (#223): CaseEditor.Set relied on GridModel.Validate, which does not check a negative tap or rating, a
    // machine base at or below 0, or pmin above pmax; its own contract says such values are refused.
    [Fact]
    public void Corerest027_case_editor_refuses_out_of_range_values()
    {
        GridSim.Core.Model.GridModel m = GridSim.Core.IO.Matpower.MatpowerParser.Parse(
            File.ReadAllText(Path.Combine(CliProcess.Root(), "data", "matpower", "lib", "case9.m")), "case9");
        var ed = new GridSim.Core.Api.CaseEditor(m);
        Assert.Throws<GridSim.Core.Api.CaseEditException>(() => ed.Set(GridSim.Core.Api.ElementKind.Branch, "1-4", [new("tap", -1.0)]));
        Assert.Throws<GridSim.Core.Api.CaseEditException>(() => ed.Set(GridSim.Core.Api.ElementKind.Branch, "1-4", [new("rate_a", -5.0)]));
        Assert.Throws<GridSim.Core.Api.CaseEditException>(() => ed.Set(GridSim.Core.Api.ElementKind.Generator, "G1", [new("mbase", 0.0)]));
        Assert.Throws<GridSim.Core.Api.CaseEditException>(() => ed.Set(GridSim.Core.Api.ElementKind.Generator, "G1", [new("pmin", 300.0)]));
        Assert.Equal(0, ed.Revision);
        // Both limits moved in one write: judged after both are applied.
        Assert.Equal(1, ed.Set(GridSim.Core.Api.ElementKind.Generator, "G1", [new("pmin", 300.0), new("pmax", 500.0)]));
    }

    // final-011 (#398): asset class parameter VALUES were never checked: a negative headroom fraction forced a standing
    // injection (or made Math.Clamp throw mid-run) and socMin above socMax froze the store silently.
    [Theory]
    [InlineData("headroomUpFraction", -0.1, "socMin", 0.0)]
    [InlineData("headroomDownFraction", 1.5, "socMin", 0.0)]
    [InlineData("socMin", 0.8, "socMax", 0.2)]
    public void Final_011_asset_class_fractions_are_checked(string k1, double v1, string k2, double v2)
    {
        var prov = new Dictionary<string, GridSim.Core.Assets.AssetClassProvenance>
        {
            [GridSim.Core.Assets.AssetClass.DefaultKey] = new(GridSim.Core.Diagnostics.ProvenanceTag.CuratedPlaceholder, "test constants [VERIFY]"),
        };
        var cls = new GridSim.Core.Assets.AssetClass("inv", GridSim.Core.Assets.AssetKind.GridFollowingInverter, "",
            new Dictionary<string, double> { [k1] = v1, [k2] = v2 }, prov);
        var ex = Assert.Throws<InvalidDataException>(() => new GridSim.Core.Assets.AssetClassLibrary(new[] { cls }));
        Assert.Contains("asset class 'inv' sets", ex.Message, StringComparison.Ordinal);
        Assert.True(ex.Message.Contains("a fraction from 0 to 1", StringComparison.Ordinal) || ex.Message.Contains("the store would never move", StringComparison.Ordinal), ex.Message);
    }

    private static (GridSim.Core.Model.GridModel Model, GridSim.Core.Dynamics.Distributed.SpeedDomain[] Domains) TwoUnlocatedDomains()
    {
        var model = new GridSim.Core.Model.GridModel
        {
            BaseMva = 100,
            Buses = new GridSim.Core.Model.Bus[] { new(1, GridSim.Core.Model.BusType.Slack), new(2, GridSim.Core.Model.BusType.Pq) },
            Generators = new GridSim.Core.Model.Generator[] { new(Bus: 1, Pg: 100, MBase: 200, H: 5.0), new(Bus: 2, Pg: 50, MBase: 100, H: 3.0) },
            Branches = new GridSim.Core.Model.Branch[] { new(1, 2, R: 0.0, X: 0.05) },
        };
        var domains = new[]
        {
            new GridSim.Core.Dynamics.Distributed.SpeedDomain(0, 2, 3000, GridSim.Core.Dynamics.Distributed.DomainKind.Synchronous, [0], 1000, 200, 200, 1),
            new GridSim.Core.Dynamics.Distributed.SpeedDomain(1, 4, 1500, GridSim.Core.Dynamics.Distributed.DomainKind.Synchronous, [1], 300, 100, 100, 1),
        };
        return (model, domains);
    }

    // leftovers-011 (#361): DistributedConfig was never judged: Min above Max wave speed threw from Math.Clamp, a band at or
    // below 0 gave infinite delays, and a NaN or negative supplied delay was used silently.
    [Fact]
    public void Leftovers011_distributed_config_is_judged_before_use()
    {
        (var model, var domains) = TwoUnlocatedDomains();
        var on = new GridSim.Core.Dynamics.Distributed.DistributedConfig { EnablePropagation = true };
        Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Distributed.PropagationDelay.ComputeWithLocation(model, domains,
            on with { MinWaveSpeedKmPerS = 2000, MaxWaveSpeedKmPerS = 1000 }));
        Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Distributed.PropagationDelay.ComputeWithLocation(model, domains,
            on with { MinWaveSpeedKmPerS = 0 }));
        Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Distributed.PropagationDelay.ComputeWithLocation(model, domains,
            on with { ProvidedTauSeconds = new Dictionary<(int, int), double> { [(1, 2)] = double.NaN } }));
    }

    // dynamics3-011 (#338): with fewer than two located domains every delay was 0, even the ones supplied in
    // ProvidedTauSeconds ('a supplied tau needs no position').
    [Fact]
    public void Dynamics3_011_supplied_delays_apply_without_positions()
    {
        (var model, var domains) = TwoUnlocatedDomains();
        var cfg = new GridSim.Core.Dynamics.Distributed.DistributedConfig
        {
            EnablePropagation = true,
            ProvidedTauSeconds = new Dictionary<(int, int), double> { [(1, 2)] = 0.25 },
        };
        (double[,] tau, _, double maxDelay, _) = GridSim.Core.Dynamics.Distributed.PropagationDelay.ComputeWithLocation(model, domains, cfg);
        Assert.Equal(0.25, tau[0, 1]);
        Assert.Equal(0.25, tau[1, 0]);
        Assert.Equal(0.25, maxDelay);
        // Without supplied delays nothing changes: no geography, no propagation.
        (double[,] none, double v, double max0, _) = GridSim.Core.Dynamics.Distributed.PropagationDelay.ComputeWithLocation(model, domains, cfg with { ProvidedTauSeconds = null });
        Assert.Equal(0.0, none[0, 1]);
        Assert.Equal(0.0, v);
        Assert.Equal(0.0, max0);
    }

    // dynamics-002 (#81): a node-voltage probe on ground was refused with two or more partitions ('exists in more than one
    // partition'); the single-partition solver accepts it and reads 0.
    [Fact]
    public void Dynamics002_a_ground_probe_reads_zero_in_a_partitioned_run()
    {
        var m = GridSim.Core.Dynamics.Emt.Partition.PartitionedModel.Create(["P", "Q"], false);
        int a = m.Node("P", "a"), b = m.Node("Q", "b");
        m.Add("P", new GridSim.Core.Dynamics.Emt.Nodal.NodalVoltageSource("E", a, 1.0, t => 1000.0 * Math.Cos(2.0 * Math.PI * 50.0 * t)));
        m.Add("P", GridSim.Core.Dynamics.Emt.Nodal.NodalBranch.Resistor("RP", a, GridSim.Core.Dynamics.Emt.Nodal.NodalNetwork.Ground, 100.0));
        m.Add("Q", GridSim.Core.Dynamics.Emt.Nodal.NodalBranch.Resistor("RQ", b, GridSim.Core.Dynamics.Emt.Nodal.NodalNetwork.Ground, 100.0));
        m.AddLine("L", "P", "a", "Q", "b", 300.0, 1e-3);
        var probes = new[]
        {
            new GridSim.Core.Dynamics.Emt.Nodal.NodalProbe("va", GridSim.Core.Dynamics.Emt.Nodal.NodalProbeKind.NodeVoltage, "P/a"),
            new GridSim.Core.Dynamics.Emt.Nodal.NodalProbe("vg", GridSim.Core.Dynamics.Emt.Nodal.NodalProbeKind.NodeVoltage, "gnd"),
        };
        GridSim.Core.Dynamics.Emt.Partition.PartitionedResult r = GridSim.Core.Dynamics.Emt.Partition.PartitionedEngine.Run(m, 5e-5, 5e-3, probes);
        int g = r.Run.ProbeNames.ToList().IndexOf("vg");
        Assert.True(g >= 0);
        Assert.All(r.Run.Series[g], v => Assert.Equal(0.0, v));
    }

    // dynamics-011 (#127): emt3 accepted a current output on an ideal source (r_ohm 0, l_h 0) and recorded a column of NaN
    // (the ideal source's probe is NaN by design); it is refused.
    [Fact]
    public void Dynamics011_emt3_refuses_a_current_output_on_an_ideal_source()
    {
        var study = new GridSim.Core.Dynamics.Emt.Emt3Study(1e-4, 0.01, 1, 50, GridSim.Core.Dynamics.Emt.IntegrationRule.Trapezoidal,
            GridSim.Core.Dynamics.Emt.Nodal.NodalEventRule.Trapezoidal, new GridSim.Core.Dynamics.Emt.Nodal.NewtonPolicy(),
            ["T"], [new GridSim.Core.Dynamics.Emt.Emt3Source("E", "T", 6600, 50, 0, 0, 0)], [], [], [], [], [], [], [], [],
            [new GridSim.Core.Dynamics.Emt.Emt3Output("ie", "current", "E", "a", "from")],
            [new GridSim.Core.Dynamics.Emt.Emt3Machine("M", "induction", "T", true, 10, 6.6, 50, null,
                new GridSim.Core.Dynamics.Emt.Emt3InductionData(0.02, 0.10, 3.5, 0.02, 0.12, 0.4), null, [], [], 0.0,
                new GridSim.Core.Dynamics.Emt.Emt3LoadTorque(0.8, 2.0))]);
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Emt.Emt3Runner.Run(study));
        Assert.Contains("is an ideal source", ex.Message, StringComparison.Ordinal);
    }

    // dynamics2-012 (#280): emt3 accepted a branch whose two ends are one bus and a shunt with no R, C or L; both did
    // nothing without a word. They are refused.
    [Theory]
    [InlineData("branch")]
    [InlineData("shunt")]
    public void Dynamics2_012_emt3_refuses_degenerate_elements(string which)
    {
        GridSim.Core.Dynamics.Emt.Emt3Branch[] branches = which == "branch"
            ? [new("B", "S", "S", 0.5, 0.01, 1.5, 0.03)] : [new("B", "S", "M", 0.5, 0.01, 1.5, 0.03)];
        GridSim.Core.Dynamics.Emt.Emt3Shunt[] shunts = which == "shunt"
            ? [new("C", "M", 0, 0, 0)] : [new("C", "M", 0, 1e-6, 0)];
        var study = new GridSim.Core.Dynamics.Emt.Emt3Study(1e-4, 0.01, 1, 50, GridSim.Core.Dynamics.Emt.IntegrationRule.Trapezoidal,
            GridSim.Core.Dynamics.Emt.Nodal.NodalEventRule.Trapezoidal, new GridSim.Core.Dynamics.Emt.Nodal.NewtonPolicy(),
            ["S", "M"], [new GridSim.Core.Dynamics.Emt.Emt3Source("E", "S", 11000, 50, 0, 0.1, 0)], branches, shunts, [], [], [], [], [], [],
            [new GridSim.Core.Dynamics.Emt.Emt3Output("vm", "voltage", "M", "a", "from")], []);
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Emt.Emt3Runner.Run(study));
        Assert.Contains(which == "branch" ? "both ends are bus 'S'" : "a shunt needs r_ohm, c_f or l_h above 0", ex.Message, StringComparison.Ordinal);
    }

    // dynamics2-015 (#289): ImpedanceStabilityScan.Run never judged the SCR sweep or the Thevenin shape: ScrMin above
    // ScrMax swept downwards, ScrMin at or below 0 threw mid-sweep, a negative X/R built a capacitive grid.
    [Theory]
    [InlineData(3.0, 10.0, 6.0, 1.0)]
    [InlineData(3.0, 10.0, 0.0, 6.0)]
    [InlineData(3.0, -2.0, 1.0, 6.0)]
    [InlineData(3.0, double.NaN, 1.0, 6.0)]
    public void Dynamics2_015_impedance_scan_judges_the_scr_sweep_and_x_over_r(double scr, double xr, double scrMin, double scrMax)
    {
        var op = new GridSim.Core.Dynamics.Impedance.ConverterOperatingPoint(1.0, 0.0, 1.0, 0.2, 1.0, -0.2);
        var conv = GridSim.Core.Dynamics.Impedance.GridFollowingImpedance.FromParameters(2, op, GridSim.Core.Dynamics.Impedance.ImpedanceModelDetail.PllOuter,
            GridSim.Core.Diagnostics.ProvenanceTag.CuratedPlaceholder, 5.0, 0.707, 0.0);
        var opt = new GridSim.Core.Dynamics.Impedance.ImpedanceStabilityOptions
        {
            FMinHz = 0.1, FMaxHz = 250, PointsPerDecade = 20, F0Hz = 50,
            UseCanonicalThevenin = true, Scr = scr, XOverR = xr, PRatedPu = 1.0, ScrMin = scrMin, ScrMax = scrMax, ScrSteps = 5,
        };
        Assert.Throws<ArgumentException>(() => GridSim.Core.Dynamics.Impedance.ImpedanceStabilityScan.Run(opt, conv));
    }

    // dynamics2-004 (#249): the CCT search never judged onsetSeconds (Study and the event CCT do); a negative onset shifted
    // every trial. The onset is judged with the other search arguments, before anything is solved.
    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    public void Dynamics2_004_cct_search_refuses_a_bad_onset(double onset)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => GridSim.Core.Dynamics.Models.RmsTransientStability.CriticalClearingBracket(
            null!, null!, null!, 1, onsetSeconds: onset));
        Assert.Equal("onsetSeconds", ex.ParamName);
    }

    private sealed class ThrowingExciter : GridSim.Core.Dynamics.Plugins.IUserExciter
    {
        public void Initialize(double efd0) => throw new NotImplementedException("plug-in bug");
        public double EquilibriumErrorPu(double efd0) => throw new NotImplementedException("plug-in bug");
        public double Step(double verr, double speedDev, double dt) => throw new NotImplementedException("plug-in bug");
    }

    private sealed class TestFactory(string id, IReadOnlyList<GridSim.Core.Dynamics.Plugins.PluginParameter> declared, bool throwing = false)
        : GridSim.Core.Dynamics.Plugins.IUserModelFactory
    {
        private int _reads;
        public string Id => _reads++ == 0 ? id : "OTHER_ID";   // answers differently on a second read
        public GridSim.Core.Dynamics.Plugins.UserModelRole Role => GridSim.Core.Dynamics.Plugins.UserModelRole.Exciter;
        public IReadOnlyList<GridSim.Core.Dynamics.Plugins.PluginParameter> Parameters { get; } = declared;
        public object Create(IReadOnlyList<double> parameters) => throwing ? new ThrowingExciter() : new object();
    }

    // dynamics3-010 (#337): an exception of another type from the plug-in's code in the load-time replay escaped raw; it is
    // a PluginRefusedException naming the model and the type.
    [Fact]
    public void Dynamics3_010_a_plug_in_crash_in_the_replay_is_a_refusal()
    {
        var f = new TestFactory("CRASHY", [], throwing: true);
        var def = new GridSim.Core.Dynamics.Plugins.PluginModelDefinition(f, "CRASHY", f.Role, "Fake", "fake.dll", new string('0', 64),
            GridSim.Core.Dynamics.Plugins.PluginContract.Version2);
        var ex = Assert.Throws<GridSim.Core.Dynamics.Plugins.PluginRefusedException>(() => new GridSim.Core.Dynamics.Plugins.PluginModel(def));
        Assert.Contains("plug-in model CRASHY: the replay check failed: NotImplementedException: plug-in bug", ex.Message, StringComparison.Ordinal);
    }

    // leftovers-008 (#358): the definition re-read factory.Id after the loader had checked it; it holds the id the loader read.
    [Fact]
    public void Leftovers008_the_definition_holds_the_id_the_loader_checked()
    {
        var f = new TestFactory("CHECKED", []);
        string read = f.Id;   // the loader's one read
        var def = new GridSim.Core.Dynamics.Plugins.PluginModelDefinition(f, read, f.Role, "Fake", "fake.dll", new string('0', 64),
            GridSim.Core.Dynamics.Plugins.PluginContract.Version2);
        Assert.Equal("CHECKED", def.Id);
    }

    // leftovers-009 (#359): parameter declarations were never judged: a null entry or name escaped as NullReference, a NaN
    // bound disabled the bound, and a name declared twice bound one value to both.
    [Theory]
    [InlineData("null")]
    [InlineData("noname")]
    [InlineData("nan")]
    [InlineData("twice")]
    public void Leftovers009_plug_in_parameter_declarations_are_judged(string bad)
    {
        GridSim.Core.Dynamics.Plugins.PluginParameter[] ps = bad switch
        {
            "null" => [null!],
            "noname" => [new(null!, "pu", 1.0, null, null)],
            "nan" => [new("K", "pu", 1.0, double.NaN, null)],
            _ => [new("K", "pu", 1.0, null, null), new("K", "pu", 2.0, null, null)],
        };
        var f = new TestFactory("DECL", ps);
        Assert.Throws<GridSim.Core.Dynamics.Plugins.PluginRefusedException>(() => new GridSim.Core.Dynamics.Plugins.PluginModelDefinition(
            f, "DECL", f.Role, "Fake", "fake.dll", new string('0', 64), GridSim.Core.Dynamics.Plugins.PluginContract.Version2));
    }

    // leftovers-010 (#360): ModelUnit.ToString wrote s^2 / s^-2, which Parse (no '^' in the grammar) refuses, so a printed
    // unit could not be written back as printed.
    [Theory]
    [InlineData(2, "s*s")]
    [InlineData(3, "s*s*s")]
    [InlineData(-2, "1/s/s")]
    [InlineData(-3, "1/s/s/s")]
    [InlineData(0, "pu")]
    [InlineData(1, "s")]
    [InlineData(-1, "1/s")]
    public void Leftovers010_model_unit_text_parses_back(int exponent, string text)
    {
        var u = new GridSim.Core.Dynamics.UserModels.ModelUnit(exponent);
        Assert.Equal(text, u.ToString());
        Assert.Equal<GridSim.Core.Dynamics.UserModels.ModelUnit?>(u, GridSim.Core.Dynamics.UserModels.ModelUnit.Parse(u.ToString()));
    }

    // protection-013 (#179): EventCatalog.Validate let a response service knee and the outcome's nadir, RoCoF, settle
    // frequency and nadir time through unchecked.
    [Theory]
    [InlineData("knee-fraction")]
    [InlineData("knee-deviation")]
    [InlineData("nadir")]
    [InlineData("rocof")]
    [InlineData("settle")]
    [InlineData("nadir-time")]
    public void Protection013_event_catalog_judges_the_knee_and_the_outcome(string bad)
    {
        var syn = GridSim.Core.Diagnostics.ProvenanceTag.Synthetic;
        var outcome = new GridSim.Core.Events.RecordedOutcome(bad == "rocof" ? double.NaN : -0.25, bad == "nadir" ? double.NaN : 49.3,
            bad == "settle" ? -1.0 : 49.8, 0, null, syn, NadirSeconds: bad == "nadir-time" ? -2.0 : null);
        var service = new GridSim.Core.Events.ResponseService(100, 0.015, 0.5, 1.0, "DC", syn,
            KneeDeviationHz: bad == "knee-deviation" ? double.NaN : 0.2, KneeFraction: bad == "knee-fraction" ? 2.0 : 0.05);
        var ev = new GridSim.Core.Events.GridEvent("e1", "test", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100_000, 30_000,
            [new(1.0, -1000, "x", syn)], [], outcome, syn, ResponseServices: [service]);
        Assert.Throws<InvalidDataException>(() => GridSim.Core.Events.EventCatalog.Validate([ev], new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    // io-021 (#235), io-018 (#224), io-014 (#205): three readers took a key given twice as one of its values (last one
    // wins), and the harmonic measurement set read takenUtc with the permissive DateTime.TryParse.
    [Fact]
    public void Io021_estimate_export_refuses_a_key_given_twice()
    {
        string f = P("export.json");
        File.WriteAllText(f, """{ "schema": "gridsim-estimate-export/1", "estimate": { "converged": true, "converged": false }, "residuals": [] }""");
        Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.EstimateExportResiduals.Load(f));
    }

    [Theory]
    [InlineData("2026-11-01T12:00:00Z", "\"sigma\": 0.01, \"sigma\": 0.02")]
    [InlineData("01/07/2026", "\"sigma\": 0.01")]
    public void Io018_harmonic_measurements_refuse_a_repeated_key_and_a_non_iso_time(string taken, string sigma)
    {
        string f = P("hmeas.json");
        File.WriteAllText(f, "{\"schema\": \"gridsim-harmonic-meas/1\", \"takenUtc\": \"" + taken + "\", \"baseMva\": 100, \"orders\": [ {\"order\": 5, \"candidates\": [3], "
            + "\"voltages\": [ {\"bus\": 3, \"re\": 0.01, \"im\": 0.0, " + sigma + "} ] } ] }");
        Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.HarmonicMeasurementSet.Load(f, new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Io014_pypsa_boundaries_refuse_a_key_given_twice()
    {
        string f = P("boundaries.json");
        File.WriteAllText(f, """[ { "name": "B1", "limitMw": 100, "limitMw": 200, "branches": [ { "branch": "L1", "direction": 1 } ] } ]""");
        Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.PyPsa.PypsaGbReduced.ReadBoundaries(f, new HashSet<string>(StringComparer.Ordinal) { "L1" }));
    }

    // io3-010 (#332): a template revision above 2^31 - 1 saturated in an int cast, so distinct revisions collided; it is
    // refused naming the template.
    [Fact]
    public void Io3_010_a_template_revision_above_int_max_is_refused()
    {
        string data = P("data"), caseDir = P("case");
        Directory.CreateDirectory(Path.Combine(data, "lib"));
        Directory.CreateDirectory(caseDir);
        File.WriteAllText(Path.Combine(data, "lib", "a.library.json"), """
            { "schema": "gridsim-library/2", "templates": [
              { "id": "gridsim.test.big", "rev": 3000000000, "kind": "gridFollowingInverter", "status": "active", "title": "big",
                "params": { "deadbandHz": 0.015, "droopGainMwPerHzPerMw": 2.0 },
                "provenance": { "_default": { "tag": "Synthetic", "note": "test fixture" } } } ] }
            """);
        File.WriteAllText(Path.Combine(caseDir, "network.json"), """
            { "schema": "gridsim-network/2",
              "buses": [ { "id": 1, "name": "North", "baseKv": 400, "type": "slack" }, { "id": 2, "name": "South", "baseKv": 400 } ],
              "generators": [ { "name": "Slack", "bus": 1, "type": "ccgt", "capacityMva": 1000, "outputMw": 0, "role": "slack" } ],
              "demands": [ { "name": "Load", "bus": 2, "pMw": 300, "qMvar": 50 } ],
              "lines": [ { "name": "L1-2", "from": 1, "to": 2, "rPu": 0.002, "xPu": 0.02, "ratingMva": 1000 } ] }
            """);
        File.WriteAllText(Path.Combine(caseDir, "case.json"), """
            { "schema": "gridsim-case/2", "name": "Rev test", "system": { "baseMva": 100, "frequencyHz": 50 },
              "network": ["network.json"], "imports": [ { "library": "lib/a.library.json", "templates": ["gridsim.test.*"] } ] }
            """);
        var ex = Assert.ThrowsAny<InvalidDataException>(() => GridSim.Core.IO.Json.V2CaseLoader.Load(Path.Combine(caseDir, "case.json"),
            Path.Combine(CliProcess.Root(), "schemas", "v2"), data));
        Assert.Contains("template revision 3000000000 is above the largest revision", ex.Message, StringComparison.Ordinal);
    }

    // io3-008 (#329): 'validate case.json net.json' reported the network file twice: the 'already given' test looked only at
    // the files processed so far, so the manifest pulled in its network file before the command line gave it.
    [Fact]
    public void Io3_008_a_network_file_given_after_its_manifest_is_reported_once()
    {
        string dir = P("v2");
        Directory.CreateDirectory(dir);
        string net = Path.Combine(dir, "network.json"), manifest = Path.Combine(dir, "case.json");
        File.WriteAllText(net, """
            { "schema": "gridsim-network/2",
              "buses": [ { "id": 1, "name": "North", "baseKv": 400, "type": "slack" }, { "id": 2, "name": "South", "baseKv": 400 } ],
              "generators": [ { "name": "Slack", "bus": 1, "type": "ccgt", "capacityMva": 1000, "outputMw": 0, "role": "slack" } ],
              "demands": [ { "name": "Load", "bus": 2, "pMw": 300, "qMvar": 50 } ],
              "lines": [ { "name": "L1-2", "from": 1, "to": 2, "rPu": 0.002, "xPu": 0.02, "ratingMva": 1000 } ] }
            """);
        File.WriteAllText(manifest, """
            { "schema": "gridsim-case/2", "name": "Twice test", "system": { "baseMva": 100, "frequencyHz": 50 }, "network": ["network.json"] }
            """);
        IReadOnlyList<GridSim.Core.IO.Json.Schema.V2DocumentReport> reports = GridSim.Core.IO.Json.Schema.V2DocumentValidator.ValidateFiles(
            [manifest, net], Path.Combine(CliProcess.Root(), "schemas", "v2"));
        Assert.Single(reports, r => string.Equals(Path.GetFullPath(r.Path), Path.GetFullPath(net), StringComparison.OrdinalIgnoreCase));
    }

    // io-003 (#111): PsseRawx.ToRaw let a section given twice (or differing only in case or blanks) replace the earlier one,
    // and a field listed twice keep the first, silently.
    [Theory]
    [InlineData("\"load\":{\"fields\":[\"pl\",\"ql\",\"ibus\",\"loadid\"],\"data\":[[30.0,10.0,2,\"1\"]]}, \" Load\":{\"fields\":[\"pl\",\"ql\",\"ibus\",\"loadid\"],\"data\":[[99.0,10.0,2,\"1\"]]}", "is given twice")]
    [InlineData("\"load\":{\"fields\":[\"pl\",\"ql\",\"ibus\",\"loadid\",\"PL\"],\"data\":[[30.0,10.0,2,\"1\",99.0]]}", "lists the field 'PL' twice")]
    public void Io003_rawx_refuses_a_repeated_section_or_field(string load, string expected)
    {
        string json = """
        {"network":{
          "caseid":{"fields":["sbase","ic","rev","basfrq","title1","title2","xfrrat","nxfrat"],"data":[100.0,0,35,50.0,"T1","T2",0,1]},
          "bus":{"fields":["name","ibus","baskv","ide","vm","va","area","zone","owner"],"data":[["A",1,132.0,3,1.04,0.0,1,1,1],["B",2,132.0,1,1.0,-1.0,1,1,1]]},
          LOAD,
          "generator":{"fields":["pg","ibus","machid","vs","qt","qb","pt","pb","mbase","zx"],"data":[[35.0,1,"1",1.04,40.0,-40.0,100.0,0.0,100.0,0.2]]},
          "acline":{"fields":["xpu","rpu","jbus","ibus","ckt","bpu","rate1"],"data":[[0.1,0.01,2,1,"1",0.04,150.0]]}
        }}
        """.Replace("LOAD", load, StringComparison.Ordinal);
        var ex = Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.Psse.PsseRawParser.ParseWithDiagnostics(json, "mini"));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    // protection-029 (#266): FilterDesign.AddSingleTunedTo never compared the filter's design voltage with the PCC bus's
    // base, so a filter for another voltage was joined with no transformer and a mismatched per-unit base.
    [Fact]
    public void Protection029_a_filter_is_joined_only_to_a_bus_of_its_voltage()
    {
        var model = new GridSim.Core.Model.GridModel
        {
            Name = "q7-filter", BaseMva = 100,
            Buses = [new GridSim.Core.Model.Bus(1, GridSim.Core.Model.BusType.Slack, BaseKv: 11)],
            Branches = [],
            Generators = [new GridSim.Core.Model.Generator(1, Pg: 0, MBase: 100, SubtransientXdPu: 0.4)],
        };
        var at33 = GridSim.Core.Harmonics.Planning.FilterDesign.Design(new GridSim.Core.Harmonics.Planning.FilterDesignRequest(
            GridSim.Core.Harmonics.Planning.FilterKind.SingleTuned, 33.0, 5.0, 4.9));
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.Harmonics.Planning.FilterDesign.AddSingleTunedTo(model, 1, at33));
        Assert.Contains("designed at 33 kV but bus 1 is a 11 kV bus", ex.Message, StringComparison.Ordinal);
        var at11 = GridSim.Core.Harmonics.Planning.FilterDesign.Design(new GridSim.Core.Harmonics.Planning.FilterDesignRequest(
            GridSim.Core.Harmonics.Planning.FilterKind.SingleTuned, 11.0, 5.0, 4.9));
        Assert.Equal(2, GridSim.Core.Harmonics.Planning.FilterDesign.AddSingleTunedTo(model, 1, at11).Buses.Count);
    }
}
