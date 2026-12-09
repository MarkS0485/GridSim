using System.Security.Cryptography;
using System.Text.Json;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.CableRating.Sizing;
using GridSim.Core.Analysis.DynamicsStudy;
using GridSim.Core.Diagnostics;
using GridSim.Core.Dynamics.UserModels;
using GridSim.Core.Model;
using GridSim.Core.Numerics;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, pass 6). Each test fails without its fix.
/// </summary>
public sealed class Regression1129Queue6Tests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-q6-" + Guid.NewGuid().ToString("N"));

    public Regression1129Queue6Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    // #436: a result tagged with a DIFFERENT tag of the weakest input's rank (Interpolated from Synthetic inputs) was
    // accepted; it claims a meaning no input has.
    [Fact]
    public void Bug436_a_different_tag_of_the_same_rank_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => ProvenanceTrust.RequireNotRaised([ProvenanceTag.Synthetic], ProvenanceTag.Interpolated, "x"));
        Assert.Throws<InvalidDataException>(() => ProvenanceTrust.RequireNotRaised([ProvenanceTag.Interpolated, ProvenanceTag.Recorded], ProvenanceTag.Synthetic, "x"));
        ProvenanceTrust.RequireNotRaised([ProvenanceTag.Synthetic], ProvenanceTag.Synthetic, "x");
        ProvenanceTrust.RequireNotRaised([ProvenanceTag.Synthetic], ProvenanceTag.CuratedPlaceholder, "x");
        ProvenanceTrust.RequireNotRaised([ProvenanceTag.Recorded], ProvenanceTag.Interpolated, "x");
    }

    // #437: a number outside the double range made JsonElement.GetDouble throw its own FormatException text; it is now
    // one of the file's listed problems, naming the key.
    [Theory]
    [InlineData("\"loadedConductors\": 1e400, \"sizesMm2\": [1.5, 2.5]", "loadedConductors")]
    [InlineData("\"loadedConductors\": 2, \"sizesMm2\": [1.5, 1e400]", "sizesMm2")]
    public void Bug437_an_out_of_range_table_number_is_a_named_problem(string members, string key)
    {
        string tables = """
        {
          "schema": "gridsim-cable-tables/1", "id": "t",
          "provenance": {"source": "SYNTHETIC", "edition": "none", "filledBy": "test", "date": "2026-11-29"},
          "ampacity": [{"method": "X1", "conductor": "copper", "insulation": "pvc", MEMBERS, "amps": [10, 14]}]
        }
        """.Replace("MEMBERS", members, StringComparison.Ordinal);
        var ex = Assert.Throws<FormatException>(() => CableTables.Parse(tables));
        Assert.StartsWith("cable tables: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"'{key}'", ex.Message, StringComparison.Ordinal);
    }

    // #368 studies-006: a study's case.builtIn "case14" run from a folder holding case14/system.json loaded that folder
    // (here an unreadable one, so the run failed on it) while the provenance still said built-in. The built-in case is
    // loaded, so the run gets as far as the identity check.
    [Fact]
    public void Studies006_case_builtin_is_never_a_local_folder_of_that_name()
    {
        Directory.CreateDirectory(P("case14"));
        File.WriteAllText(Path.Combine(P("case14"), "system.json"), "{ \"not\": \"a case\" }");
        string study = P("study.json");
        File.WriteAllText(study, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["case"] = new { builtIn = "case14", sha256 = new string('0', 64) },
            ["outages"] = new[] { new { index = 0, from = 1, to = 2 } },
            ["voltage"] = new { minPu = 0.9, maxPu = 1.1 },
            ["postFaultRating"] = "A",
        }));
        CliProcess.Result r = CliProcess.RunBuiltIn(_dir, "transmission-security", study);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Case SHA256 mismatch", r.StdErr, StringComparison.Ordinal);
    }

    // #151 protection-010 / #240 analysis-019: FaultLevelUnderOutage and DynamicsStudyRunner ran their parallel loops with
    // Parallel.For, so a failing state or row escaped as an AggregateException (several, in scheduling order) where the
    // serial loop threw the exception itself. They now go through DeterministicParallel.For with their degree of
    // parallelism: the lowest failing index's exception, unwrapped.
    [Fact]
    public void Protection010_analysis019_a_bounded_parallel_loop_throws_the_lowest_failing_index_itself()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        var ex = Assert.Throws<InvalidOperationException>(() => DeterministicParallel.For(64, options, i =>
        {
            if (i == 5) throw new InvalidOperationException("five");
            if (i == 40) throw new ArgumentException("forty");
        }));
        Assert.Equal("five", ex.Message);
        int sum = 0;
        DeterministicParallel.For(10, options, i => Interlocked.Add(ref sum, i));
        Assert.Equal(45, sum);
    }

    private string ConnectionStudy(string harmonicAssess)
    {
        File.WriteAllText(P("ha.json"), harmonicAssess);
        string study = P("conn.json");
        File.WriteAllText(study, """{ "schemaVersion": 1, "label": "x", "pccVoltageKv": 11, "quantities": { }, "harmonicAssess": "ha.json" }""");
        return study;
    }

    // #371 studies-009: an out-of-range THD number threw an uncaught FormatException, and a repeated or differently-cased
    // member was taken silently (case-insensitive, first match).
    [Theory]
    [InlineData("""{ "result": { "thdPlanningLevelPct": 1e400 } }""", "must be a finite number")]
    [InlineData("""{ "result": { "thdPlanningLevelPct": 3, "thdPlanningLevelPct": 4 } }""", "given more than once")]
    [InlineData("""{ "Result": { "thdPlanningLevelPct": 3 } }""", "no 'result' object")]
    public void Studies009_a_bad_harmonic_assess_result_is_an_input_error(string harmonicAssess, string expected)
    {
        CliProcess.Result r = CliProcess.RunBuilt("connection-assess", ConnectionStudy(harmonicAssess), "--rules", "vde-ar-n-4110");
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains(expected, r.StdErr, StringComparison.Ordinal);
    }

    // #371 studies-009: the result binds the harmonic-assess file it read by SHA-256.
    [Fact]
    public void Studies009_the_harmonic_assess_file_is_bound_by_sha256()
    {
        string study = ConnectionStudy("""{ "result": { "thdPlanningLevelPct": 3 } }""");
        string output = P("out.json");
        CliProcess.Result r = CliProcess.RunBuilt("connection-assess", study, "--rules", "vde-ar-n-4110", "--out", output);
        Assert.True(File.Exists(output), r.ToString());
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(P("ha.json")))),
            doc.RootElement.GetProperty("provenance").GetProperty("harmonicAssessSha256").GetString());
    }

    // cli-c-020 (#283): dist3ph-mesh enumerated its optional lists with no type check, so "branches": {} threw
    // InvalidOperationException out of Run (an internal error).
    [Theory]
    [InlineData("branches")]
    [InlineData("loads")]
    [InlineData("earthing")]
    [InlineData("grids")]
    [InlineData("transformers")]
    public void Cli_c_020_dist3ph_mesh_refuses_an_optional_list_that_is_not_a_list(string key)
    {
        string file = P("mesh.json");
        File.WriteAllText(file, """
            { "schema": "gridsim-dist3ph-mesh/1", "name": "m",
              "nodes": [ { "name": "N0", "wires": ["a"] } ],
              "sources": [ { "node": "N0", "wires": ["a"], "magnitude_v": [1000], "angle_deg": [0] } ],
              "KEY": {} }
            """.Replace("KEY", key, StringComparison.Ordinal));
        CliProcess.Result r = CliProcess.RunBuilt("dist3ph-mesh", file);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains($"\"{key}\" must be an array", r.StdErr, StringComparison.Ordinal);
    }

    private const string PartitionStudy = """
        {
          "schema": "gridsim-emt-partition/1",
          "time_step_s": 5e-5,
          "duration_s": 0.01,
          "sources": [ { "name": "ea", "node": "a1", "r_ohm": 0.5, "amplitude_v": 9000, "frequency_hz": 50 } ],
          "branches": [ { "name": "la", "kind": "series-rl", "from": "a1", "to": "GROUND", "r_ohm": 5, "l_h": 0.02 } ],
          "switches": [ { "name": "fa", "from": "a1", "to": "gnd", "ron_ohm": 1e-3, "events": EVENTS } ],
          "outputs": [ { "name": "va", "kind": "voltage", "target": "a1" } ]
        }
        """;

    // cli-c-028 (#302): emt-partition took 'GND' / 'Ground' as an ordinary floating node, accepted a key given twice, and
    // named a bad switch "events" member as the document's.
    [Theory]
    [InlineData("Ground", "[]", "ground is written 'gnd' or 'ground'")]
    [InlineData("gnd", "{}", "switches[0]: \"events\" must be an array")]
    [InlineData("gnd", "[], \"ron_ohm\": 2e-3", "key 'ron_ohm' is given more than once")]
    public void Cli_c_028_emt_partition_ground_words_duplicate_keys_and_event_errors(string ground, string events, string expected)
    {
        string file = P("partition.json");
        File.WriteAllText(file, PartitionStudy.Replace("GROUND", ground, StringComparison.Ordinal).Replace("EVENTS", events, StringComparison.Ordinal));
        CliProcess.Result r = CliProcess.RunBuilt("emt-partition", file);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains(expected, r.StdErr, StringComparison.Ordinal);
    }

    // cli-b-020 (#206): an order map took '5' and '05' as two keys for one harmonic order; the later silently won.
    [Fact]
    public void Cli_b_020_an_order_given_twice_in_another_spelling_is_refused()
    {
        string file = P("harm.json");
        File.WriteAllText(file, """{ "schemaVersion": 1, "study": "harmonic-assess", "pcc": { "lineKv": 11, "sscMva": 60, "xOverR": 10 }, "equipment": [ { "id": "drive", "technology": "active-front-end", "ratingKva": 600 } ], "emissionPct": { "5": 1.0, "05": 2.0 } }""");
        CliProcess.Result r = CliProcess.RunBuilt("harmonic-assess", file);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("order 5 is given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // studies-010 (#378): line-constants accepted a key given twice (one copy silently won).
    [Fact]
    public void Studies010_line_constants_refuses_a_key_given_twice()
    {
        string file = P("geometry.json");
        File.WriteAllText(file, R404LineConstantsCliTests.ThreePhaseGeometry.Replace("\"transposed\":true,", "\"transposed\":true,\"frequency_hz\":60,", StringComparison.Ordinal));
        CliProcess.Result r = CliProcess.RunBuilt("line-constants", file);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("key 'frequency_hz' is given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-017 (#279): the guard was 'parallel == 1', so '--parallel 1 --parallel 8' ran with 8 and a repeated
    // '--parallel 1' passed. A second --parallel is a usage error before anything is read.
    [Theory]
    [InlineData("planning-study", "1", "8")]
    [InlineData("planning-study", "1", "1")]
    [InlineData("study-case", "1", "8")]
    public void Cli_c_017_a_repeated_parallel_is_a_usage_error(string verb, string first, string second)
    {
        CliProcess.Result r = CliProcess.RunBuilt(verb, P("missing.json"), "--out", P("run"), "--parallel", first, "--parallel", second);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("usage: gridsim " + verb, r.StdErr, StringComparison.Ordinal);
    }

    // cli-a-002 (#71), cli-c-010 (#267): stability and modal read these flags with a raw IndexOf, so a second copy was
    // silently ignored (the first won) instead of the GR-670 'given more than once' refusal.
    [Theory]
    [InlineData("stability", "--fault-bus", "4", "5")]
    [InlineData("stability", "--clear", "100", "150")]
    [InlineData("stability", "--export", "a.json", "b.json")]
    [InlineData("modal", "--damping", "1", "2")]
    [InlineData("modal", "--export", "a.json", "b.json")]
    public void Cli_a_002_cli_c_010_a_repeated_flag_is_refused(string verb, string flag, string first, string second)
    {
        CliProcess.Result r = CliProcess.RunBuilt(verb, "case9", flag, first, flag, second);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"{flag} given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-010 (#267): modal --dyn-data "" passed the missing-value test.
    [Fact]
    public void Cli_c_010_modal_refuses_an_empty_dyn_data_value()
    {
        CliProcess.Result r = CliProcess.RunBuilt("modal", "case9", "--dyn-data", "");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--dyn-data", r.StdErr, StringComparison.Ordinal);
    }

    // cli-a-010 (#92): transient --minutes and --duration together silently dropped --duration, and a bad --duration was
    // reported as --minutes.
    [Fact]
    public void Cli_a_010_transient_minutes_and_duration_are_one_setting()
    {
        CliProcess.Result both = CliProcess.RunBuilt("transient", "case9", "--minutes", "1", "--duration", "2");
        Assert.True(both.ExitCode == 2, both.ToString());
        Assert.Contains("--minutes and --duration are the same setting", both.StdErr, StringComparison.Ordinal);
        CliProcess.Result bad = CliProcess.RunBuilt("transient", "case9", "--duration", "0");
        Assert.True(bad.ExitCode == 2, bad.ToString());
        Assert.Contains("--duration", bad.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("--minutes", bad.StdErr, StringComparison.Ordinal);
    }

    // cli-a-015 (#109): gda-replay --synth with --series silently ignored the series; --start / --steps / --step-min
    // without --synth were silently ignored.
    [Theory]
    [InlineData("--synth", "--series", "ts.json")]
    [InlineData("--series", "ts.json", "--steps", "3")]
    [InlineData("--series", "ts.json", "--start", "2024-01-01")]
    public void Cli_a_015_gda_replay_refuses_flags_its_source_does_not_read(params string[] flags)
    {
        CliProcess.Result r = CliProcess.RunBuilt(new[] { "gda-replay" }.Concat(flags).ToArray());
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("gda-replay:", r.StdErr, StringComparison.Ordinal);
    }

    // cli-a-023 (#160): a bare case run with --ticks N and --once (or --enableExport) silently ignored --ticks.
    [Theory]
    [InlineData("--once")]
    [InlineData("--enableExport")]
    public void Cli_a_023_ticks_with_a_single_solve_is_refused(string single)
    {
        CliProcess.Result r = CliProcess.RunBuilt("case14", "--ticks", "2", single);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--ticks N runs the live loop", r.StdErr, StringComparison.Ordinal);
        Assert.Contains($"so --ticks 2 and {single} cannot be given together", r.StdErr, StringComparison.Ordinal);
    }

    // #160: with both single-solve flags, the refusal names both; the documented solve-export recipe (--once with
    // --enableExport, no --ticks) is not a conflict and still writes its export.
    [Fact]
    public void Bug160_ticks_with_both_single_solve_flags_names_both_and_once_with_export_still_runs()
    {
        CliProcess.Result r = CliProcess.RunBuilt("case14", "--once", "--ticks", "2", "--enableExport");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--once and --enableExport run one solve instead, so --ticks 2 and --once and --enableExport cannot be given together", r.StdErr, StringComparison.Ordinal);

        string dir = TestTemp.Under("gridsim-bug160-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string export = Path.Combine(dir, "case14-solve.json");
            CliProcess.Result ok = CliProcess.RunBuilt("case14", "--once", "--enableExport=" + export);
            Assert.True(ok.ExitCode == 0, ok.ToString());
            Assert.True(File.Exists(export), "the solve export is written");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    }

    // cli-c-014 (#274): a repeated switch stayed in the list after one a.Remove, where the positional readers disagreed
    // ('scuc --no-line-limits --no-line-limits --top 5 case14' loaded case '5'). It is refused like a repeated flag.
    [Theory]
    [InlineData("scuc", "--no-line-limits")]
    [InlineData("dcopf", "--prices")]
    [InlineData("iec60909", "--all-buses")]
    [InlineData("g74", "--no-decay")]
    public void Cli_c_014_a_repeated_switch_is_refused(string verb, string sw)
    {
        CliProcess.Result r = CliProcess.RunBuilt(verb, sw, sw, "case14");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"{sw} given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // studies-015 (#379): a model-assignments parameter outside the double range threw a FormatException from GetDouble,
    // which neither Parse nor ParseModels converts (an internal error in dynamics-study --model-assignments).
    [Fact]
    public void Studies015_an_out_of_range_model_parameter_is_an_input_error()
    {
        string json = """
            { "schema": "gridsim-model-assignments/1",
              "userModels": [ { "machine": { "bus": 1, "id": "1" }, "model": "MODEL", "parameters": { "R": 1e400 } } ] }
            """.Replace("MODEL", UserModelLibrary.Ids.First(), StringComparison.Ordinal);
        var ex = Assert.Throws<InvalidDataException>(() =>
            ModelAssignmentsFile.Parse(System.Text.Encoding.UTF8.GetBytes(json), P("assign.json"), null, 0.01));
        // On .NET 10 the number reads as infinity (no FormatException), and the user model refuses it as an input error.
        Assert.StartsWith("model assignments: a user model was refused: ", ex.Message, StringComparison.Ordinal);
    }

    // studies-004 (#366): GicFile.Load and RasFile.ReadFile read the whole file with no size limit, where the sibling
    // readers go through InputFileLimits.
    [Fact]
    public void Studies004_gic_and_ras_files_are_held_to_the_input_size_limit()
    {
        string file = P("big.json");
        File.WriteAllText(file, "{ \"schema\": \"x\" }");
        using (GridSim.Core.IO.InputFileLimits.Scope(4))
        {
            Assert.Throws<GridSim.Core.IO.InputFileTooLargeException>(() => GridSim.Core.Analysis.Gic.GicFile.Load(file));
            Assert.Throws<GridSim.Core.IO.InputFileTooLargeException>(() => GridSim.Core.Analysis.Ras.RasFile.ReadFile(file));
        }
    }

    // analysis-002 (#68): exhaustive N-1-1 had no combination limit (ANA-18 fixed only N-k): n(n-1) ordered pairs and n
    // corrective LPs were built before any solve. 4,500 parallel circuits give 20,245,500 ordered pairs, over the limit;
    // the refusal comes before any LP is built.
    [Fact]
    public void Analysis002_exhaustive_n_1_1_is_held_to_the_combination_limit()
    {
        var model = new GridModel
        {
            Name = "wide", BaseMva = 100,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132), new Bus(2, BusType.Pq, Pd: 30, Qd: 10, BaseKv: 132) },
            Generators = new[] { new Generator(1, Pg: 30, Vg: 1.0, Qmin: -100, Qmax: 100, Pmax: 100) },
            Branches = Enumerable.Range(0, 4500).Select(_ => new Branch(1, 2, 0.01, 0.1)).ToArray(),
        };
        var ex = Assert.Throws<ArgumentException>(() => ContingencyAnalysis.ScreenNMinus1Minus1Report(model, exhaustive: true));
        Assert.Contains("ordered outage pairs", ex.Message, StringComparison.Ordinal);
    }

    // final-005 (#392): ByName trimmed the name for the alias switch only, so ' LFP' was unknown while ' lead-acid ' was read.
    [Theory]
    [InlineData(" LFP")]
    [InlineData("nmc\n")]
    public void Final005_a_chemistry_name_is_trimmed_for_every_preset(string name)
        => Assert.Equal(name.Trim(), GridSim.Core.Storage.BatteryChemistryLibrary.ByName(name).Name, StringComparer.OrdinalIgnoreCase);

    // final-006 (#393): the lookup table threw IndexOutOfRangeException for NaN (BinarySearch puts NaN before index 0).
    [Fact]
    public void Final006_a_lookup_table_maps_nan_to_nan()
    {
        var t = new GridSim.Core.Storage.LookupTable(new[] { 0.0, 1.0 }, new[] { 2.0, 4.0 });
        Assert.True(double.IsNaN(t[double.NaN]));
        Assert.Equal(3.0, t[0.5]);
    }

    // corerest-031 (#239): NiceStep looped for ever on a span that overflowed to infinity and gave a zero step below
    // about 1e-308; ordinary spans keep their step.
    [Fact]
    public void Corerest031_nice_step_is_finite_for_extreme_spans()
    {
        (double big, _) = GridSim.Core.Presentation.Workbench.PlotBuilders.NiceStep(double.PositiveInfinity, 5);
        Assert.True(double.IsFinite(big) && big > 0, big.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        (double tiny, _) = GridSim.Core.Presentation.Workbench.PlotBuilders.NiceStep(1e-310, 5);
        Assert.True(tiny > 0);
        Assert.Equal((2.0, 0), GridSim.Core.Presentation.Workbench.PlotBuilders.NiceStep(10, 5));
    }

    // corerest-009 (#105): the logical name set as given and its ASP.NET form both set was resolved silently (the name as
    // given won), against GR-719's ambiguity refusal.
    [Fact]
    public void Corerest009_a_secret_set_as_given_and_in_its_environment_form_is_refused()
    {
        string name = "GridSimQ6Test" + Guid.NewGuid().ToString("N") + ":Key";
        string aspNet = name.Replace(":", "__", StringComparison.Ordinal);
        try
        {
            Environment.SetEnvironmentVariable(name, "direct");
            Assert.True(GridSim.Core.Security.EnvironmentSecretStore.Instance.TryGet(name, out string? only));
            Assert.Equal("direct", only);
            Environment.SetEnvironmentVariable(aspNet, "aspnet");
            var ex = Assert.Throws<InvalidOperationException>(() => GridSim.Core.Security.EnvironmentSecretStore.Instance.TryGet(name, out _));
            Assert.Contains(aspNet, ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("aspnet", ex.Message, StringComparison.Ordinal);   // never the values
            Assert.DoesNotContain("direct", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable(aspNet, null);
        }
    }

    // protection-009 (#150): the peak scan cast its sample count to int unchecked: a long window overflowed to a negative
    // count and the scan was skipped. It is refused above MaxPeakSamples; an ordinary window is scanned as before.
    [Fact]
    public void Protection009_a_peak_window_beyond_the_sample_limit_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GridSim.Core.Protection.ShortCircuit.Iec61363.Iec61363Waveform.Peak(_ => 1.0, 50.0, 1e6));
        (double peak, _) = GridSim.Core.Protection.ShortCircuit.Iec61363.Iec61363Waveform.Peak(t => t, 50.0, 0.02);
        Assert.True(peak >= 0.02 - 1e-12);
    }
}
