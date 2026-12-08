using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSim.Core.Compute;
using GridSim.Core.Integrity;
using Xunit;

namespace GridSim.Tests;

/// <summary>One reference set made by this build on this machine, shared by the integrity tests (making it runs every
/// workload twice).</summary>
public sealed class IntegrityReferencesFixture : IDisposable
{
    public string Dir { get; } = TestTemp.Under("gridsim-integrity-refs-" + Guid.NewGuid().ToString("N"));
    public string References => Path.Combine(Dir, "refs.json");

    public IntegrityReferencesFixture()
    {
        Directory.CreateDirectory(Dir);
        CliProcess.Result r = CliProcess.RunBuilt("integrity", "references", "--out", References, "--set", "all");
        if (r.ExitCode != 0) throw new InvalidOperationException("could not make the reference set: " + r);
    }

    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
}

/// <summary>
/// Compute service phase 3 (technical ch. 51): <c>gridsim integrity</c>, the shared hash chain, the canonical output, the
/// execution contract, divergence reporting, the journal and its verification, export, interruption and soak. This is a
/// development build, so the runs that compare use <c>--allow-unsupported-build</c> and a reference set this build made;
/// the refusal without that flag is tested too. New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase3IntegrityTests(IntegrityReferencesFixture fixture) : IClassFixture<IntegrityReferencesFixture>, IDisposable
{
    private readonly string _root = R401Cases.NewRoot();
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }
    private string P(string name) => Path.Combine(_root, name);

    private static CliProcess.Result Integrity(params string[] args) => CliProcess.RunBuilt(["integrity", .. args]);

    private CliProcess.Result Run(string journal, params string[] args) =>
        Integrity(["--references", fixture.References, "--allow-unsupported-build", "--journal-dir", journal, .. args]);

    private static List<JsonObject> Lines(string journal) => ChainedJsonl.Read(Path.Combine(journal, "runs.jsonl"));

    // ---- The shared chain and the canonical output -------------------------------------------------------------------

    [Fact]
    public void The_chain_finds_an_edited_removed_or_reordered_line()
    {
        string path = P("chain.jsonl");
        File.WriteAllBytes(path, []);
        string genesis = ChainedJsonl.Hash("genesis"u8);
        string head = genesis;
        for (int i = 1; i <= 4; i++) head = ChainedJsonl.Append(path, new JsonObject { ["n"] = i, ["text"] = "line " + i }, i, head);
        ChainVerification ok = ChainedJsonl.Verify(path, genesis);
        Assert.True(ok.Valid);
        Assert.Equal((4, head), (ok.Count, ok.HeadHash));
        Assert.False(ChainedJsonl.Verify(path, ChainedJsonl.Hash("other"u8)).Valid);

        string[] lines = File.ReadAllLines(path);
        File.WriteAllText(path, string.Join("\n", lines.Select((l, i) => i == 1 ? l.Replace("line 2", "line 9") : l)) + "\n");
        Assert.Contains("line 3 does not link", ChainedJsonl.Verify(path, genesis).Problem);
        File.WriteAllText(path, string.Join("\n", new[] { lines[0], lines[2], lines[1], lines[3] }) + "\n");
        Assert.False(ChainedJsonl.Verify(path, genesis).Valid);
        File.WriteAllText(path, string.Join("\n", lines.Take(3)) + "\n");
        ChainVerification cut = ChainedJsonl.Verify(path, genesis);
        Assert.True(cut.Valid);   // a cut tail is found by the closing digest kept elsewhere, not by the chain
        Assert.NotEqual(head, cut.HeadHash);
        File.WriteAllText(path, string.Join("\n", lines) + "\n" + "{\"torn\":");
        Assert.Contains("no line end", ChainedJsonl.Verify(path, genesis).Problem);
    }

    [Fact]
    public void The_canonical_output_drops_run_identity_and_keeps_every_number_as_written()
    {
        string doc = "{\"schema\":\"gridsim-cli-result/1\",\"tool\":\"gridsim 1+a\",\"args\":[\"pf\",\"C:/x\"],\"buildStatus\":\"RELEASE\"," +
                     "\"summary\":{\"z\":1.0000000000000002,\"a\":2.5E-12},\"timings\":{\"solve\":3}}";
        string canonical = Encoding.UTF8.GetString(IntegrityWorkloads.Canonical(Encoding.UTF8.GetBytes(doc), "pf"));
        Assert.Equal("{\"schema\":\"gridsim-cli-result/1\",\"summary\":{\"a\":2.5E-12,\"z\":1.0000000000000002}}", canonical);
    }

    [Theory]
    [InlineData("AuthenticAMD", "23", "1", "amd-zen1")]
    [InlineData("AuthenticAMD", "23", "17", "amd-zen1")]
    [InlineData("AuthenticAMD", "23", "8", "none")]
    [InlineData("AuthenticAMD", "25", "1", "none")]
    [InlineData("GenuineIntel", "6", "85", "none")]
    [InlineData("unknown", "23", "1", "unidentified")]
    [InlineData("AuthenticAMD", "unknown", "1", "unidentified")]
    public void The_known_exception_comes_from_the_os_fields_only(string vendor, string family, string model, string expected) =>
        Assert.Equal(expected, IntegrityHost.KnownExceptionOf(vendor, family, model));

    // ---- Runs -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_clean_run_reproduces_and_its_journal_verifies()
    {
        string journal = P("j");
        CliProcess.Result r = Run(journal, "--set", "core/1", "--repeat", "2", "--host-label", "rack7-b04");
        Assert.True(r.ExitCode == 0, r.ToString());
        Assert.Contains("verdict: Reproduced", r.StdOut);
        Assert.Contains("It does not mean this machine is healthy", r.StdOut);
        List<JsonObject> lines = Lines(journal);
        Assert.Equal(4, lines.Count);
        Assert.All(lines, l => Assert.Equal("Reproduced", l["outcome"]!.GetValue<string>()));
        Assert.All(lines, l => Assert.Equal(l["reference_digest"]!.GetValue<string>(), l["observed_digest"]!.GetValue<string>()));
        JsonObject summary = (JsonObject)JsonNode.Parse(File.ReadAllBytes(Path.Combine(journal, "summary.json")))!;
        Assert.Equal("Reproduced", summary["verdict"]!.GetValue<string>());
        Assert.False(summary["class_eligible"]!.GetValue<bool>());   // 2 repeats, no soak, one set, a development build
        JsonObject host = (JsonObject)JsonNode.Parse(File.ReadAllBytes(Path.Combine(journal, "host.json")))!;
        Assert.Equal("rack7-b04", host["host_label"]!.GetValue<string>());
        Assert.StartsWith("h-", host["host_pseudonym"]!.GetValue<string>());

        CliProcess.Result show = Integrity("show", journal, "--verify");
        Assert.True(show.ExitCode == 0, show.ToString());
        Assert.Contains("verify    OK: 4 lines", show.StdOut);
    }

    [Fact]
    public void A_tampered_or_truncated_journal_fails_verification()
    {
        string journal = P("j");
        Assert.Equal(0, Run(journal, "--set", "reduce/1", "--repeat", "2").ExitCode);
        string runs = Path.Combine(journal, "runs.jsonl");
        string[] lines = File.ReadAllLines(runs);

        File.WriteAllText(runs, string.Join("\n", lines.Take(3)) + "\n");   // the last line removed
        CliProcess.Result cut = Integrity("show", journal, "--verify");
        Assert.Equal(3, cut.ExitCode);
        Assert.Contains("lines were removed or added", cut.StdOut);

        File.WriteAllText(runs, string.Join("\n", lines.Select((l, i) => i == 1 ? l.Replace("\"Reproduced\"", "\"Divergent\"") : l)) + "\n");
        CliProcess.Result edited = Integrity("show", journal, "--verify");
        Assert.Equal(3, edited.ExitCode);
        Assert.Contains("FAILED", edited.StdOut);
    }

    [Fact]
    public void Outside_the_contract_nothing_is_compared()
    {
        CliProcess.Result unsupported = Integrity("--references", fixture.References, "--journal-dir", P("a"), "--repeat", "1");
        Assert.Equal(3, unsupported.ExitCode);
        Assert.Contains("verdict: Outside contract", unsupported.StdOut);
        Assert.All(Lines(P("a")), l => Assert.StartsWith("unsupported-build", l["reason"]!.GetValue<string>()));
        Assert.All(Lines(P("a")), l => Assert.Null(l["observed_digest"]));

        CliProcess.Result threads = Run(P("b"), "--set", "core/1", "--repeat", "1", "--threads", "2");
        Assert.Equal(3, threads.ExitCode);
        Assert.All(Lines(P("b")), l => Assert.StartsWith("threads-not-declared", l["reason"]!.GetValue<string>()));

        // The workload that declares independence of the thread count reproduces at 2 and 4 threads.
        CliProcess.Result chunk = Run(P("c"), "--set", "reduce/1", "--workload", "reduce-parallel-chunk", "--repeat", "1", "--threads", "2");
        Assert.True(chunk.ExitCode == 0, chunk.ToString());
        // --threads above the machine's logical cores is refused (exit 2) by design, so 4 threads needs 4 cores.
        if (Environment.ProcessorCount >= 4)
            Assert.Equal(0, Run(P("c4"), "--set", "reduce/1", "--workload", "reduce-parallel-chunk", "--repeat", "1", "--threads", "4").ExitCode);
    }

    [Fact]
    public void A_one_ulp_difference_is_a_divergence_naming_the_field_and_its_distance()
    {
        // A copy of the reference set in which one value of case118-newton's reference document is one ulp higher.
        JsonObject set = (JsonObject)JsonNode.Parse(File.ReadAllBytes(fixture.References))!;
        JsonObject w = set["workloads"]!.AsArray().Select(x => (JsonObject)x!).Single(x => x["id"]!.GetValue<string>() == "case118-newton");
        string document = w["document"]!.GetValue<string>();
        using JsonDocument parsed = JsonDocument.Parse(document);
        JsonElement value = parsed.RootElement.GetProperty("summary").GetProperty("max_mismatch_pu");
        string raw = value.GetRawText();
        Assert.Equal(1, CountOf(document, raw));
        string bumped = Math.BitIncrement(value.GetDouble()).ToString("R", CultureInfo.InvariantCulture);
        string changed = document.Replace(raw, bumped, StringComparison.Ordinal);
        w["document"] = changed;
        w["digest"] = IntegrityWorkloads.Digest(Encoding.UTF8.GetBytes(changed));
        string refs = P("refs-bumped.json");
        File.WriteAllText(refs, set.ToJsonString());

        CliProcess.Result r = Integrity("--references", refs, "--allow-unsupported-build", "--journal-dir", P("j"), "--workload", "case118-newton", "--repeat", "1");
        Assert.Equal(3, r.ExitCode);
        Assert.Contains("verdict: Divergent", r.StdOut);
        Assert.Contains("A divergence means investigate. It does not mean the silicon is faulty.", r.StdOut);
        JsonObject line = Lines(P("j")).Single();
        JsonObject d = (JsonObject)line["divergence"]!;
        Assert.Equal("$.summary.max_mismatch_pu", d["first_field"]!.GetValue<string>());
        Assert.Equal("1", d["max_ulp"]!.GetValue<string>());
        Assert.Single(Directory.GetFiles(Path.Combine(P("j"), "divergences")));
    }

    /// <summary>Lines written so far to a file another process is appending to (read with sharing).</summary>
    private static int LinesSoFar(string path)
    {
        if (!File.Exists(path)) return 0;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd().Count(c => c == (char)10);
    }

    private static int CountOf(string text, string part)
    {
        int n = 0;
        for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    [Fact]
    public void Export_leaves_out_what_the_operator_names()
    {
        Assert.Equal(0, Run(P("j"), "--set", "reduce/1", "--repeat", "1").ExitCode);
        CliProcess.Result e = Integrity("export", P("j"), "--out", P("export.json"), "--omit", "host_pseudonym,cpu.brand");
        Assert.True(e.ExitCode == 0, e.ToString());
        string text = File.ReadAllText(P("export.json"));
        Assert.DoesNotContain("\"host_pseudonym\": \"h-", text);   // the name stays only in the "omitted" list
        Assert.DoesNotContain("\"brand\":", text);
        Assert.Contains("\"chain_verified\": true", text);
        Assert.Equal(1, Integrity("export", P("j"), "--out", P("export.json")).ExitCode);   // never overwrites
    }

    [Fact]
    public void A_soak_keeps_going_and_an_interrupted_run_leaves_a_verifiable_but_open_journal()
    {
        CliProcess.Result soak = Run(P("soak"), "--set", "reduce/1", "--workload", "reduce-fixed-tree", "--repeat", "1", "--duration", "3s");
        Assert.True(soak.ExitCode == 0, soak.ToString());
        Assert.True(Lines(P("soak")).Count > 1);
        Assert.True(JsonNode.Parse(File.ReadAllBytes(Path.Combine(P("soak"), "summary.json")))!["soak_seconds"]!.GetValue<long>() >= 3);

        // Killed part-way through a long soak: the lines written so far still chain; there is no summary.
        string journal = P("killed");
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in new[] { CliProcess.BuiltCliDll(), "integrity", "--references", fixture.References, "--allow-unsupported-build",
                     "--journal-dir", journal, "--set", "reduce/1", "--workload", "reduce-fixed-tree", "--repeat", "1", "--duration", "10m" })
            psi.ArgumentList.Add(a);
        using (Process p = Process.Start(psi)!)
        {
            var watch = Stopwatch.StartNew();
            string runs = Path.Combine(journal, "runs.jsonl");
            while (watch.Elapsed < TimeSpan.FromSeconds(90) && LinesSoFar(runs) < 2) Thread.Sleep(200);
            p.Kill(entireProcessTree: true);
            p.WaitForExit();
        }
        CliProcess.Result show = Integrity("show", journal);
        Assert.Equal(0, show.ExitCode);
        Assert.Contains("chain intact", show.StdOut);
        Assert.Contains("verdict   Inconclusive", show.StdOut);
        CliProcess.Result verify = Integrity("show", journal, "--verify");
        Assert.Equal(3, verify.ExitCode);
        Assert.Contains("no summary", verify.StdOut);
    }

    [Fact]
    public void List_usage_errors_and_input_errors()
    {
        CliProcess.Result list = Integrity("list");
        Assert.Equal(0, list.ExitCode);
        foreach (string s in new[] { "core/1", "lin/1", "iter/1", "reduce/1", "case118-newton", "amd-zen1" }) Assert.Contains(s, list.StdOut);

        Assert.Equal(2, Integrity("--gpu").ExitCode);
        Assert.Equal(2, Integrity("--gpu=rocm", "--repeat", "1").ExitCode);
        Assert.Equal(2, Integrity("--set", "nope").ExitCode);
        Assert.Equal(2, Integrity("--workload", "nope").ExitCode);
        Assert.Equal(2, Integrity("--repeat", "0").ExitCode);
        Assert.Equal(2, Integrity("--duration", "5x").ExitCode);
        Assert.Equal(2, Integrity("--core", "999").ExitCode);
        Assert.Equal(2, Integrity("--contract", "loose").ExitCode);
        Assert.Equal(2, Integrity("--repeat", "1", "--repeat", "2").ExitCode);
        Assert.Equal(2, Integrity("bogus").ExitCode);

        // A development build carries no reference set.
        CliProcess.Result none = Integrity("--repeat", "1", "--journal-dir", P("x"));
        Assert.Equal(1, none.ExitCode);
        Assert.Contains("carries no reference set", none.StdErr);
        // A journal folder in use is refused.
        Directory.CreateDirectory(P("busy"));
        File.WriteAllText(P("busy/other.txt"), "x");
        Assert.Equal(1, Run(P("busy"), "--set", "reduce/1", "--repeat", "1").ExitCode);
        // A damaged reference set is refused.
        File.WriteAllText(P("damaged.json"), File.ReadAllText(fixture.References).Replace("\"digest\": \"", "\"digest\": \"0", StringComparison.Ordinal));
        Assert.Equal(1, Integrity("--references", P("damaged.json"), "--journal-dir", P("y")).ExitCode);
        // show on a folder that is not a journal.
        Assert.Equal(1, Integrity("show", _root).ExitCode);
    }
}
