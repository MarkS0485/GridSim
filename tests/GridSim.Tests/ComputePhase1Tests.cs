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
/// Compute service phase 1 (technical ch. 50), end to end through the built programs: GridSim.Compute.Server,
/// GridSim.Compute.Client and <c>gridsim compute</c>, all on loopback. The reference is always a standalone
/// <c>gridsim study-case</c> run of the same study on the same build: every fetched job result and the fetched
/// <c>batch.json</c> must equal it byte for byte, whatever the number of clients, after a lost lease, and after a server
/// restart. New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase1Tests : IDisposable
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

    // ---- The programs ------------------------------------------------------------------------------------------------

    private static string Dotnet() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";

    private static string Built(string project)
    {
        string cli = CliProcess.BuiltCliDll();   // .../src/GridSim.Cli/bin/<cfg>/<tfm>/gridsim.dll
        string tfmDir = Path.GetDirectoryName(cli)!;
        string cfg = Path.GetFileName(Path.GetDirectoryName(tfmDir)!), tfm = Path.GetFileName(tfmDir);
        string dll = Path.Combine(CliProcess.Root(), "src", project, "bin", cfg, tfm, project + ".dll");
        Assert.True(File.Exists(dll), "not built: " + dll);
        return dll;
    }

    private Process Start(string dll, IEnumerable<string> args, StringBuilder output)
    {
        var psi = new ProcessStartInfo(Dotnet()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        Process p = Process.Start(psi)!;
        _processes.Add(p);
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append("ERR ").Append(e.Data).Append('\n'); };
        p.BeginErrorReadLine();
        return p;
    }

    private sealed record Server(Process Process, string Url, string Data, StringBuilder Output)
    {
        public string UserToken => Path.Combine(Data, "user.token");
        public string ClientToken => Path.Combine(Data, "client.token");
    }

    private Server StartServer(string data, params string[] extra)
    {
        var output = new StringBuilder();
        Process p = Start(Built("GridSim.Compute.Server"), new[] { "--data", data, "--listen", "127.0.0.1:0" }.Concat(extra), output);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            Task<string?> line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(90)) || line.Result is null) break;
            output.Append(line.Result).Append('\n');
            const string marker = "server: listening ";
            if (line.Result.StartsWith(marker, StringComparison.Ordinal))
            {
                string url = line.Result[marker.Length..].Trim();
                _ = Task.Run(async () => { string? l; while ((l = await p.StandardOutput.ReadLineAsync()) is not null) lock (output) output.Append(l).Append('\n'); });
                return new Server(p, url, data, output);
            }
        }
        throw new InvalidOperationException("the server did not start: " + output);
    }

    private Process StartClient(Server server, string name, params string[] extra)
    {
        var output = new StringBuilder();
        // The client runs the built gridsim unless the test names another program with its own --gridsim.
        string[] gridsim = extra.Contains("--gridsim") ? [] : ["--gridsim", CliProcess.BuiltCliDll()];
        Process p = Start(Built("GridSim.Compute.Client"),
            new[] { "--server", server.Url, "--token-file", server.ClientToken, "--name", name, "--scratch", P("scratch-" + name) }
                .Concat(gridsim).Concat(extra), output);
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Append(e.Data).Append('\n'); };
        p.BeginOutputReadLine();
        return p;
    }

    private static CliProcess.Result Compute(Server s, params string[] args) =>
        CliProcess.RunBuilt(new[] { "compute" }.Concat(args).Concat(["--server", s.Url, "--token-file", s.UserToken]).ToArray());

    private static string JobIdOf(CliProcess.Result submitted)
    {
        Assert.True(submitted.ExitCode == 0, submitted.ToString());
        string first = submitted.StdOut.Split('\n')[0];
        Assert.StartsWith("job ", first);
        return first.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    }

    // ---- The study and its standalone reference ----------------------------------------------------------------------

    /// <summary>The R4-01 two-bus study at five instants: five jobs, three partitions of two at --partition 2.</summary>
    private string FiveJobStudy()
    {
        string dir = R401Cases.TwoBus(_root);
        string instants = string.Join(", ", new[] { "2026-06-01", "2027-02-01", "2028-02-01", "2029-02-01", "2030-02-01" }
            .Select((d, i) => "{ \"id\": \"t" + i + "\", \"instant\": \"" + d + "T00:00:00Z\" }"));
        string path = P("five.json");
        File.WriteAllText(path, R401Cases.TwoBusStudyCase(R401Cases.Bundle(dir), instants: instants), new UTF8Encoding(false));
        return path;
    }

    /// <summary>The standalone run at a partition size; the size is in the contract, so batch.json depends on it.</summary>
    private string Standalone(string study, int partition = 2)
    {
        string dir = P("standalone-" + partition);
        if (!Directory.Exists(dir))
        {
            CliProcess.Result r = CliProcess.RunBuilt("study-case", study, "--out", dir, "--partition", partition.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(r.ExitCode is 0 or 3, r.ToString());
        }
        return dir;
    }

    /// <summary>Every file of the fetched folder equals the standalone run's file at the same path, and the fetched
    /// folder holds exactly the job results and batch.json.</summary>
    private static void SameAsStandalone(string fetched, string standalone)
    {
        string[] files = Directory.GetFiles(fetched, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(fetched, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        string[] expected = Directory.GetFiles(standalone, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(standalone, f).Replace('\\', '/'))
            .Where(f => f == "batch.json" || (f.StartsWith("jobs/", StringComparison.Ordinal) && f.EndsWith("/result.json", StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, files);
        foreach (string f in files)
            Assert.True(File.ReadAllBytes(Path.Combine(fetched, f)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(standalone, f))),
                "differs from the standalone run: " + f);
    }

    private static void WaitExit(Process p, int seconds = 120) => Assert.True(p.WaitForExit(seconds * 1000), "a client did not exit");

    // ---- Tests -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void The_service_gives_the_standalone_bytes_for_any_number_of_clients(int clients)
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        Server server = StartServer(P("data"));
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2", "--name", "five"));
        Process[] running = Enumerable.Range(0, clients).Select(i => StartClient(server, "c" + i, "--idle-exit", "4")).ToArray();

        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done.ToString() + server.Output);
        Assert.Contains("completed", done.StdOut);
        Assert.Contains("partitions 3 of 3 done, 0 running, 0 failed", done.StdOut);
        Assert.Contains("divergent  0", done.StdOut);
        string standaloneHash = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(standalone, "batch.json"))).RootElement.GetProperty("batchSha256").GetString()!;
        Assert.Contains("batch      " + standaloneHash, done.StdOut);

        CliProcess.Result fetched = Compute(server, "fetch", job, "--out", P("fetched"));
        Assert.True(fetched.ExitCode == 0, fetched.ToString());
        Assert.Contains("(recomputed from the downloaded bytes: match)", fetched.StdOut);
        SameAsStandalone(P("fetched"), standalone);
        foreach (Process c in running) WaitExit(c);
    }

    [Fact]
    public async Task A_lost_lease_returns_its_partition_to_the_queue_and_the_result_is_unchanged()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study, 5);
        Server server = StartServer(P("data"), "--lease-seconds", "2");
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5"));

        // A client that claims the only partition and then vanishes (no heartbeat, no result).
        using var http = new HttpClient { BaseAddress = new Uri(server.Url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(server.ClientToken).Trim());
        string build = BuildOf(study);
        using HttpResponseMessage claimed = (await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("vanishing", build, Environment.Version.Major), ComputeProtocol.Json));
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        Lease lease = (await claimed.Content.ReadFromJsonAsync<Lease>(ComputeProtocol.Json))!;
        Assert.Equal((1, 5, 1), (lease.First, lease.Last, lease.Attempt));
        // While it is held, nobody else gets it.
        using (HttpResponseMessage none = (await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("other", build, Environment.Version.Major), ComputeProtocol.Json)))
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);

        await Task.Delay(3500);
        using (HttpResponseMessage beat = (await http.PostAsync($"client/v1/leases/{lease.LeaseId}/heartbeat", null)))
            Assert.Equal("expired", (await beat.Content.ReadFromJsonAsync<HeartbeatReply>(ComputeProtocol.Json))!.State);
        Assert.Contains("0 running", Compute(server, "status", job).StdOut);

        Process client = StartClient(server, "good", "--idle-exit", "4");
        CliProcess.Result done = Compute(server, "status", job, "--wait");
        Assert.True(done.ExitCode == 0, done.ToString() + server.Output);
        Assert.True(Compute(server, "fetch", job, "--out", P("fetched")).ExitCode == 0);
        SameAsStandalone(P("fetched"), standalone);
        WaitExit(client);
    }

    [Fact]
    public void A_partition_out_of_attempts_fails_the_job_and_nothing_is_handed_over()
    {
        string study = FiveJobStudy();
        Server server = StartServer(P("data"), "--attempts", "1");
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        // A client whose "gridsim" is the server program: the run exits 2, so the attempt fails.
        Process broken = StartClient(server, "broken", "--once", "--gridsim", Built("GridSim.Compute.Server"));
        WaitExit(broken);

        CliProcess.Result status = Compute(server, "status", job, "--wait");
        Assert.Equal(3, status.ExitCode);
        Assert.Contains("failed", status.StdOut);
        Assert.Contains("reason     partition 1..5 failed 1 times: gridsim exited 2", status.StdOut);
        CliProcess.Result fetch = Compute(server, "fetch", job, "--out", P("fetched"));
        Assert.Equal(3, fetch.ExitCode);
        Assert.Contains("only a completed job's results are handed over", fetch.StdErr);
        Assert.False(Directory.Exists(P("fetched")));
    }

    [Fact]
    public void A_restarted_server_keeps_its_jobs_and_finishes_them_with_the_same_bytes()
    {
        string study = FiveJobStudy();
        string standalone = Standalone(study);
        Server first = StartServer(P("data"));
        string job = JobIdOf(Compute(first, "submit", study, "--partition", "2"));

        // One data folder, one server.
        var output = new StringBuilder();
        Process second = Start(Built("GridSim.Compute.Server"), ["--data", P("data"), "--listen", "127.0.0.1:0"], output);
        Assert.True(second.WaitForExit(60_000));
        Assert.Equal(1, second.ExitCode);

        first.Process.Kill(entireProcessTree: true);
        first.Process.WaitForExit();
        Server restarted = StartServer(P("data"));
        CliProcess.Result queued = Compute(restarted, "status", job);
        Assert.True(queued.ExitCode == 0, queued.ToString());
        Assert.Contains("queued", queued.StdOut);

        Process client = StartClient(restarted, "after", "--idle-exit", "4");
        Assert.True(Compute(restarted, "status", job, "--wait").ExitCode == 0);
        Assert.True(Compute(restarted, "fetch", job, "--out", P("fetched")).ExitCode == 0);
        SameAsStandalone(P("fetched"), standalone);
        WaitExit(client);
    }

    [Fact]
    public async Task Cancel_tokens_planes_builds_and_bindings()
    {
        string study = FiveJobStudy();
        Server server = StartServer(P("data"));
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "2"));

        // Not complete: nothing to fetch.
        Assert.Equal(3, Compute(server, "fetch", job, "--out", P("early")).ExitCode);
        Assert.False(Directory.Exists(P("early")));

        // A client on another build is never given the job.
        using var http = new HttpClient { BaseAddress = new Uri(server.Url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(server.ClientToken).Trim());
        using (HttpResponseMessage r = (await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("old", "2.1.1+0000", Environment.Version.Major), ComputeProtocol.Json)))
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        // The client token does not open the user API, and the user token does not open the client API.
        using (HttpResponseMessage r = (await http.GetAsync("compute/v1/jobs"))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var user = new HttpClient { BaseAddress = http.BaseAddress })
        {
            user.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(server.UserToken).Trim());
            using HttpResponseMessage r = await user.PostAsJsonAsync("client/v1/claim", new ClaimRequest("x", BuildOf(study), Environment.Version.Major), ComputeProtocol.Json);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Cancel: the job ends cancelled, no partition is leased after it, and its results are never handed over.
        CliProcess.Result cancelled = Compute(server, "cancel", job, "--reason", "test");
        Assert.True(cancelled.ExitCode == 0, cancelled.ToString());
        Assert.Contains("cancelled", cancelled.StdOut);
        Assert.Equal(3, Compute(server, "status", job).ExitCode);
        using (HttpResponseMessage r = await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("late", BuildOf(study), Environment.Version.Major), ComputeProtocol.Json))
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Equal(3, Compute(server, "fetch", job, "--out", P("after")).ExitCode);

        // A wrong token, a non-loopback server address, a non-loopback listen address.
        File.WriteAllText(P("wrong.token"), new string('0', 64));
        CliProcess.Result wrong = CliProcess.RunBuilt("compute", "status", "--server", server.Url, "--token-file", P("wrong.token"));
        Assert.Equal(1, wrong.ExitCode);
        Assert.Contains("401", wrong.StdErr);
        CliProcess.Result remote = CliProcess.RunBuilt("compute", "status", "--server", "http://10.0.0.1:8470", "--token-file", server.UserToken);
        Assert.Equal(2, remote.ExitCode);
        var output = new StringBuilder();
        Process anyInterface = Start(Built("GridSim.Compute.Server"), ["--data", P("data2"), "--listen", "0.0.0.0:0"], output);
        Assert.True(anyInterface.WaitForExit(60_000));
        anyInterface.WaitForExit();   // a timed wait does not wait for redirected output to drain; this one does
        Assert.Equal(2, anyInterface.ExitCode);
        Assert.Contains("not a loopback address", output.ToString());

        // Usage errors of the verb itself.
        Assert.Equal(2, CliProcess.RunBuilt("compute").ExitCode);
        Assert.Equal(2, CliProcess.RunBuilt("compute", "launch").ExitCode);
        Assert.Equal(2, CliProcess.RunBuilt("compute", "fetch", job).ExitCode);
        Assert.Equal(2, CliProcess.RunBuilt("compute", "submit", study, "--partition", "0").ExitCode);
    }

    /// <summary>The running build's version, as the contract names it (the dry run prints it).</summary>
    private static string BuildOf(string study)
    {
        CliProcess.Result dry = CliProcess.RunBuilt("study-case", study, "--dry-run");
        string line = dry.StdOut.Split('\n').Single(l => l.StartsWith("build ", StringComparison.Ordinal));
        return line["build".Length..].Trim().Split(' ')[0];
    }
}
