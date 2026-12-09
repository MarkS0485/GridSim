using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GridSim.Cli;
using GridSim.Core.Diagnostics;
using GridSim.Core.Estimation;
using GridSim.Core.IO;
using GridSim.Core.Journal;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug job, code-only pass 8 (2026-11-29): the breaking-change map's scopes, and the fixes after it.
/// </summary>
public sealed class Regression1129Queue8Tests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-q8-" + Guid.NewGuid().ToString("N"));

    public Regression1129Queue8Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    private static string Root() => CliProcess.Root();

    /// <summary>
    /// The options of a verb-scoped entry that deliberately name runs of verbs outside its list: the change reaches every
    /// verb that takes the option (a global switch or the shared result writer), or one more verb that reads the same input.
    /// </summary>
    private static readonly HashSet<(string Id, string Option)> CrossVerbOptions = new()
    {
        ("B31", "--csv"),             // every writer verb's CSV cells
        ("B31", "--pv-out"),          // cpf writes the same PV-curve CSV
        ("B50", "--engine"),          // pf --engine fdxb / fdbx with an X = 0 branch
        ("B53", "--csv"),             // the shared writer's derived CSV names
        ("B100", "--importLicence"),  // a global switch: any verb imports the key
        ("B103", "--journal"),        // any journaled run's outputs
        ("B104", "--journal"),        // any journaled run's snapshot store
        ("B122", "--asset-dynamics"), // a global switch: any verb's asset-dynamics run builds the asset class library
        ("B127", "--catalog"),        // fleet reads the same event catalogue
    };

    /// <summary>
    /// #440: <see cref="BreakingChangeMap.Explain"/> names an entry for a run that carries any of its options, whatever
    /// the verb. That is the point of an option on an entry with no verb list (B3's --dyr-extended), but on an entry with
    /// one, an option that another verb also takes named the entry for that verb's runs too (B39 rpc --listen for
    /// interpose --listen, B75 evidence --stagger for fleet --stagger). Each option of a verb-scoped entry is now taken
    /// by no other verb (by the per-verb flag sets of ch. 19), or is one of the listed deliberate cross-verb options.
    /// </summary>
    [Fact]
    public void Map440_a_verb_scoped_entry_lists_only_options_no_other_verb_takes()
    {
        string md = File.ReadAllText(Path.Combine(Root(), "docs", "manual", "0019 CLI reference.md")).Replace("\r\n", "\n");
        string src = File.ReadAllText(Path.Combine(Root(), "src", "GridSim.Cli", "Program.cs"));
        string[] lines = md.Split('\n');
        List<VerbHelp.Section> sections = VerbHelp.Sections(lines);
        List<string> verbs = Regex.Matches(src, @"rest\[0\]\.Equals\(""([a-z][\w-]*)""").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(verbs.Count > 30, $"verb scan found only {verbs.Count} verbs");
        var accepted = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (string v in verbs)
            if (VerbFlags.Accepted(md, v, CliOutput.WriterVerbs.Contains(v)) is { } set) accepted[v] = set;

        var problems = new List<string>();
        IReadOnlyList<BreakingChange> map = BreakingChangeMap.Default.Entries;
        foreach (BreakingChange b in map)
        {
            if (b.Verbs.Count == 0 || b.Verbs.Contains("*")) continue;
            HashSet<string> own = b.Verbs.Select(v => VerbHelp.Find(sections, lines, v)?.Title).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string o in b.Options)
            {
                if (CrossVerbOptions.Contains((b.Id, o))) continue;
                List<string> others = accepted.Where(kv => kv.Value.Contains(o) && !b.Verbs.Contains(kv.Key)
                        && VerbHelp.Find(sections, lines, kv.Key)?.Title is string t && !own.Contains(t))
                    .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (others.Count > 0) problems.Add($"{b.Id} lists {o}, which {string.Join(", ", others.Take(8))} also take");
            }
            // Every verb takes a JSON case, so ".json" in a verb-scoped entry names the entry for every verb's JSON run.
            if (b.InputFormats.Contains(".json", StringComparer.OrdinalIgnoreCase))
                problems.Add($"{b.Id} is verb-scoped and lists the .json input format");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The exceptions are live: each names an option its entry still lists.
        foreach ((string id, string option) in CrossVerbOptions)
            Assert.Contains(option, map.Single(b => b.Id == id).Options);
    }

    /// <summary>#440, through <see cref="BreakingChangeMap.Explain"/>: the runs the shared options used to catch.</summary>
    [Fact]
    public void Map440_shared_options_no_longer_name_other_verbs_runs()
    {
        BreakingChangeMap m = BreakingChangeMap.Default;
        IReadOnlyList<string> interpose = m.Explain("2.1.150", "2.1.176", "interpose", ["interpose", "--listen", "127.0.0.1:5020", "--protocol", "modbus"], []);
        foreach (string id in new[] { "B39", "B45", "B78", "B79" }) Assert.DoesNotContain(id, interpose);
        Assert.Contains("B101", interpose);

        IReadOnlyList<string> fleet = m.Explain("2.1.150", "2.1.176", "fleet", ["fleet", "--event", "x", "--stagger", "2", "--units", "10"], []);
        Assert.DoesNotContain("B75", fleet);
        Assert.Contains("B76", fleet);
        IReadOnlyList<string> evidence = m.Explain("2.1.150", "2.1.176", "evidence", ["evidence", "--event", "x", "--total-inertia", "5", "--inertia", "4"], []);
        Assert.DoesNotContain("B76", evidence);
        Assert.Contains("B75", evidence);

        IReadOnlyList<string> pf = m.Explain("2.1.150", "2.1.176", "pf", ["pf", "case.json"], ["/w/case.json"]);
        foreach (string id in new[] { "B104", "B105", "B106", "B107", "B108", "B110", "B111", "B122", "B124", "B125", "B127", "B128", "B130" })
            Assert.DoesNotContain(id, pf);

        // The bare case run keeps its entries through its own verb name ("run") rather than the global --ticks.
        IReadOnlyList<string> run = m.Explain("2.1.150", "2.1.176", "run", ["case9", "--ticks", "3"], []);
        Assert.Contains("B53", run);
        Assert.Contains("B109", run);
        IReadOnlyList<string> acopf = m.Explain("2.1.150", "2.1.176", "acopf", ["acopf", "case9", "--ticks", "3", "--once"], []);
        Assert.DoesNotContain("B53", acopf);
        Assert.DoesNotContain("B109", acopf);
    }

    private static readonly SolveExportMeta Meta = new("case9", "cpu", "test", "2026-11-29T00:00:00Z", 1.0, "test");

    private static JsonNode Case9Export(out GridModel model)
    {
        model = IeeeCases.Case9();
        var trace = new SolveTrace();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(model, new PowerFlowOptions { Trace = trace });
        Assert.True(r.Converged);
        return JsonNode.Parse(SolveExport.ToJson(model, r, trace, Meta))!;
    }

    /// <summary>io-008 (#155): a solve status that contradicts the converged flag is refused, both ways; a consistent
    /// document reads as before (the export of a capped solve keeps converged false with MaxIterations).</summary>
    [Fact]
    public void Io008_a_status_that_contradicts_the_converged_flag_is_refused()
    {
        JsonNode doc = Case9Export(out _);
        Assert.Equal("Converged", (string?)doc["solve"]!["status"]);
        Assert.True(SolveImport.Read(doc.ToJsonString()).Result.Converged);

        JsonNode unsolved = doc.DeepClone();
        unsolved["solve"]!["converged"] = false;
        var ex = Assert.Throws<InvalidDataException>(() => SolveImport.Read(unsolved.ToJsonString()));
        Assert.Contains("solve.status 'Converged' contradicts \"converged\": false", ex.Message, StringComparison.Ordinal);

        JsonNode solved = doc.DeepClone();
        solved["solve"]!["status"] = "NonFinite";
        ex = Assert.Throws<InvalidDataException>(() => SolveImport.Read(solved.ToJsonString()));
        Assert.Contains("solve.status 'NonFinite' contradicts \"converged\": true", ex.Message, StringComparison.Ordinal);

        JsonNode capped = doc.DeepClone();
        capped["solve"]!["converged"] = false;
        capped["solve"]!["status"] = "MaxIterations";
        PowerFlowResult back = SolveImport.Read(capped.ToJsonString()).Result;
        Assert.False(back.Converged);
        Assert.Equal(PowerFlowStatus.MaxIterations, back.Status);
    }

    /// <summary>io-008 (#155): the line-flow rows must be one per model branch, in the model's order; an empty list is read
    /// as before.</summary>
    [Fact]
    public void Io008_line_flow_rows_must_follow_the_model_branches()
    {
        JsonNode doc = Case9Export(out GridModel model);
        JsonArray flows = doc["result"]!["lineFlows"]!.AsArray();
        Assert.Equal(model.Branches.Count, flows.Count);
        Assert.Equal(model.Branches.Count, SolveImport.Read(doc.ToJsonString()).Result.LineFlows.Count);

        JsonNode shortList = doc.DeepClone();
        shortList["result"]!["lineFlows"]!.AsArray().RemoveAt(0);
        var ex = Assert.Throws<InvalidDataException>(() => SolveImport.Read(shortList.ToJsonString()));
        Assert.Contains($"{model.Branches.Count - 1} line-flow row(s) but its model has {model.Branches.Count} branch(es)", ex.Message, StringComparison.Ordinal);

        JsonNode swapped = doc.DeepClone();
        JsonNode row0 = swapped["result"]!["lineFlows"]![0]!;
        row0["from"] = model.Branches[0].To;
        row0["to"] = model.Branches[0].From;
        ex = Assert.Throws<InvalidDataException>(() => SolveImport.Read(swapped.ToJsonString()));
        Assert.Contains("line-flow row 0 runs", ex.Message, StringComparison.Ordinal);

        JsonNode none = doc.DeepClone();
        none["result"]!["lineFlows"] = new JsonArray();
        Assert.Empty(SolveImport.Read(none.ToJsonString()).Result.LineFlows);
    }

    // ---- null rows and readers ------------------------------------------------------------------------------------

    /// <summary>numerics2-008 (#298) and numerics2-009 (#300): a null measurement list, and an undefined kind or end.</summary>
    [Fact]
    public void Numerics2_008_009_a_null_list_and_an_undefined_kind_or_end_are_refused_by_name()
    {
        string file = P("m.json");
        File.WriteAllText(file, """{ "schema": "gridsim-measurements/1", "case": "case9", "baseMva": 100, "takenUtc": "2024-03-01T12:00:00Z", "measurements": null }""");
        var ex = Assert.Throws<InvalidDataException>(() => MeasurementSet.Load(file));
        Assert.Contains("'measurements' is null", ex.Message, StringComparison.Ordinal);

        GridModel c9 = IeeeCases.Case9();
        var kind = new MeasurementSet { Case = "case9", Measurements = [new Measurement((MeasurementKind)99, 1.0, 0.01, Bus: 1)] };
        ex = Assert.Throws<InvalidDataException>(() => kind.Validate(c9));
        Assert.Contains("measurement #0: kind 99 is not a defined measurement kind", ex.Message, StringComparison.Ordinal);
        Branch b0 = c9.Branches[0];
        var end = new MeasurementSet { Case = "case9", Measurements = [new Measurement(MeasurementKind.PFlowMw, 10.0, 0.5, From: b0.From, To: b0.To, End: (BranchEnd)7)] };
        ex = Assert.Throws<InvalidDataException>(() => end.Validate(c9));
        Assert.Contains("measurement #0: end 7 is not a defined branch end", ex.Message, StringComparison.Ordinal);
        // A defined row still validates.
        new MeasurementSet { Case = "case9", Measurements = [new Measurement(MeasurementKind.PFlowMw, 10.0, 0.5, From: b0.From, To: b0.To)] }.Validate(c9);
    }

    /// <summary>io3-012 (#335): a null source, a null spectrum and a null spectrum component are the file's data errors.</summary>
    [Fact]
    public void Io3_012_null_entries_in_a_harmonic_source_set_are_refused()
    {
        const string Head = """{ "schema": "gridsim-harmonics/1", "case": "case9", "baseMva": 100, "sources": """;
        string file = P("h.json");
        File.WriteAllText(file, Head + "[ null ] }");
        var ex = Assert.Throws<InvalidDataException>(() => HarmonicSourceSet.Load(file));
        Assert.Contains("source #0 is null", ex.Message, StringComparison.Ordinal);

        File.WriteAllText(file, Head + """[ { "bus": 5, "sourceType": "x", "fundamentalCurrentPu": 0.5, "spectrum": null } ] }""");
        ex = Assert.Throws<InvalidDataException>(() => HarmonicSourceSet.Load(file));
        Assert.Contains("source #0 (bus 5) has a null \"spectrum\"", ex.Message, StringComparison.Ordinal);

        File.WriteAllText(file, Head + """[ { "bus": 5, "sourceType": "x", "fundamentalCurrentPu": 0.5, "spectrum": [ null ] } ] }""");
        ex = Assert.Throws<InvalidDataException>(() => HarmonicSourceSet.Load(file));
        Assert.Contains("the spectrum holds a null component", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>studies-003 (#365), studies-011 (#373), studies-013 (#375): a [null] row in a study document is an input
    /// error (exit 1) naming it, not an internal error.</summary>
    [Fact]
    public void Studies_003_011_013_null_rows_in_a_study_are_input_errors()
    {
        string rel = P("rel.json");
        File.WriteAllText(rel, """{ "schemaVersion": 1, "study": "reliability-network", "method": "enumeration", "case": { "builtIn": "case9", "sha256": "00" }, "groups": { "path": "g.json" }, "failureData": [ null ], "loadPoints": [], "hoursPerYear": 8760, "acVerification": { "enabled": false } }""");
        CliProcess.Result r = CliProcess.RunBuilt("reliability-network", rel);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null", r.StdErr, StringComparison.Ordinal);

        string prob = P("prob.json");
        File.WriteAllText(prob, """{ "schemaVersion": 1, "study": "adequacy", "seed": 7, "units": [ null ], "load": { "constantMw": 120, "hours": 1 }, "methods": [ {"method":"convolution","samples":1} ] }""");
        r = CliProcess.RunBuilt("probabilistic", prob);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null", r.StdErr, StringComparison.Ordinal);

        string harm = P("harm.json");
        File.WriteAllText(harm, """{ "schemaVersion": 1, "study": "harmonic-assess", "pcc": { "lineKv": 11, "sscMva": 60, "xOverR": 10 }, "equipment": [ null ] }""");
        r = CliProcess.RunBuilt("harmonic-assess", harm);
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("Array rows cannot be null (at $.equipment[0])", r.StdErr, StringComparison.Ordinal);
    }

    /// <summary>dynamics3-009 (#336): a long-term input saved with a UTF-8 BOM is read past the BOM (it was "not valid
    /// JSON"); here the document is then refused for what it lacks, not for the BOM.</summary>
    [Fact]
    public void Dynamics3_009_a_long_term_input_with_a_bom_is_parsed()
    {
        byte[] body = System.Text.Encoding.UTF8.GetBytes("""{ "schema": "gridsim-long-term/1" }""");
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. body];
        var plain = Assert.Throws<InvalidDataException>(() => GridSim.Core.Dynamics.LongTerm.LongTermCase.Parse(body, IeeeCases.Case9()));
        var bom = Assert.Throws<InvalidDataException>(() => GridSim.Core.Dynamics.LongTerm.LongTermCase.Parse(withBom, IeeeCases.Case9()));
        Assert.DoesNotContain("not valid JSON", bom.Message, StringComparison.Ordinal);
        Assert.Equal(plain.Message, bom.Message);
    }

    // ---- CLI lows ---------------------------------------------------------------------------------------------------

    /// <summary>cli-a-007 (#89): an empty --dir / --mpc value on the bare case run is a usage error (exit 2), not an
    /// internal error from Path.GetFullPath("").</summary>
    [Fact]
    public void Cli_a_007_an_empty_dir_or_mpc_value_is_a_usage_error()
    {
        CliProcess.Result dir = CliProcess.RunBuilt("--dir", "");
        Assert.True(dir.ExitCode == 2, dir.ToString());
        Assert.Contains("error: --dir expected a case folder path but got ''", dir.StdErr, StringComparison.Ordinal);
        CliProcess.Result mpc = CliProcess.RunBuilt("--mpc=");
        Assert.True(mpc.ExitCode == 2, mpc.ToString());
        Assert.Contains("error: --mpc expected a MATPOWER .m file path but got ''", mpc.StdErr, StringComparison.Ordinal);
    }

    /// <summary>cli-a-008 (#90): chain --bess whose report cannot be written (its folder is a file) exits 1, not 2.</summary>
    [Fact]
    public void Cli_a_008_a_chain_storage_report_that_cannot_be_written_exits_1()
    {
        string blocker = P("blocker");
        File.WriteAllText(blocker, "a file where the report folder would go");
        CliProcess.Result r = CliProcess.RunBuilt("chain", "case9", "--steps", "2", "--bess", "lfp:5:10:20", "--out", Path.Combine(blocker, "r.md"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("error: chain storage:", r.StdErr, StringComparison.Ordinal);
    }

    private (int Exit, string[] Lines) RpcSession(params string[] requests)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet")
        {
            WorkingDirectory = _dir, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = new System.Text.UTF8Encoding(false),
        };
        psi.ArgumentList.Add(CliProcess.BuiltCliDll());
        psi.ArgumentList.Add("rpc");
        psi.Environment["GRIDSIM_CRASH_DIR"] = Path.Combine(_dir, "crash");
        psi.Environment.Remove("GRIDSIM_LICENCE");
        psi.Environment["GRIDSIM_LICENCE_FILE"] = Path.Combine(_dir, CliProcess.IsolatedLicenceFileName);
        using System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)!;
        Task<string> err = p.StandardError.ReadToEndAsync();
        Task<string> outText = p.StandardOutput.ReadToEndAsync();
        foreach (string req in requests) p.StandardInput.Write(req + "\n");
        p.StandardInput.Close();
        Assert.True(p.WaitForExit(180_000), "rpc did not finish");
        p.WaitForExit();
        _ = err.Result;
        return (p.ExitCode, outText.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>cli-b-002 (#86) and cli-b-003 (#87): a run-verb timeout_s beyond int milliseconds, and the '=' form of the
    /// endpoint's own result flags, are bad arguments refused before any child starts.</summary>
    [Fact]
    public void Cli_b_002_003_rpc_refuses_an_unrepresentable_timeout_and_the_equals_form_of_json()
    {
        (_, string[] lines) = RpcSession(
            """{"id":1,"op":"run-verb","verb":"pf","args":["case9"],"timeout_s":1e7}""",
            """{"id":2,"op":"run-verb","verb":"pf","args":["case9","--json=mine.json"]}""",
            """{"id":3,"op":"shutdown"}""");
        Assert.True(lines.Length >= 2, string.Join("\n", lines));
        using (JsonDocument a = JsonDocument.Parse(lines[0]))
        {
            Assert.Equal("bad-argument", a.RootElement.GetProperty("error").GetProperty("kind").GetString());
            Assert.Contains("\"timeout_s\" must be at most 2147483.647 s", a.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        using (JsonDocument b = JsonDocument.Parse(lines[1]))
        {
            Assert.Equal("bad-argument", b.RootElement.GetProperty("error").GetProperty("kind").GetString());
            Assert.Contains("--json is the endpoint's to give", b.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        Assert.False(File.Exists(P("mine.json")));
    }

    /// <summary>dynamics2-018 (#311): a line-constants result with no sequence reduction refuses per-unit values with a
    /// marked domain refusal (same type and message as before), which the emt3 verb reports as an input error.</summary>
    [Fact]
    public void Dynamics2_018_no_sequence_constants_is_a_marked_domain_refusal()
    {
        var r = new GridSim.Core.Lines.LineConstantsResult("carson", "s", 50.0, 100.0, [], [], new System.Numerics.Complex[0, 0],
            new double[0, 0], new System.Numerics.Complex[0, 0], new double[0, 0], new System.Numerics.Complex[0, 0], new double[0, 0],
            null, "no sequence reduction for this geometry", 0.0);
        var ex = Assert.Throws<InvalidOperationException>(() => r.PositiveSequencePerUnit(1.0, 11.0, 100.0));
        Assert.Equal("no sequence reduction for this geometry", ex.Message);
        Assert.True(DomainRefusal.IsMarked(ex));
    }

    /// <summary>corerest-023 (#200): scaling a case with no slack bus is refused by name (it threw LINQ's "Sequence
    /// contains no matching element"); a case with its slack scales as before.</summary>
    [Fact]
    public void Corerest_023_a_slack_less_case_is_refused_by_name_when_scaled()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel noSlack = c9.CopyWith(buses: c9.Buses.Select(b => b.Type == BusType.Slack ? b with { Type = BusType.Pv } : b).ToList());
        var ex = Assert.Throws<InvalidOperationException>(() => GridSim.Core.Simulation.GridScenario.AtLoad(noSlack, 1.1));
        Assert.Contains("needs a slack bus to re-balance on", ex.Message, StringComparison.Ordinal);
        Assert.Equal(c9.Buses.Count, GridSim.Core.Simulation.GridScenario.AtLoad(c9, 1.1).Buses.Count);
    }

    /// <summary>io-007 (#146): a bus name with a control character XML 1.0 cannot carry is the CIM writer's refusal
    /// (InvalidDataException), not an ArgumentException from the XmlWriter.</summary>
    [Fact]
    public void Io007_a_control_character_in_a_name_is_a_cim_export_refusal()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel bad = c9.CopyWith(buses: c9.Buses.Select((b, i) => i == 0 ? b with { Name = "bus" + (char)1 } : b).ToList());
        var ex = Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.Cim.CgmesWriter.Write(bad));
        Assert.Contains("a character XML 1.0 cannot carry", ex.Message, StringComparison.Ordinal);
        _ = GridSim.Core.IO.Cim.CgmesWriter.Write(c9);   // a clean case still writes
    }

    /// <summary>io-010 (#166): a binary COMTRADE recording whose time stamps outgrow the 32-bit field is refused with an
    /// ArgumentException naming the limit (it threw an OverflowException); ASCII has no such field and still writes.</summary>
    [Fact]
    public void Io010_a_binary_comtrade_stamp_beyond_32_bits_is_refused_by_name()
    {
        var s = new GridSim.Core.IO.Comtrade.ComtradeSeries("STN", "SIM", new[] { 0.0, 5000.0 },
            new[] { new GridSim.Core.IO.Comtrade.ComtradeSeriesChannel("IA", "A", "kA", new[] { -3.0, 3.0 }) },
            Array.Empty<GridSim.Core.IO.Comtrade.ComtradeSeriesStatus>());
        var ex = Assert.Throws<ArgumentException>(() => GridSim.Core.IO.Comtrade.ComtradeWriter.Write(s,
            new GridSim.Core.IO.Comtrade.ComtradeWriteOptions { FileType = GridSim.Core.IO.Comtrade.ComtradeFileType.Binary }));
        Assert.Contains("beyond the binary format's 32-bit field", ex.Message, StringComparison.Ordinal);
        _ = GridSim.Core.IO.Comtrade.ComtradeWriter.Write(s);
    }

    /// <summary>corerest-008 (#104): a reserved Windows device name inside the confined folder is a device path (it passed
    /// as a plain file inside the base); an ordinary name still passes.</summary>
    [Fact]
    public void Corerest_008_a_reserved_device_name_inside_the_base_is_refused_on_windows()
    {
        string nul = Path.Combine(_dir, "NUL.txt");
        string? refusal = GridSim.Core.Security.PathConfinement.Refusal("NUL.txt", nul, _dir);
        if (OperatingSystem.IsWindows()) Assert.Equal("a network or device path", refusal);
        else Assert.Null(refusal);
        Assert.Null(GridSim.Core.Security.PathConfinement.Refusal("plain.txt", Path.Combine(_dir, "plain.txt"), _dir));
    }

    /// <summary>io-019 (#230): the input limit holds while reading, so a file whose reported length is 0 (a device, a FIFO,
    /// /proc) is refused at the limit instead of being read until memory runs out; text and bytes read as before.</summary>
    [Fact]
    public void Io019_the_input_limit_holds_while_reading()
    {
        string path = P("in.txt");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b', (byte)'c']);
        Assert.Equal(File.ReadAllText(path), InputFileLimits.ReadAllText(path));
        Assert.Equal(File.ReadAllBytes(path), InputFileLimits.ReadAllBytes(path));
        if (!OperatingSystem.IsWindows())
            using (InputFileLimits.Scope(4096))
            {
                Assert.Throws<InputFileTooLargeException>(() => InputFileLimits.ReadAllBytes("/dev/zero"));
                Assert.Throws<InputFileTooLargeException>(() => InputFileLimits.ReadAllText("/dev/zero"));
            }
    }

    /// <summary>final-007 (#394): a frozen distributed config whose supplied delays are rebuilt in a fresh dictionary with
    /// the same values is not a change; a different delay still is.</summary>
    [Fact]
    public void Final_007_supplied_delays_are_compared_by_value_in_the_freeze()
    {
        static GridSim.Core.Dynamics.Distributed.DistributedConfig Dist(double tau) => new()
        {
            EnablePropagation = true,
            ProvidedTauSeconds = new Dictionary<(int From, int To), double> { [(1, 2)] = tau },
        };
        var shared = new GridSim.Core.Dynamics.DynamicsConfig { Distributed = Dist(0.25) };
        GridSim.Core.Assets.FrozenParameterSet frozen = GridSim.Core.Assets.FrozenParameterSet.Freeze("anchor", shared);
        Assert.Empty(frozen.Differences(shared with { Distributed = Dist(0.25) }));
        Assert.Contains(frozen.Differences(shared with { Distributed = Dist(0.5) }), l => l.StartsWith("Distributed (", StringComparison.Ordinal));
        Assert.Contains(frozen.Differences(shared with { Distributed = null }), l => l.StartsWith("Distributed (", StringComparison.Ordinal));
    }

    /// <summary>io3-007 (#328): validate reports a manifest's network file reached through a link out of the case folder
    /// as outside it and does not read it (the textual inside test passed it).</summary>
    [Fact]
    public void Io3_007_validate_does_not_follow_a_link_out_of_the_case_folder()
    {
        string caseDir = P("case");
        string outside = P("outside");
        Directory.CreateDirectory(caseDir);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "net.json"), "{}");
        string link = Path.Combine(caseDir, "sub");
        try { Directory.CreateSymbolicLink(link, outside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }   // no link rights here
        string manifest = Path.Combine(caseDir, "case.json");
        File.WriteAllText(manifest, """{ "schema": "gridsim-case/2", "name": "linked", "system": { "baseMva": 100, "frequencyHz": 50 }, "network": ["sub/net.json"] }""");
        GridSim.Core.IO.Json.Schema.V2DocumentReport report = GridSim.Core.IO.Json.Schema.V2DocumentValidator.ValidateFiles(
            new[] { manifest }, Path.Combine(Root(), "schemas", "v2"))[0];
        Assert.Contains(report.Errors, e => e.Message.Contains("lies outside the case folder", StringComparison.Ordinal));
    }
}
