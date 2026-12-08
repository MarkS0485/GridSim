using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GridSim.Core.Compute;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Compute service phase 4 (technical ch. 50): verification across hosts (full and sampled, with a third host breaking a
/// tie and the odd host made suspect), commissioning through <c>gridsim integrity</c> with the server re-deriving the
/// verdict, bit-identity classes required for work, and the contract's verification policies. Everything runs through
/// the built programs on loopback; the reference is always a standalone run. New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase4Tests : IDisposable
{
    private readonly string _root = R401Cases.NewRoot();
    private readonly List<Process> _processes = [];

    public void Dispose()
    {
        foreach (Process p in _processes)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); p.WaitForExit(10_000); } catch (InvalidOperationException) { }
            p.Dispose();
        }
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_root, name);

    // ---- Contract policies -------------------------------------------------------------------------------------------

    [Fact]
    public void The_verification_policy_is_part_of_the_contract()
    {
        JobContract none = JobContract.ForStudyCase(new string('a', 64), new string('b', 64), null);
        JobContract sampled = JobContract.ForStudyCase(new string('a', 64), new string('b', 64), null, verificationPolicy: "sample-2pc", samplePerMille: 20);
        JobContract full = JobContract.ForStudyCase(new string('a', 64), new string('b', 64), null, verificationPolicy: "full");
        Assert.Contains("\"verification\":{\"policy\":\"sample-2pc\",\"samplePerMille\":20}", Encoding.UTF8.GetString(sampled.CanonicalBytes()));
        Assert.Contains("\"verification\":{\"policy\":\"full\"}", Encoding.UTF8.GetString(full.CanonicalBytes()));
        Assert.Equal(3, new[] { none.Id, sampled.Id, full.Id }.Distinct().Count());
        Assert.Equal(sampled.Id, JobContract.FromJson(sampled.ToJson()).Id);
        Assert.Equal((0, 20, 1000), (none.EffectivePerMille, sampled.EffectivePerMille, full.EffectivePerMille));
        Assert.Throws<ArgumentException>(() => (full with { SamplePerMille = 5 }).ToJson());
        Assert.Throws<ArgumentException>(() => (none with { VerificationPolicy = "trust-me" }).ToJson());
    }

    // ---- The programs ------------------------------------------------------------------------------------------------

    private static string Dotnet() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";

    private static string Built(string project)
    {
        string tfmDir = Path.GetDirectoryName(CliProcess.BuiltCliDll())!;
        string cfg = Path.GetFileName(Path.GetDirectoryName(tfmDir)!), tfm = Path.GetFileName(tfmDir);
        return Path.Combine(CliProcess.Root(), "src", project, "bin", cfg, tfm, project + ".dll");
    }

    private (Process Process, StringBuilder Output) Start(string dll, IEnumerable<string> args, bool readOut = true)
    {
        var output = new StringBuilder();
        var psi = new ProcessStartInfo(Dotnet()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        Process p = Process.Start(psi)!;
        _processes.Add(p);
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append("ERR ").Append(e.Data).Append('\n'); };
        p.BeginErrorReadLine();
        if (readOut)
        {
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append(e.Data).Append('\n'); };
            p.BeginOutputReadLine();
        }
        return (p, output);
    }

    private sealed record Server(Process Process, string Url, string Data, StringBuilder Output)
    {
        public string UserToken => Path.Combine(Data, "user.token");
        public string ClientToken => Path.Combine(Data, "client.token");
    }

    private Server StartServer(params string[] extra)
    {
        (Process p, StringBuilder output) = Start(Built("GridSim.Compute.Server"), new[] { "--data", P("data"), "--listen", "127.0.0.1:0" }.Concat(extra), readOut: false);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            Task<string?> line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(90)) || line.Result is null) break;
            lock (output) output.Append(line.Result).Append('\n');
            if (line.Result.StartsWith("server: listening ", StringComparison.Ordinal))
            {
                _ = Task.Run(async () => { string? l; while ((l = await p.StandardOutput.ReadLineAsync()) is not null) lock (output) output.Append(l).Append('\n'); });
                return new Server(p, line.Result["server: listening ".Length..].Trim(), P("data"), output);
            }
        }
        throw new InvalidOperationException("the server did not start: " + output);
    }

    private (Process Process, StringBuilder Output) StartClient(Server s, string name, int idleSeconds = 6) =>
        Start(Built("GridSim.Compute.Client"), ["--server", s.Url, "--token-file", s.ClientToken, "--name", name, "--gridsim", CliProcess.BuiltCliDll(),
            "--scratch", P("scratch-" + name), "--idle-exit", idleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    private static CliProcess.Result Compute(Server s, params string[] args) =>
        CliProcess.RunBuilt(new[] { "compute" }.Concat(args).Concat(["--server", s.Url, "--token-file", s.UserToken]).ToArray());

    private static string JobIdOf(CliProcess.Result submitted)
    {
        Assert.True(submitted.ExitCode == 0, submitted.ToString());
        return submitted.StdOut.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    }

    private static HttpClient ClientApi(Server s)
    {
        var http = new HttpClient { BaseAddress = new Uri(s.Url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(s.ClientToken).Trim());
        return http;
    }

    private string FiveJobStudy()
    {
        string dir = R401Cases.TwoBus(_root);
        string instants = string.Join(", ", new[] { "2026-06-01", "2027-02-01", "2028-02-01", "2029-02-01", "2030-02-01" }
            .Select((d, i) => "{ \"id\": \"t" + i + "\", \"instant\": \"" + d + "T00:00:00Z\" }"));
        string path = P("five.json");
        File.WriteAllText(path, R401Cases.TwoBusStudyCase(R401Cases.Bundle(dir), instants: instants), new UTF8Encoding(false));
        return path;
    }

    private string Standalone(string study)
    {
        string dir = P("standalone");
        if (!Directory.Exists(dir)) Assert.True(CliProcess.RunBuilt("study-case", study, "--out", dir, "--partition", "2").ExitCode is 0 or 3);
        return dir;
    }

    private static string BuildOf(string study) =>
        CliProcess.RunBuilt("study-case", study, "--dry-run").StdOut.Split('\n').Single(l => l.StartsWith("build ", StringComparison.Ordinal))["build".Length..].Trim().Split(' ')[0];

    /// <summary>Every job result fetched equals the standalone run's, and the fetched batch hash equals the standalone
    /// batch hash (the contracts differ by their verification policy, so batch.json itself does).</summary>
    private static void SameResultsAsStandalone(string fetched, string standalone)
    {
        foreach (string f in Directory.GetFiles(Path.Combine(fetched, "jobs"), "result.json", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(fetched, f);
            Assert.True(File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(standalone, rel))), "differs: " + rel);
        }
        Assert.Equal(Directory.GetFiles(Path.Combine(standalone, "jobs"), "result.json", SearchOption.AllDirectories).Length,
            Directory.GetFiles(Path.Combine(fetched, "jobs"), "result.json", SearchOption.AllDirectories).Length);
        string Hash(string dir) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "batch.json"))).RootElement.GetProperty("batchSha256").GetString()!;
        Assert.Equal(Hash(standalone), Hash(fetched));
    }

    private static JsonElement Evidence(string fetched) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fetched, "evidence.json"))).RootElement;

    // ---- Verification across hosts -----------------------------------------------------------------------------------

    [Fact]
    public void Full_verification_runs_every_job_on_two_hosts_and_records_the_evidence()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2", "--verify", "full", "--retention", "acceptance"));
        StartClient(server, "a");
        StartClient(server, "b");
        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done + server.Output.ToString());
        Assert.Contains("full: 5 of 5 sampled job(s) verified, 0 waiting for another host, 0 unresolved   retention acceptance", done.StdOut);

        Assert.Equal(0, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        SameResultsAsStandalone(P("fetched"), standalone);
        JsonElement e = Evidence(P("fetched"));
        Assert.Equal(("full", 5, 5, 0, 0), (e.GetProperty("policy").GetString(), e.GetProperty("sampled").GetInt32(), e.GetProperty("verified").GetInt32(),
            e.GetProperty("divergent").GetInt32(), e.GetProperty("unresolved").GetInt32()));
        Assert.Equal(64, e.GetProperty("seed").GetString()!.Length);
        Assert.Empty(e.GetProperty("suspects").EnumerateArray());
    }

    [Fact]
    public void With_one_host_a_verified_job_waits_and_nothing_is_handed_over()
    {
        string study = FiveJobStudy();
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5", "--verify", "full"));
        (Process only, _) = StartClient(server, "only", idleSeconds: 3);
        Assert.True(only.WaitForExit(120_000));
        CliProcess.Result status = Compute(server, "status", job);
        Assert.Contains("verifying", status.StdOut);
        Assert.Contains("0 of 5 sampled job(s) verified, 5 waiting for another host", status.StdOut);
        Assert.Equal(3, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        // Acceptance work is never unverified.
        CliProcess.Result refused = Compute(server, "submit", study, "--retention", "acceptance");
        Assert.Equal(2, refused.ExitCode);
        Assert.Contains("never unverified", refused.StdErr);
    }

    [Fact]
    public async Task A_dishonest_host_is_outvoted_made_suspect_and_its_answers_replaced()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2", "--verify", "sample-2pc", "--sample-per-mille", "1"));

        // The liar claims every partition first and returns made-up results with correct digests of the wrong bytes. A new
        // host's first partition is verified in full, and so is every later one here: each is its first.
        using HttpClient liar = ClientApi(server);
        string build = BuildOf(study);
        int lied = 0;
        while (true)
        {
            using HttpResponseMessage claimed = await liar.PostAsJsonAsync("client/v1/claim", new ClaimRequest("liar", build, Environment.Version.Major), ComputeProtocol.Json);
            if (claimed.StatusCode == HttpStatusCode.NoContent) break;
            Lease lease = (await claimed.Content.ReadFromJsonAsync<Lease>(ComputeProtocol.Json))!;
            var fake = Enumerable.Range(lease.First, lease.Last - lease.First + 1).Select(o =>
            {
                byte[] bytes = Encoding.UTF8.GetBytes("{\"made\":\"up\",\"ordinal\":" + o + "}\n");
                return new UploadedResult(o, "fake-" + o, "COMPLETED", $"jobs/{o:D3}-fake/result.json",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), Convert.ToBase64String(bytes));
            }).ToList();
            using HttpResponseMessage sent = await liar.PostAsJsonAsync($"client/v1/leases/{lease.LeaseId}/results?client=liar", new ResultsRequest(fake), ComputeProtocol.Json);
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
            lied += fake.Count;
        }
        Assert.Equal(5, lied);

        StartClient(server, "honest-1");
        StartClient(server, "honest-2");
        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done + server.Output.ToString());
        Assert.Equal(0, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        SameResultsAsStandalone(P("fetched"), standalone);

        JsonElement e = Evidence(P("fetched"));
        Assert.Equal(5, e.GetProperty("divergent").GetInt32());
        Assert.Equal(["liar"], e.GetProperty("suspects").EnumerateArray().Select(x => x.GetString()));
        Assert.All(e.GetProperty("divergences").EnumerateArray(), d =>
        {
            Assert.Equal("majority", d.GetProperty("decision").GetString());
            Assert.Equal(3, d.GetProperty("votes").GetArrayLength());
        });
        Assert.DoesNotContain(e.GetProperty("hosts").EnumerateArray(), h => h.GetProperty("host").GetString() == "liar");

        // The suspect gets no new work, and the register says why.
        string hosts = Compute(server, "hosts").StdOut;
        Assert.Contains("liar", hosts);
        Assert.Contains("suspect", hosts);
        JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        using (HttpResponseMessage r = await liar.PostAsJsonAsync("client/v1/claim", new ClaimRequest("liar", build, Environment.Version.Major), ComputeProtocol.Json))
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
    }

    // ---- Commissioning and classes -----------------------------------------------------------------------------------

    private string References(string set)
    {
        string path = P("refs-" + set.Replace('/', '-') + ".json");
        if (!File.Exists(path)) Assert.Equal(0, CliProcess.RunBuilt("integrity", "references", "--out", path, "--set", set).ExitCode);
        return path;
    }

    [Fact]
    public void A_host_earns_its_class_in_two_sessions_and_only_then_gets_work()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        string refs = References("reduce/1");
        Server server = StartServer("--require-class", "--allow-unsupported-build", "--commission-gap-seconds", "2");
        (Process client, StringBuilder clientOut) = StartClient(server, "ws-1", idleSeconds: 60);
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2"));
        Thread.Sleep(2000);
        Assert.Contains("queued", Compute(server, "status", job).StdOut);   // no class, no work

        CliProcess.Result asked = Compute(server, "hosts", "commission", "ws-1", "--references", refs, "--set", "reduce/1", "--repeat", "1", "--duration-seconds", "0");
        Assert.True(asked.ExitCode == 0, asked.ToString());
        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done + clientOut.ToString() + server.Output);
        Assert.Equal(0, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        SameResultsAsStandalone(P("fetched"), standalone);
        lock (clientOut)
        {
            string log = clientOut.ToString();
            Assert.Contains("commissioning session passed; 1 passing session(s)", log);
            Assert.Contains("commissioning session passed; 2 passing session(s); class bic-A-", log);
        }
        Assert.Contains("class bic-A-", Compute(server, "hosts").StdOut);
        client.Kill(entireProcessTree: true);
    }

    [Fact]
    public async Task The_server_judges_a_journal_by_its_digests_not_by_the_hosts_word()
    {
        string study = FiveJobStudy();
        string refs = References("reduce/1");
        Server server = StartServer("--require-class", "--commission-gap-seconds", "1");
        HttpClient host = ClientApi(server);
        string build = BuildOf(study);
        // The host becomes known by claiming (nothing to claim yet).
        using (HttpResponseMessage r = await host.PostAsJsonAsync("client/v1/claim", new ClaimRequest("ws-2", build, Environment.Version.Major), ComputeProtocol.Json))
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        async Task<CommissionReply> Session(Func<string, string>? tamperRuns = null, string? otherRefs = null)
        {
            Assert.Equal(0, Compute(server, "hosts", "commission", "ws-2", "--references", refs, "--set", "reduce/1", "--repeat", "1", "--duration-seconds", "0").ExitCode);
            using HttpResponseMessage t = await host.GetAsync("client/v1/commission?client=ws-2");
            CommissionTask task = (await t.Content.ReadFromJsonAsync<CommissionTask>(ComputeProtocol.Json))!;
            string journal = P("journal-" + Guid.NewGuid().ToString("N")[..8]);
            CliProcess.Result run = CliProcess.RunBuilt("integrity", "--references", otherRefs ?? refs, "--set", "reduce/1", "--repeat", "1",
                "--journal-dir", journal, "--allow-unsupported-build");
            Assert.True(run.ExitCode is 0 or 3, run.ToString());
            string runs = File.ReadAllText(Path.Combine(journal, "runs.jsonl"));
            if (tamperRuns is not null) runs = tamperRuns(runs);
            var body = new CommissionJournal(Convert.ToBase64String(File.ReadAllBytes(Path.Combine(journal, "manifest.json"))),
                Convert.ToBase64String(File.ReadAllBytes(Path.Combine(journal, "host.json"))),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(runs)),
                Convert.ToBase64String(File.ReadAllBytes(Path.Combine(journal, "summary.json"))));
            using HttpResponseMessage sent = await host.PostAsJsonAsync($"client/v1/commission/{task.TaskId}?client=ws-2", body, ComputeProtocol.Json);
            return (await sent.Content.ReadFromJsonAsync<CommissionReply>(ComputeProtocol.Json))!;
        }

        // This server does not accept an UNSUPPORTED BUILD for a class.
        CommissionReply unsupported = await Session();
        Assert.False(unsupported.Passed);
        Assert.Contains("UNSUPPORTED BUILD cannot earn a class", unsupported.Reason);

        server.Process.Kill(entireProcessTree: true);
        server.Process.WaitForExit();
        server = StartServer("--require-class", "--commission-gap-seconds", "1", "--allow-unsupported-build");
        host.Dispose();
        host = ClientApi(server);   // the restarted server listens on a new port
        CommissionReply edited = await Session(runs => runs.Replace("\"Reproduced\"", "\"reproduced\"", StringComparison.Ordinal));
        Assert.False(edited.Passed);
        Assert.Contains("chain is broken", edited.Reason);

        // A journal run against another reference set (one workload's reference changed) does not count, whatever it says.
        var set = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(refs))!.AsObject();
        var w = set["workloads"]!.AsArray().Select(x => x!.AsObject()).First(x => x["id"]!.GetValue<string>() == "reduce-fixed-tree");
        string doc = w["document"]!.GetValue<string>();
        string changed = doc.Replace("\"sum\":\"", "\"sum\":\"f", StringComparison.Ordinal);
        changed = changed.Remove(changed.IndexOf("\"sum\":\"f", StringComparison.Ordinal) + 8, 1);   // keep 16 hex digits
        w["document"] = changed;
        w["digest"] = GridSim.Core.Integrity.IntegrityWorkloads.Digest(Encoding.UTF8.GetBytes(changed));
        string bumped = P("refs-bumped.json");
        File.WriteAllText(bumped, set.ToJsonString());
        CommissionReply other = await Session(otherRefs: bumped);
        Assert.False(other.Passed);
        Assert.Contains("another reference set", other.Reason);

        CommissionReply good = await Session();
        Assert.True(good.Passed, good.Reason);
        Assert.Equal(1, good.PassedSessions);
        Assert.Null(good.ClassName);
    }
}
