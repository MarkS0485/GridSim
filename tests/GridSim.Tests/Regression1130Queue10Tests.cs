using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Distribution;
using GridSim.Core.Harmonics;
using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.Analysis;
using GridSim.Core.Journal;
using GridSim.Core.Model;
using GridSim.Core.Model.Substations;
using GridSim.Core.Physics.Experimental;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug job, code-only pass 10 (2026-11-30): the low-severity fixes of the tenth pass.
/// </summary>
public sealed class Regression1130Queue10Tests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-q10-" + Guid.NewGuid().ToString("N"));

    public Regression1130Queue10Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    // ---- WaveField source (final-016 #403) -------------------------------------------------------------------------------

    private static GridModel WaveCase() => new()
    {
        BaseMva = 100,
        Buses = new[]
        {
            new Bus(1, BusType.Slack),
            new Bus(2, BusType.Pv, Pd: 280),  // the large unit sits at a load bus: net injection only ~20 MW
            new Bus(3, BusType.Pv),           // the smaller unit at a pure generation bus: net injection 100 MW
            new Bus(4, BusType.Pq, Pd: 100),
        },
        Generators = new[] { new Generator(1, Pg: 0), new Generator(2, Pg: 300), new Generator(3, Pg: 100) },
        Branches = new[]
        {
            new Branch(1, 2, 0.01, 0.05), new Branch(2, 3, 0.01, 0.05), new Branch(3, 4, 0.01, 0.05), new Branch(4, 1, 0.01, 0.05),
        },
    };

    [Fact]
    public void Final016_default_source_is_the_largest_unit_by_its_own_output()
    {
        GridModel m = WaveCase();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(r.Converged);
        Assert.Equal(2, WaveField.Compute(m, r).SourceBus);
        Assert.Equal(2, WaveField.ComputeFromModes(m, r, null).SourceBus);
    }

    [Fact]
    public void Final016_unknown_requested_source_and_empty_model_are_refused()
    {
        GridModel m = WaveCase();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        ArgumentException e = Assert.Throws<ArgumentException>(() => WaveField.ComputeFromModes(m, r, null, sourceBusId: 999));
        Assert.Contains("999", e.Message, StringComparison.Ordinal);
        Assert.Equal(3, WaveField.ComputeFromModes(m, r, null, sourceBusId: 3).SourceBus);

        var empty = new GridModel { BaseMva = 100, Buses = Array.Empty<Bus>(), Generators = Array.Empty<Generator>(), Branches = Array.Empty<Branch>() };
        Assert.Throws<ArgumentException>(() => WaveField.ComputeFromModes(empty, r, null));
    }

    // ---- three-winding star ids under NodeRank (corerest-019 #171) --------------------------------------------------------

    /// <summary>Nodes a1, b1, h, l, m (ranks 1..5). T1 winds h, a1, b1; a1 and b1 reach m and l only through switches S1
    /// and S2, so with both open T1 has one winding on a bus and drops out. T2 winds h, m, l.</summary>
    private static SubstationModel TwoThreeWinding() => new()
    {
        Name = "t3x2", BaseMva = 100,
        Substations = new[]
        {
            new Substation("S", null, new[] { new VoltageLevel("H", 400), new VoltageLevel("M", 132), new VoltageLevel("L", 33) },
                Array.Empty<SubstationBay>(),
                new[]
                {
                    new ConnectivityNode("h", "H"), new ConnectivityNode("m", "M"), new ConnectivityNode("l", "L"),
                    new ConnectivityNode("a1", "M"), new ConnectivityNode("b1", "L"),
                },
                new[] { new NbSwitch("S1", SwitchKind.Breaker, "a1", "m", false), new NbSwitch("S2", SwitchKind.Breaker, "b1", "l", false) }),
        },
        Transformers3W = new[]
        {
            new NbTransformer3W("T1", "h", "a1", "b1", 0, 0.1, 0, 0.2, 0, 0.15),
            new NbTransformer3W("T2", "h", "m", "l", 0, 0.1, 0, 0.2, 0, 0.15),
        },
        Generators = new[] { new NbGenerator("G", "h", 0, Slack: true), new NbGenerator("G2", "m", 5) },
        Loads = new[] { new NbLoad("D", "l", 10, 2), new NbLoad("D2", "h", 1), new NbLoad("D3", "m", 1) },
    };

    [Fact]
    public void Corerest019_star_bus_id_is_kept_when_an_earlier_unit_drops_out()
    {
        SubstationModel sub = TwoThreeWinding();
        SubstationProjectionResult closed = SubstationProjection.Project(sub, new Dictionary<string, bool> { ["S1"] = false, ["S2"] = false });
        SubstationProjectionResult open = SubstationProjection.Project(sub, new Dictionary<string, bool> { ["S1"] = true, ["S2"] = true });
        // Five nodes: star ids follow at 5 + rank + 1.
        Assert.Equal(6, closed.StarPoints["T1"]);
        Assert.Equal(7, closed.StarPoints["T2"]);
        Assert.False(open.StarPoints.ContainsKey("T1"));
        Assert.Equal(7, open.StarPoints["T2"]);
        Assert.Contains(open.Model.Buses, b => b.Id == 7 && b.Name == "T2 star point");

        // Compact numbering stays contiguous (and shifts by design).
        var compact = new SubstationProjectionOptions(Numbering: BusNumbering.Compact);
        SubstationProjectionResult openCompact = SubstationProjection.Project(sub, new Dictionary<string, bool> { ["S1"] = true, ["S2"] = true }, compact);
        Assert.Equal(openCompact.Model.Buses.Count, openCompact.StarPoints["T2"]);
    }

    // ---- breaking-change validate and a v1 file added to a case folder (cli-b-008 #115) ----------------------------------

    [Fact]
    public void Cli_b_008_validate_replays_a_case_folder_from_its_recorded_files_when_a_v1_file_was_added()
    {
        string uk = P("uk");
        Directory.CreateDirectory(uk);
        foreach (string f in Directory.GetFiles(Path.Combine(CliProcess.Root(), "data", "uk"))) File.Copy(f, Path.Combine(uk, Path.GetFileName(f)));
        string added = Path.Combine(uk, "protections.json");
        Assert.False(File.Exists(added));
        string work = P("work");
        Directory.CreateDirectory(work);
        string journal = P(Path.Combine("j", "journal.jsonl"));
        CliProcess.Result rec = JournalTestSupport.Run(work, "--journal", journal, "taps", uk, "--json", "taps.json");
        Assert.True(rec.ExitCode is 0 or 3, rec.ToString());
        JournalTestSupport.FromAnotherBuild(journal);

        // A v1 file the recorded run did not read, and that the loader cannot read: in place, the re-run would fail on it.
        File.WriteAllText(added, "{ this is not JSON");
        CliProcess.Result v = JournalTestSupport.Run(_dir, "breaking-change", "validate", "--journal", journal, "--parallel", "1", "--json", P("v.json"));
        Assert.True(v.ExitCode == 0, v.ToString());
        using JsonDocument d = JsonDocument.Parse(File.ReadAllText(P("v.json")));
        JsonElement entry = d.RootElement.GetProperty("tables").GetProperty("entries")[0];
        Assert.True(entry.GetProperty("status").GetString() == ReplayStatus.Identical, entry.ToString());
    }

    // ---- filter-design network voltage bases (studies-014 #376) ---------------------------------------------------------

    [Theory]
    [InlineData("""{ "id": "A", "kind": "single-tuned", "voltageKv": 33, "fundamentalMvar": 5, "tunedOrder": 4.9 }, { "id": "B", "kind": "single-tuned", "voltageKv": 11, "fundamentalMvar": 5, "tunedOrder": 4.9 }""", 250.0, 10.0, "filter 'B' is at 11 kV")]
    [InlineData("""{ "id": "A", "kind": "single-tuned", "voltageKv": 11, "fundamentalMvar": 5, "tunedOrder": 4.9 }""", 0.0, 10.0, "sscMva")]
    [InlineData("""{ "id": "A", "kind": "single-tuned", "voltageKv": 11, "fundamentalMvar": 5, "tunedOrder": 4.9 }""", 250.0, -1.0, "xOverR")]
    public void Studies014_filter_design_source_network_refuses_mixed_voltages_and_a_bad_source(string filters, double ssc, double xr, string named)
    {
        string study = P("fd.json");
        File.WriteAllText(study, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $$"""{ "schemaVersion": 1, "study": "filter-design", "filters": [ {{filters}} ], "network": { "source": { "sscMva": {{ssc}}, "xOverR": {{xr}} } } }"""));
        CliProcess.Result r = CliProcess.RunBuilt("filter-design", study);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains(named, r.StdErr, StringComparison.Ordinal);
    }

    // ---- transient and a case folder (cli-a-011 #93) ---------------------------------------------------------------------

    [Fact]
    public void Cli_a_011_transient_reads_a_case_folder_as_every_verb_does()
    {
        string uk = P("ukcase");
        Directory.CreateDirectory(uk);
        foreach (string f in Directory.GetFiles(Path.Combine(CliProcess.Root(), "data", "uk"))) File.Copy(f, Path.Combine(uk, Path.GetFileName(f)));
        CliProcess.Result r = CliProcess.RunBuiltIn(_dir, "transient", uk, "--minutes", "0.001", "--dt-ms", "10");
        Assert.True(r.ExitCode is 0 or 3, r.ToString());   // it was 2: unknown case
        Assert.DoesNotContain("unknown case", r.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("load fail", r.StdErr, StringComparison.Ordinal);
    }

    // ---- licence and ref after a global switch or in another case (cli-a-025 #162) ---------------------------------------

    [Theory]
    [InlineData("--cpu licence path")]
    [InlineData("Licence path")]
    [InlineData("--cpu LICENCE path")]
    public void Cli_a_025_licence_is_found_after_a_global_switch_and_in_any_case(string line)
    {
        // Each run gets its own isolated licence file, so both runs are given the same one to compare their paths.
        var env = new Dictionary<string, string?> { ["GRIDSIM_LICENCE_FILE"] = P("licence.gridsim") };
        CliProcess.Result r = CliProcess.RunBuiltWithEnvironment(env, line.Split(' '));
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.DoesNotContain("unknown command", r.StdErr, StringComparison.Ordinal);
        Assert.Equal(CliProcess.RunBuiltWithEnvironment(env, "licence", "path").StdOut, r.StdOut);
    }

    [Fact]
    public void Cli_a_025_ref_and_licence_refuse_a_gpu_switch_by_name()
    {
        CliProcess.Result r = CliProcess.RunBuilt("--gpu", "ref", "encode", "1");
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("ref does not take --gpu", r.StdErr, StringComparison.Ordinal);
        Assert.Equal(2, CliProcess.RunBuilt("--frequency-hz", "60", "licence", "status").ExitCode);
    }

    // ---- inertia-placement search flags (cli-c-003 #238) ----------------------------------------------------------------

    [Theory]
    [InlineData("--optimise-budget -5", "--optimise-budget")]
    [InlineData("--optimise-budget 0", "--optimise-budget")]
    [InlineData("--placements fleet --optimise-passes 2", "--optimise-passes steers the optimised placement")]
    [InlineData("--placements fleet,demand --optimise-budget 300", "--optimise-budget steers the optimised placement")]
    public void Cli_c_003_inertia_placement_refuses_a_bad_or_unused_search_flag_before_the_case_load(string line, string named)
    {
        CliProcess.Result r = CliProcess.RunBuilt(new[] { "inertia-placement" }.Concat(line.Split(' ')).ToArray());
        Assert.Equal(2, r.ExitCode);
        Assert.Contains(named, r.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("INERTIA PLACEMENT STUDY", r.StdOut, StringComparison.Ordinal);
    }

    // ---- rpc solve and the RAW control switches (cli-b-021 #211) --------------------------------------------------------

    private string[] RpcSession(string[] flags, params string[] requests)
    {
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet")
        {
            WorkingDirectory = _dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        psi.ArgumentList.Add(CliProcess.BuiltCliDll());
        psi.ArgumentList.Add("rpc");
        foreach (string f in flags) psi.ArgumentList.Add(f);
        psi.Environment["GRIDSIM_CRASH_DIR"] = Path.Combine(_dir, "crash");
        psi.Environment.Remove("GRIDSIM_LICENCE");
        psi.Environment["GRIDSIM_LICENCE_FILE"] = Path.Combine(_dir, CliProcess.IsolatedLicenceFileName);
        using Process p = Process.Start(psi)!;
        Task<string> err = p.StandardError.ReadToEndAsync();
        Task<string> outText = p.StandardOutput.ReadToEndAsync();
        foreach (string r in requests) p.StandardInput.Write(r + "\n");
        p.StandardInput.Close();
        Assert.True(p.WaitForExit(180_000), "rpc did not finish");
        p.WaitForExit();
        _ = err.Result;
        return outText.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void Cli_b_021_rpc_solve_refuses_a_case_whose_raw_controls_pf_would_apply()
    {
        string raw = P("shunt.raw");
        File.WriteAllText(raw, PsseShuntControlTests.TwoBus("1, 0, 1, 1.03, 0.97, 0, 100, '', 0, 8, 10"));
        string load = "{\"id\":1,\"op\":\"load\",\"case\":" + JsonSerializer.Serialize(raw) + "}";
        string solve = "{\"id\":2,\"op\":\"solve\",\"handle\":\"case-1\"}";

        string[] withSwitch = RpcSession(new[] { "--shunt-control" }, load, solve);
        using (JsonDocument d = JsonDocument.Parse(withSwitch[1]))
        {
            Assert.Equal("error", d.RootElement.GetProperty("status").GetString());
            JsonElement e = d.RootElement.GetProperty("error");
            Assert.Equal("not-supported", e.GetProperty("kind").GetString());
            Assert.Contains("--shunt-control", e.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        string[] withoutSwitch = RpcSession(Array.Empty<string>(), load, solve);
        using (JsonDocument d = JsonDocument.Parse(withoutSwitch[1]))
            Assert.Equal("ok", d.RootElement.GetProperty("status").GetString());
    }

    // ---- AC-OPF multipliers of fixed variables (analysis-006 #120) -------------------------------------------------------

    [Fact]
    public void Analysis006_a_unit_held_at_a_fixed_output_reports_its_price_and_is_binding()
    {
        // case9: the cheap unit at bus 2 dispatches near 134 MW; held at 100 MW (Pmin = Pmax) it would like to give more,
        // so its fixed-output row carries a price (mips.m: the upper bound's multiplier).
        GridModel b = S10TestSupport.LoadMatpower("lib/case9.m").Model;
        GridModel m = b.CopyWith(generators: b.Generators.Select((g, i) => i == 1 ? g with { Pg = 100, Pmin = 100, Pmax = 100 } : g).ToList());
        AcOpfIpmResult r = AcOpfInteriorPoint.Solve(m);
        Assert.True(r.Converged, $"{r.Status}, {r.Message}");
        AcOpfGenResult held = r.Generators[1];
        Assert.Equal(100.0, held.PgMw, 6);
        Assert.True(held.MuPmax > 0 && held.MuPmin == 0, $"MuPmin {held.MuPmin:R}, MuPmax {held.MuPmax:R}");
        Assert.Contains(r.Binding, x => x.Kind == "Pmax" && x.Element == "generator 1 at bus 2");
    }

    // ---- DC distribution factors and a duplicated bus id (analysis-004 #118) ---------------------------------------------

    [Fact]
    public void Analysis004_distribution_factors_refuse_a_duplicated_bus_id_by_name()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 10), new Bus(2, BusType.Pq, Pd: 5) },
            Generators = new[] { new Generator(1, Pg: 0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1) },
        };
        var e = Assert.Throws<InvalidOperationException>(() => DistributionFactors.Build(m));
        Assert.Contains("bus id 2 appears twice", e.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => DistributionFactors.FindIslands(m));
    }

    // ---- tap schedule and two records for one transformer (analysis-012 #177) --------------------------------------------

    [Fact]
    public void Analysis012_two_oltc_records_for_one_transformer_are_refused()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 10) },
            Generators = new[] { new Generator(1, Pg: 0) },
            Branches = new[] { new Branch(1, 2, 0.01, 0.1, Name: "T", IsTransformer: true) },
            Oltcs = new[] { new Oltc("T", 2), new Oltc("T", 2, TargetVpu: 1.02) },
        };
        IReadOnlyList<string> problems = TapOptimizer.OltcProblems(m);
        Assert.Contains(problems, x => x.Contains("OLTC 'T' is given more than once", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => TapOptimizer.Flatten(m, 1.0));
        Assert.Empty(TapOptimizer.OltcProblems(new GridModel
        {
            BaseMva = 100, Buses = m.Buses, Generators = m.Generators, Branches = m.Branches, Oltcs = new[] { new Oltc("T", 2) },
        }));
    }

    // ---- dist3ph/2 reader: the v1 value checks (protection-020 #225) -----------------------------------------------------

    private static JsonNode V2Feeder()
    {
        MultiPhaseFeeder v1 = MultiPhaseJsonLoader.Load(Path.Combine(CliProcess.Root(), "data", "dist3ph", "ieee4-gyGy-stepdown-balanced.json"));
        return JsonNode.Parse(MultiPhaseV2Writer.ToJson(v1, MultiPhaseV2Writer.ConvertedWithoutProvenance("f.json")))!;
    }

    [Fact]
    public void Protection020_dist3ph_v2_refuses_a_non_reciprocal_line_and_an_empty_bus_name()
    {
        JsonNode ok = V2Feeder();
        MultiPhaseJsonLoader.ParseV2(ok.ToJsonString(), "ok.json");   // the converted feeder reads

        JsonNode asym = V2Feeder();
        JsonNode line = asym["branches"]!.AsArray().First(b => (string?)b!["kind"] == "line")!;
        JsonNode row0 = line["zPu"]!["im"]![0]!;
        row0[1] = row0[1]!.GetValue<double>() + 0.5;
        var e = Assert.Throws<InvalidDataException>(() => MultiPhaseJsonLoader.ParseV2(asym.ToJsonString(), "asym.json"));
        Assert.Contains("symmetric", e.Message, StringComparison.Ordinal);

        JsonNode unnamed = V2Feeder();
        unnamed["buses"]![0]!["name"] = "";
        var n = Assert.Throws<InvalidDataException>(() => MultiPhaseJsonLoader.ParseV2(unnamed.ToJsonString(), "unnamed.json"));
        Assert.Contains("name", n.Message, StringComparison.Ordinal);
    }

    // ---- three-phase harmonics and a capacitive series branch (protection-021 #243) --------------------------------------

    [Fact]
    public void Protection021_three_phase_harmonics_refuse_a_capacitive_series_branch_by_name()
    {
        MultiPhaseModel Feeder(double x) => new(
            new[] { new PhaseBus(0, true, MultiPhaseModel.BalancedNominal(1.0)), new PhaseBus(1, false) },
            new[] { new PhaseBranch(0, 1, PhaseImpedance.Diagonal(new Complex(0.01, x))) },
            Array.Empty<PhaseLoad>());
        var src = ThreePhaseHarmonicSource.Balanced(1, "test", 1.0, new[] { new HarmonicComponent(5, 100.0) });
        var e = Assert.Throws<ArgumentException>(() => ThreePhaseHarmonicPenetration.Solve(Feeder(-0.1), new[] { src }, new[] { 5 }));
        Assert.Contains("from bus 0 to bus 1 has a capacitive self reactance on phase a", e.Message, StringComparison.Ordinal);
        Assert.NotNull(ThreePhaseHarmonicPenetration.Solve(Feeder(0.1), new[] { src }, new[] { 5 }));
    }

    // ---- CGMES 3.0 limit in the EQ profile only (io-023 #309) ------------------------------------------------------------

    [Fact]
    public void Io023_a_cgmes_3_0_rating_given_only_as_the_eq_normal_value_is_read()
    {
        GridModel c14 = S10TestSupport.LoadMatpower("lib/case14.m").Model;
        GridModel m = c14.CopyWith(
            buses: c14.Buses.Select(b => b with { BaseKv = 138 }).ToList(),
            branches: c14.Branches.Select((b, k) => k == 0 ? b with { RateAMva = 120 } : b).ToList());
        CgmesBusBranch30Result r = CgmesBusBranch30Writer.Write(m);
        string[] docs = r.Files.Select(f => f.Kind == CgmesProfileKind.SSH
            ? f.Text.Replace("<cim:ApparentPowerLimit.value>120</cim:ApparentPowerLimit.value>", "", StringComparison.Ordinal)
            : f.Text).ToArray();
        Assert.DoesNotContain("ApparentPowerLimit.value>", string.Concat(docs), StringComparison.Ordinal);
        Assert.Contains("ApparentPowerLimit.normalValue>120<", string.Concat(docs), StringComparison.Ordinal);
        GridModel back = CgmesBusBranch30Writer.ReadBack(docs, m.BaseMva, "back");
        Assert.Contains(back.Branches, b => b.RateAMva == 120);
    }

    // ---- unit 27/59 behind a unit transformer on a unit with no rating (protection-004 #76) ------------------------------

    [Fact]
    public void Protection004_unit_59_behind_a_unit_transformer_is_not_checkable_without_a_rating()
    {
        GridModel m = GridSim.Core.IO.IeeeCases.Case9();
        m = m.CopyWith(generators: m.AllGenerators.Select(g => g with { Name = $"G{g.Bus}" })
            .Select(g => g.Name == "G2" ? g with { UnitTransformerXPu = 0.1, MBase = 0 } : g).ToList(), generatorsAreWholeFleet: true);
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(pf.Converged);
        var prov = new GridSim.Core.Assets.AssetClassProvenance(GridSim.Core.Diagnostics.ProvenanceTag.Synthetic, "test setting");
        var settings = new Dictionary<string, double>(StringComparer.Ordinal) { ["ov1Pu"] = 1.03, ["ov1DelayS"] = 0.5 };
        var layer = new GridSim.Core.Protection.UnitProtectionLayer(settings, settings.ToDictionary(x => x.Key, _ => prov, StringComparer.Ordinal));
        var set = new GridSim.Core.Protection.UnitProtectionSet(Array.Empty<GridSim.Core.Protection.UnitProtectionClass>(),
            new[] { new GridSim.Core.Protection.UnitProtectionAssignment("G2", null, layer) });
        GridSim.Core.Protection.ProtectionReport rep = GridSim.Core.Protection.ProtectionAssessment.Assess(m.WithUnitProtection(set), pf);
        GridSim.Core.Protection.RelayVerdict v = Assert.Single(rep.Verdicts,
            x => x.UnitStage is { Function: GridSim.Core.Protection.UnitRelayFunction.OverVoltage } && x.LocationName == "G2");
        Assert.Equal(GridSim.Core.Protection.ProtectionConfidence.NotCheckable, v.Confidence);
        Assert.Contains("the unit has no rating (MBase 0 MVA)", v.Basis, StringComparison.Ordinal);
    }

    // ---- transient and a slice count past int.MaxValue (cli-a-012 #94) ---------------------------------------------------

    [Fact]
    public void Cli_a_012_transient_refuses_more_steps_than_an_int_tick_holds()
    {
        CliProcess.Result r = CliProcess.RunBuilt("transient", "case9", "--minutes", "60", "--dt-ms", "0.001");
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("is more than 2147483647 steps", r.StdErr, StringComparison.Ordinal);
    }

    // ---- interpose --listen localhost binds the IPv4 loopback (cli-b-014 #140) ------------------------------------------

    [Fact]
    public void Cli_b_014_interpose_localhost_binds_the_ipv4_loopback()
    {
        using var t = new GridSim.Cli.Interpose.TcpMbapFrameTransport("localhost", 0);
        Assert.Equal(System.Net.IPAddress.Loopback, t.LocalEndpoint.Address);
        using var c = new System.Net.Sockets.TcpClient();
        c.Connect(System.Net.IPAddress.Loopback, t.LocalEndpoint.Port);   // an RTU configured with 127.0.0.1 reaches it
        Assert.True(c.Connected);
    }

    // ---- IEC 60909 motor factor q floored at 0 (protection-008 #149) -----------------------------------------------------

    [Fact]
    public void Protection008_motor_breaking_factor_q_is_never_negative()
    {
        Assert.True(0.26 + 0.10 * Math.Log(0.02) < 0);   // the closed form is negative here
        Assert.Equal(0.0, GridSim.Core.Protection.ShortCircuit.Iec60909.MotorBreakingFactorQ(0.02, 0.25));
        double m = 0.5;
        Assert.Equal(0.26 + 0.10 * Math.Log(m), GridSim.Core.Protection.ShortCircuit.Iec60909.MotorBreakingFactorQ(m, 0.25), 12);
    }

    // ---- element outages and an out-of-service branch (analysis-001 #67) -------------------------------------------------

    [Fact]
    public void Analysis001_single_outages_leave_out_an_out_of_service_branch_and_a_named_one_is_refused()
    {
        var m = new GridModel
        {
            BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack), new Bus(2, BusType.Pq, Pd: 10), new Bus(3, BusType.Pq, Pd: 10) },
            Generators = new[] { new Generator(1, Pg: 0) },
            Branches = new[]
            {
                new Branch(1, 2, 0.01, 0.1), new Branch(2, 3, 0.01, 0.1), new Branch(1, 3, 0.01, 0.1, InService: false), new Branch(1, 3, 0.01, 0.1),
            },
        };
        IReadOnlyList<ElementOutage> list = ContingencyAnalysis.SingleOutages(m, true, false, false);
        Assert.Equal(new[] { 0, 1, 3 }, list.Select(o => o.Index));
        var e = Assert.Throws<ArgumentException>(() => ContingencyAnalysis.ScreenElementOutage(m, new ElementOutage(OutageKind.Branch, 2)));
        Assert.Contains("is out of service", e.Message, StringComparison.Ordinal);
    }
}
