using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// CLI fixes from the ranked bug queue of the 2026-11-28/29 sweep (bug job, batch 2), run through the built CLI. Each
/// test fails without its fix.
/// </summary>
public sealed class Regression1129CliTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bq1129-cli-" + Guid.NewGuid().ToString("N"));

    public Regression1129CliTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(params string[] parts) => Path.Combine([_dir, .. parts]);

    /// <summary>A single-wire chain of <paramref name="n"/> nodes in the dist3ph-mesh format (as the CLI-08 test builds it).</summary>
    private static string Mesh(int n)
    {
        var nodes = new JsonArray();
        var branches = new JsonArray();
        for (int i = 0; i < n; i++)
        {
            nodes.Add(new JsonObject { ["name"] = "N" + i, ["wires"] = new JsonArray("a") });
            if (i > 0)
                branches.Add(new JsonObject
                {
                    ["name"] = "B" + i, ["from"] = "N" + (i - 1), ["to"] = "N" + i, ["wires"] = new JsonArray("a"),
                    ["r_ohm"] = new JsonArray(new JsonArray(0.01)), ["x_ohm"] = new JsonArray(new JsonArray(0.01)),
                });
        }
        return new JsonObject
        {
            ["schema"] = "gridsim-dist3ph-mesh/1", ["name"] = "big", ["nodes"] = nodes,
            ["sources"] = new JsonArray(new JsonObject { ["node"] = "N0", ["wires"] = new JsonArray("a"), ["magnitude_v"] = new JsonArray(1000), ["angle_deg"] = new JsonArray(0) }),
            ["branches"] = branches,
        }.ToJsonString();
    }

    // cli-c-029: dist-opt --mode phase-balance parsed and solved a dist3ph-mesh case with no licence gate (it called the
    // mesh parser directly), so a case dist3ph-mesh refuses at the free bus limit was solved. It is now refused the same way.
    [Fact]
    public void Cli_c_029_dist_opt_phase_balance_holds_a_mesh_case_to_the_bus_limit()
    {
        string file = P("big-mesh.json");
        File.WriteAllText(file, Mesh(1501));
        CliProcess.Result r = CliProcess.RunBuilt("dist-opt", file, "--mode", "phase-balance");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("1,501 buses", r.StdErr, StringComparison.Ordinal);
    }

    // cli-c-024: acopf-opt / acscopf / reconfig wrote --out with File.WriteAllText, outside the output policy: a target that
    // is an input of the run was replaced without a word, and a missing folder failed the run (DirectoryNotFoundException,
    // exit 1). The table now goes through CliFiles.Output, as dist-opt's does.
    [Fact]
    public void Cli_c_024_an_optimisation_result_table_creates_its_folder()
    {
        string res = Path.Combine(_dir, "new", "folder", "own.csv");
        CliProcess.Result r = CliProcess.RunBuilt("acopf-opt", "case9", "--objective", "losses", "--out", res);
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.True(File.Exists(res), r.ToString());
    }

    [Fact]
    public void Cli_c_024_an_optimisation_result_table_never_replaces_an_input_of_the_run()
    {
        const string genOutage = """
            function mpc = genout
            mpc.version = '2';
            mpc.baseMVA = 100;
            mpc.bus = [ 1 3 0 0 0 0 1 1 0 230 1 1.1 0.9; 2 2 100 0 0 0 1 1 0 230 1 1.1 0.9; ];
            mpc.gen = [ 1 0 0 100 -100 1 100 1 60 0; 2 0 0 100 -100 1 100 1 60 0; 2 0 0 100 -100 1 100 1 50 0; ];
            mpc.branch = [ 1 2 0 0.05 0 200 200 200 0 0 1 -360 360; ];
            mpc.gencost = [ 2 0 0 2 10 0; 2 0 0 2 5 0; 2 0 0 2 30 0; ];
            """;
        string mfile = P("genout.m");
        File.WriteAllText(mfile, genOutage);
        string ofile = P("outages.json");
        const string outages = "{\"format\":\"gridsim-scopf-outages/1\",\"outages\":[{\"generators\":[1]}]}";
        File.WriteAllText(ofile, outages);
        CliProcess.Result r = CliProcess.RunBuilt("acscopf", mfile, "--mode", "corrective", "--ramp-mw", "5", "--outages", ofile, "--out", ofile);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("An output never replaces an input", r.StdErr, StringComparison.Ordinal);
        Assert.Equal(outages, File.ReadAllText(ofile));
    }

    // cli-b-017: audit keygen wrote the private key with File.WriteAllText: default permissions (0644 under the usual
    // umask), through a link planted at the name after the File.Exists check, and left behind when the public key could not
    // be written. Each file is now created new, the private key 0600 on Linux and macOS, and a half pair is removed.
    [Fact]
    public void Cli_b_017_audit_keygen_leaves_no_private_key_when_the_public_key_cannot_be_written()
    {
        string priv = P("signing.pem");
        CliProcess.Result r = CliProcess.RunBuilt("audit", "keygen", priv, Path.Combine(_dir, "no-such-folder", "public.pem"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.False(File.Exists(priv), r.ToString());
    }

    [Fact]
    public void Cli_b_017_audit_keygen_writes_the_private_key_for_its_owner_only()
    {
        string priv = P("signing.pem"), pub = P("public.pem");
        CliProcess.Result ok = CliProcess.RunBuilt("audit", "keygen", priv, pub);
        Assert.True(ok.ExitCode == 0, ok.ToString());
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", File.ReadAllText(priv), StringComparison.Ordinal);
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----", File.ReadAllText(pub), StringComparison.Ordinal);
        // The mode is checked on Linux and macOS (the old write gave 0644 under the usual umask 022). A link planted between
        // the existence check and the write is a race no test can stage reliably; CreateNew refuses any existing name.
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(priv));
    }

    // studies-017: fault-series did not fail loud on a model with no transformer winding data, as fault, fault-simultaneous,
    // iec60909 and protection-check do. A MATPOWER case's refusal (no earthed neutral) now also says the cause is missing
    // data (exit 1 as before: SeriesAndSimultaneousFaultTests pins it), and a no-winding model that does solve prints its
    // currents and exits 3 (that path is not exercised here: no bundled case reaches it).
    [Fact]
    public void Studies_017_fault_series_names_missing_winding_data()
    {
        CliProcess.Result r = CliProcess.RunBuilt("fault-series", "case9", "--branch", "3", "--open", "2");
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("earthed neutral", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("carries no transformer winding connections at all", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("reflects missing data", r.StdErr, StringComparison.Ordinal);
    }

    // cli-b-006: breaking-change validate opened every path a journal line records (File.Exists / ReadAllBytes on the token,
    // case-file and output paths), and import tested every path in a received result document's command line with
    // File.Exists: a UNC path made Windows open an SMB session to the named host. A recorded network or device path is now
    // refused before anything is opened (validate: CANNOT-REPLAY; import: the document is skipped). The device form
    // \\?\<local file> stands in for a UNC path here: it names a real file, so without the check the entry re-ran
    // IDENTICAL and the document was imported.
    private string Case14Copy(string name)
    {
        string p = P(name);
        File.Copy(Path.Combine(CliProcess.Root(), "data", "matpower", "lib", "case14.m"), p);
        return p;
    }

    [Fact]
    public void Cli_b_006_validate_refuses_a_recorded_network_or_device_path_before_opening_it()
    {
        string work = P("work");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(P("j"));
        string journal = P("j", "journal.jsonl");
        string c14 = Case14Copy("case14.m");
        CliProcess.Result run = JournalTestSupport.Run(work, "--journal", journal, "pf", c14, "--json", "pf.json");
        Assert.True(run.ExitCode == 0, run.ToString());
        JournalTestSupport.FromAnotherBuild(journal);
        string device = @"\\?\" + c14;
        string[] lines = File.ReadAllLines(journal).Where(l => l.Length > 0).Select(l =>
        {
            JsonNode n = JsonNode.Parse(l)!;
            foreach (JsonNode? t in n["tokens"]!.AsArray())
                if ((string?)t!["kind"] == "input") t["abs"] = device;
            return n.ToJsonString();
        }).ToArray();
        File.WriteAllText(journal, string.Concat(lines.Select(l => l + "\n")), new System.Text.UTF8Encoding(false));

        string report = P("v.json");
        CliProcess.Result v = JournalTestSupport.Run(_dir, "breaking-change", "validate", "--journal", journal, "--json", report);
        Assert.True(v.ExitCode == 1, v.ToString());
        using JsonDocument d = JsonDocument.Parse(File.ReadAllText(report));
        JsonElement e = Assert.Single(d.RootElement.GetProperty("tables").GetProperty("entries").EnumerateArray());
        Assert.Equal("CANNOT-REPLAY", e.GetProperty("status").GetString());
        Assert.Equal($"refused: a recorded path is a network or device path ({device})", e.GetProperty("reason").GetString());
    }

    [Fact]
    public void Cli_b_006_import_skips_a_result_document_whose_command_line_names_a_network_or_device_path()
    {
        string work = P("work");
        Directory.CreateDirectory(work);
        string c14 = Case14Copy("imp14.m");
        CliProcess.Result run = JournalTestSupport.Run(work, "pf", c14, "--json", "pf.json");
        Assert.True(run.ExitCode == 0, run.ToString());
        string doc = Path.Combine(work, "pf.json");
        JsonNode n = JsonNode.Parse(File.ReadAllText(doc))!;
        JsonArray args = n["args"]!.AsArray();
        int k = args.Select((x, i) => (x, i)).Single(q => (string?)q.x == c14).i;
        args[k] = @"\\?\" + c14;
        File.WriteAllText(doc, n.ToJsonString());

        Directory.CreateDirectory(P("j"));
        string journal = P("j", "journal.jsonl");
        CliProcess.Result imp = JournalTestSupport.Run(work, "breaking-change", "import", "pf.json", "--journal", journal);
        Assert.True(imp.ExitCode == 1, imp.ToString());
        Assert.Contains("0 result file(s) imported", imp.StdOut, StringComparison.Ordinal);
        Assert.Contains("names a network or device path", imp.StdErr, StringComparison.Ordinal);
        Assert.Equal(0, JournalTestSupport.Lines(journal));
    }

    // cli-a-013: evidence read --units, --stagger, --voll, --duration and --cf-inertia with no range check: a negative count
    // or stagger, or a VoLL or duration of 0 or less on the avoided-cost path, threw ArgumentOutOfRangeException from Core
    // (an internal error), and a 0 or negative --cf-inertia was simulated as given. Each is now a usage error naming the flag.
    [Theory]
    [InlineData("--units", "-1", "a whole number, 0 or more")]
    [InlineData("--stagger", "-5", "a number that is finite and 0 or more")]
    [InlineData("--voll", "0", "a number that is finite and above 0")]
    [InlineData("--duration", "-1", "a number that is finite and above 0")]
    [InlineData("--cf-inertia", "0", "a number that is finite and above 0")]
    public void Cli_a_013_evidence_refuses_an_out_of_range_number_as_a_usage_error(string flag, string value, string expected)
    {
        CliProcess.Result r = CliProcess.RunBuilt("evidence", "--event", "gb-2019-08-09", flag, value, "--out", P("ev"));
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"error: {flag} expected {expected} but got '{value}'", r.StdErr, StringComparison.Ordinal);
    }

    // cli-a-020: fleet read its budget, stagger, time constant, deadband and system inertia with no range check: a negative
    // one threw ArgumentOutOfRangeException from FleetSpec.Uniform (an internal error, after run-metadata.json was written)
    // and a 0 or negative --inertia was simulated. Each is now a usage error naming the flag, before any output.
    [Theory]
    [InlineData("--total-inertia", "-5", "a number that is finite and 0 or more")]
    [InlineData("--total-ffr", "-1", "a number that is finite and 0 or more")]
    [InlineData("--stagger", "-2", "a number that is finite and 0 or more")]
    [InlineData("--tau", "-0.5", "a number that is finite and 0 or more")]
    [InlineData("--deadband", "-0.1", "a number that is finite and 0 or more")]
    [InlineData("--inertia", "0", "a number that is finite and above 0")]
    public void Cli_a_020_fleet_refuses_an_out_of_range_number_as_a_usage_error(string flag, string value, string expected)
    {
        string outDir = P("fleet-" + flag.TrimStart('-'));
        CliProcess.Result r = CliProcess.RunBuilt("fleet", "--event", "gb-2019-08-09", flag, value, "--out", outDir);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains($"error: {flag} expected {expected} but got '{value}'", r.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(outDir, "run-metadata.json")), r.ToString());
    }

    // cli-a-019: crossval read crossval-diff.json from the run folder whatever this run's sidecar did, so a diff left by an
    // earlier run was printed (and audited) as the verdict of a run whose sidecar died; a diff the sidecar wrote but that
    // could not be read left the exit at 0 with no verdict. The old diff is removed before the sidecar starts, and a run
    // with no verdict it read exits 3. The sidecar is a stand-in script named by GRIDSIM_PYTHON (args: the script, the
    // export, --out, the diff path).
    private string FakeSidecar(string name, string windowsBody, string unixBody)
    {
        string path = P(name + (OperatingSystem.IsWindows() ? ".cmd" : ".sh"));
        File.WriteAllText(path, OperatingSystem.IsWindows() ? "@echo off" + NL + windowsBody + NL : "#!/bin/sh" + LF + unixBody + LF);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private const string NL = "\r\n", LF = "\n";

    [Fact]
    public void Cli_a_019_crossval_never_reads_an_earlier_runs_diff_as_this_runs_verdict()
    {
        string outDir = P("cv-stale");
        Directory.CreateDirectory(outDir);
        string diff = Path.Combine(outDir, "crossval-diff.json");
        File.WriteAllText(diff, "{" + Q("passed") + ":true," + Q("tolerance_pu") + ":1e-12," + Q("tolerance_rad") + ":1e-12," + Q("max_dva_rad") + ":0,"
            + Q("max_dva_deg") + ":0," + Q("buses_compared") + ":9," + Q("max_dvm_pu") + ":0}");
        string py = FakeSidecar("dies", "echo Traceback (most recent call last): 1>&2" + NL + "exit /b 1", "echo 'Traceback (most recent call last):' >&2" + LF + "exit 1");
        CliProcess.Result r = CliProcess.RunBuiltWithEnvironment(new Dictionary<string, string?> { ["GRIDSIM_PYTHON"] = py }, "crossval", "case9", "--out", outDir);
        Assert.True(r.ExitCode == 3, r.ToString());
        Assert.DoesNotContain("AGREES", r.StdOut, StringComparison.Ordinal);
        Assert.Contains("no verdict", r.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(diff), r.ToString());
    }

    [Fact]
    public void Cli_a_019_crossval_with_a_diff_it_cannot_read_is_not_a_pass()
    {
        string outDir = P("cv-unreadable");
        string py = FakeSidecar("old-shape", "echo {" + Q("buses_compared") + ": 9}> %4" + NL + "exit /b 0",
            "printf '{" + Q("buses_compared") + ": 9}' > " + Q("$4") + LF + "exit 0");
        CliProcess.Result r = CliProcess.RunBuiltWithEnvironment(new Dictionary<string, string?> { ["GRIDSIM_PYTHON"] = py }, "crossval", "case9", "--out", outDir);
        Assert.True(r.ExitCode == 3, r.ToString());
        Assert.Contains("could not parse diff", r.StdErr, StringComparison.Ordinal);
    }

    private static string Q(string s) => DQ + s + DQ;

    private const string DQ = "\"";

    // cli-b-001: rpc --listen confined every value an argument names to the working folder, but skipped any argument that
    // starts with a single dash as a flag. The CLI takes such a token as a value, and "-.." is an ordinary folder name, so
    // "--json -../../../x.json" wrote outside the folder. Only a "--" token is a flag now; a single-dash value is confined.
    [Fact]
    public void Cli_b_001_rpc_listen_confines_a_single_dash_value_to_the_working_folder()
    {
        string name = "escape-" + Guid.NewGuid().ToString("N") + ".json";
        string outside = Path.GetFullPath(Path.Combine(_dir, "..", name));
        char sep = Path.DirectorySeparatorChar;
        string climbing = "-.." + sep + ".." + sep + ".." + sep + name;
        Assert.Equal(outside, Path.GetFullPath(climbing, _dir));
        using System.Diagnostics.Process p = System.Diagnostics.Process.Start(RpcListenSupport.Rpc(_dir, "--listen", "127.0.0.1:0"))!;
        string? tokenFile = null;
        try
        {
            _ = p.StandardError.ReadToEndAsync();
            JsonElement banner = Regression1125SecurityTests.J(p.StandardOutput.ReadLine()!);
            tokenFile = banner.GetProperty("token_file").GetString();
            string token = RpcListenSupport.Token(banner);
            using var client = new System.Net.Sockets.TcpClient("127.0.0.1", RpcListenSupport.Port(banner));
            var (reader, writer) = RpcListenSupport.Streams(client);
            string Ask(string request) { writer.WriteLine(RpcListenSupport.With(request, token)); return reader.ReadLine()!; }

            JsonElement e = Regression1125SecurityTests.J(Ask(JsonSerializer.Serialize(new { id = 1, op = "run-verb", verb = "pf", args = new[] { "case9", "--json", climbing } })));
            Assert.True(e.GetProperty("status").GetString() == "error", e.ToString());
            Assert.Equal("bad-argument", e.GetProperty("error").GetProperty("kind").GetString());
            Assert.False(File.Exists(outside));
            Ask("{" + DQ + "id" + DQ + ":99," + DQ + "op" + DQ + ":" + DQ + "shutdown" + DQ + "}");
            Assert.True(p.WaitForExit(60_000));
        }
        finally
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            if (tokenFile is not null) try { File.Delete(tokenFile); } catch (IOException) { }
            if (File.Exists(outside)) File.Delete(outside);
        }
    }

    // cli-c-015: rpc --listen refused only rpc and serve as run-verb verbs, so a client holding the token could make the host
    // open a listener of its own (interpose), connect out to any address it can reach (pmu-ingest --live) or replace its
    // installed licence (licence import, or --importLicence in any verb's arguments). Each is now refused as a bad argument.
    [Fact]
    public void Cli_c_015_rpc_listen_refuses_verbs_that_open_endpoints_or_change_the_licence()
    {
        using System.Diagnostics.Process p = System.Diagnostics.Process.Start(RpcListenSupport.Rpc(_dir, "--listen", "127.0.0.1:0"))!;
        string? tokenFile = null;
        try
        {
            _ = p.StandardError.ReadToEndAsync();
            JsonElement banner = Regression1125SecurityTests.J(p.StandardOutput.ReadLine()!);
            tokenFile = banner.GetProperty("token_file").GetString();
            string token = RpcListenSupport.Token(banner);
            using var client = new System.Net.Sockets.TcpClient("127.0.0.1", RpcListenSupport.Port(banner));
            var (reader, writer) = RpcListenSupport.Streams(client);
            string Ask(string request) { writer.WriteLine(RpcListenSupport.With(request, token)); return reader.ReadLine()!; }
            string[][] refused =
            [
                ["interpose", "--protocol", "iec104", "--listen", "0.0.0.0:2404", "--allow-any-client"],
                ["pmu-ingest", "--live", "tcp://192.0.2.1:4712", "--channels", "map.json"],
                ["licence", "import", "x.gridsim"],
                ["pf", "case9", "--importLicence", "x.gridsim"],
                ["pf", "case9", "--importLicence=x.gridsim"],
            ];
            int id = 1;
            foreach (string[] job in refused)
            {
                JsonElement e = Regression1125SecurityTests.J(Ask(JsonSerializer.Serialize(new { id = id++, op = "run-verb", verb = job[0], args = job[1..] })));
                Assert.True(e.GetProperty("status").GetString() == "error", string.Join(" ", job) + ": " + e);
                Assert.Equal("bad-argument", e.GetProperty("error").GetProperty("kind").GetString());
                Assert.Contains("over --listen", e.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            }
            Ask("{" + DQ + "id" + DQ + ":99," + DQ + "op" + DQ + ":" + DQ + "shutdown" + DQ + "}");
            Assert.True(p.WaitForExit(60_000));
        }
        finally
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            if (tokenFile is not null) try { File.Delete(tokenFile); } catch (IOException) { }
        }
    }

    // ---- #72 cli-a-003, #108 cli-a-014, #161 cli-a-024: count and step flags ------------------------------------------

    [Theory]
    [InlineData("synth", "--scale", "0.02", "--iters", "0")]
    [InlineData("synth", "--scale", "0.02", "--oltc", "-1")]
    [InlineData("gda-replay", "--synth", "--case", "case9", "--steps", "0")]
    [InlineData("gda-replay", "--synth", "--case", "case9", "--step-min", "0")]
    [InlineData("gda-replay", "--synth", "--case", "case9", "--step-min", "-30")]
    public void A_count_below_one_or_a_step_not_above_zero_exits_2_naming_the_flag(params string[] args)
    {
        // Before: synth --iters 0 reported DID NOT CONVERGE (exit 3), --oltc -1 ran no OLTC pass (exit 0); gda-replay
        // --steps 0 replayed nothing and exited 0, and a zero or negative --step-min built repeated or backward times.
        CliProcess.Result r = CliProcess.RunBuilt(args.Concat(new[] { "--out", P("o-" + args[0] + "-" + args[^2].TrimStart('-')) }).ToArray());
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("error: " + args[^2] + " expected", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Replay_seconds_at_int_max_reads_the_whole_file()
    {
        // #161: seconds + 1 wrapped to int.MinValue, so Take read nothing and a valid trace was reported as 'No data.' (exit 1).
        var lines = new List<string> { "dtm,f" };
        for (int s = 0; s < 5; s++) lines.Add("2019-08-09 15:50:0" + s.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",50.0" + s.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.WriteAllLines(P("trace.csv"), lines);
        CliProcess.Result r = CliProcess.RunBuilt("replay", P("trace.csv"), "--seconds", "2147483647", "--frames", "2");
        Assert.DoesNotContain("No data.", r.StdOut + r.StdErr, StringComparison.Ordinal);
        Assert.True(r.ExitCode == 0, r.ToString());
    }

    // ---- #367 studies-005: an unknown case name is a usage error in the WP25-WP28 verbs --------------------------------

    [Theory]
    [InlineData("qv-modal", "case14x")]
    [InlineData("gic", "case14x", "--gic", "g.json", "--field", "1,0")]
    [InlineData("harmonic-pf", "case14x", "--spectra", "s.json")]
    [InlineData("harmonic-se", "case14x", "m.json")]
    public void An_unknown_case_name_exits_2_in_the_wp25_to_wp28_verbs(params string[] args)
    {
        // Each verb's own catch mapped the UnknownCaseException (an ArgumentException) to exit 1.
        CliProcess.Result r = CliProcess.RunBuilt(args);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("case14x", r.StdErr, StringComparison.Ordinal);
    }

    // ---- #70 cli-a-001: simdcheck --expect takes a tier name only ------------------------------------------------------

    [Theory]
    [InlineData("Sse128,Avx256")]
    [InlineData("2")]
    public void Simdcheck_expect_refuses_a_number_or_a_comma_list(string tier)
    {
        // Enum.TryParse read "Sse128,Avx256" as Sse128 | Avx256 = Avx512 and "2" as Avx256, and the gate ran (exit 0 or 3).
        CliProcess.Result r = CliProcess.RunBuilt("simdcheck", "--expect", tier);
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("--expect expected one of Avx512, Avx256, Sse128, Scalar", r.StdErr, StringComparison.Ordinal);
    }

    // ---- #282 cli-c-019: emt3 refuses a key given twice --------------------------------------------------------------

    [Fact]
    public void Emt3_refuses_a_key_given_twice()
    {
        // The R416 fault study with duration_s given twice: TryGetProperty took one copy and the study ran (exit 0).
        string file = P("dup.json");
        File.WriteAllText(file, """
            {"schema":"gridsim-emt3/1","time_step_s":5e-6,"duration_s":0.05,"duration_s":0.01,"sample_every":4,"frequency_hz":50,
             "buses":["S","F"],
             "sources":[{"name":"G","bus":"S","v_ll_rms":11000,"rs_ohm":0.5,"ls_h":0.01}],
             "branches":[{"name":"L","from":"S","to":"F","r1_ohm":1.0,"l1_h":0.02,"r0_ohm":3.0,"l0_h":0.06}],
             "faults":[{"name":"FLT","bus":"F","phases":"abc","r_ohm":0.01,"at_s":0.0205}],
             "outputs":[{"name":"ia","kind":"current","target":"L","phase":"a"}]}
            """);
        CliProcess.Result r = CliProcess.RunBuilt("emt3", file, "--json", P("dup-out.json"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("'duration_s' is given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // ---- #188 cli-b-018: pmu-ingest --live udp://<host name> -------------------------------------------------------

    [Fact]
    public void Pmu_ingest_live_udp_with_a_host_name_is_a_usage_error()
    {
        // IPAddress.Parse("localhost") threw an unhandled FormatException (an internal error).
        CliProcess.Result r = CliProcess.RunBuilt("pmu-ingest", "--live", "udp://localhost:47716", "--live-frames", "1", "--live-seconds", "1");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("binds an IP address", r.StdErr, StringComparison.Ordinal);
    }

    // ---- #133 cli-b-012: a quoted VIRTUAL_ENV ------------------------------------------------------------------------

    [Fact]
    public void A_quoted_virtual_env_finds_its_interpreter()
    {
        // The test stripped the quotes but the join kept them, so the venv interpreter was never found.
        bool win = OperatingSystem.IsWindows();
        string dir = win ? @"C:\venvs\gs" : "/opt/venvs/gs";
        string py = win ? Path.Combine(dir, "Scripts", "python.exe") : Path.Combine(dir, "bin", "python");
        IReadOnlyList<GridSim.Cli.PythonLocator.Candidate> c = GridSim.Cli.PythonLocator.Candidates(
            name => name == GridSim.Cli.PythonLocator.VirtualEnvVariable ? "\"" + dir + "\"" : null, win, f => f == py, out string? err);
        Assert.Null(err);
        Assert.Contains(py, c.Select(x => x.Command));
    }

    // ---- #112 cli-b-005 / #114 cli-b-007: breaking-change import ------------------------------------------------------

    [Fact]
    public void Breaking_change_import_skips_documents_whose_members_are_not_strings()
    {
        // GetString on a number threw InvalidOperationException: an internal error part-way through the import.
        string docs = P("docs");
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(docs, "a.json"), """{"schema": 1, "args": ["pf"]}""");
        File.WriteAllText(Path.Combine(docs, "b.json"), """{"schema": "gridsim-cli-result/1", "tool": 5, "args": ["pf", "case14"]}""");
        File.WriteAllText(Path.Combine(docs, "c.json"), """{"schema": "gridsim-cli-result/1", "tool": "gridsim 2.1.073", "args": ["pf", 14]}""");
        CliProcess.Result r = JournalTestSupport.Run(_dir, "breaking-change", "import", "docs", "--journal", P("j.jsonl"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("0 result file(s) imported", r.StdOut, StringComparison.Ordinal);
        Assert.Contains("3 file(s) skipped", r.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Breaking_change_import_infers_the_run_folder_from_a_dot_folder_output_path()
    {
        // TrimStart('.') ate the dot of ".res", so ".res/pf.json" did not match the document's path and the run folder
        // was taken as the document's own folder.
        string work = P("work");
        Directory.CreateDirectory(work);
        Assert.Equal(0, JournalTestSupport.Run(work, "pf", "case14", "--json", ".res/pf.json").ExitCode);
        string journal = P("j2.jsonl");
        CliProcess.Result imp = JournalTestSupport.Run(work, "breaking-change", "import", ".res", "--journal", journal);
        Assert.True(imp.ExitCode == 0, imp.ToString());
        IReadOnlyList<GridSim.Core.Journal.JournalLine> lines = GridSim.Core.Journal.JournalFile.Read(journal);
        Assert.Single(lines);
        // The same folder, not necessarily the same spelling: on macOS the child reports /private/var for /var (a link).
        string cwd = lines[0].Entry!.Cwd;
        File.WriteAllText(Path.Combine(work, "here.marker"), "");
        Assert.True(File.Exists(Path.Combine(cwd, "here.marker")), $"recorded {cwd}, expected the folder {work}");
        Assert.Equal(Path.GetFileName(work), Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar)));
    }

    // ---- #132 cli-b-011: an output whose name starts with the journal's stem ---------------------------------------

    [Fact]
    public void A_journaled_output_named_like_the_journal_is_still_recorded()
    {
        // Every file beside run.jsonl whose name started with "run" was taken as the journal's own and dropped.
        string work = P("jw");
        Directory.CreateDirectory(work);
        string journal = Path.Combine(work, "run.jsonl");
        CliProcess.Result r = JournalTestSupport.Run(work, "--journal", journal, "pf", "case14", "--json", "run-pf.json");
        Assert.True(r.ExitCode == 0, r.ToString());
        IReadOnlyList<GridSim.Core.Journal.JournalLine> lines = GridSim.Core.Journal.JournalFile.Read(journal);
        Assert.Single(lines);
        Assert.Contains(lines[0].Entry!.Outputs, o => o.CwdRel == "run-pf.json");
        Assert.DoesNotContain(lines[0].Entry!.Outputs, o => o.CwdRel is "run.jsonl" or "run.jsonl.lock");
    }

    // ---- #124 cli-a-017: harmonics --spectra ---------------------------------------------------------------------------

    [Fact]
    public void Harmonics_spectra_missing_file_is_an_input_error_and_a_repeat_is_refused()
    {
        CliProcess.Result missing = CliProcess.RunBuilt("harmonics", "case9", "--spectra", P("no-such-spectra.json"));
        Assert.True(missing.ExitCode == 1, missing.ToString());
        Assert.Contains("failed to load --spectra", missing.StdErr, StringComparison.Ordinal);
        CliProcess.Result twice = CliProcess.RunBuilt("harmonics", "case9", "--spectra", P("a.json"), "--spectra", P("b.json"));
        Assert.True(twice.ExitCode == 2, twice.ToString());
        Assert.Contains("--spectra was given more than once", twice.StdErr, StringComparison.Ordinal);
    }

    // ---- #202 cli-b-019: case-diff of a manifest whose lists hold a non-string -------------------------------------

    [Theory]
    [InlineData("""{"schema": "gridsim-case/2", "network": [1]}""")]
    [InlineData("""{"schema": "gridsim-case/2", "network": [null]}""")]
    public void Case_diff_refuses_a_manifest_list_item_that_is_not_a_file_name(string manifest)
    {
        // GetString on a number threw InvalidOperationException, and null reached Inside: an internal error.
        File.WriteAllText(P("m1.json"), manifest);
        File.WriteAllText(P("m2.json"), manifest);
        CliProcess.Result r = CliProcess.RunBuilt("case-diff", P("m1.json"), P("m2.json"));
        Assert.True(r.ExitCode == 1, r.ToString());
        Assert.Contains("must be a file name", r.StdErr, StringComparison.Ordinal);
    }

    // ---- #237 cli-c-002: scopf --contingencies out of range or repeated ---------------------------------------------

    [Fact]
    public void Scopf_names_a_contingency_index_outside_the_case_or_listed_twice()
    {
        CliProcess.Result outside = CliProcess.RunBuilt("scopf", "case9", "--contingencies", "99");
        Assert.True(outside.ExitCode == 1, outside.ToString());
        Assert.Contains("branch index 99 is not in the case", outside.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", outside.StdErr, StringComparison.Ordinal);
        CliProcess.Result twice = CliProcess.RunBuilt("scopf", "case9", "--contingencies", "3,3");
        Assert.True(twice.ExitCode == 1, twice.ToString());
        Assert.Contains("branch index 3 is listed twice", twice.StdErr, StringComparison.Ordinal);
    }
}
