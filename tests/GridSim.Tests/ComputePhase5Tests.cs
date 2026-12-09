using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using GridSim.Core.Compute;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Compute service phase 5 (technical ch. 50): the compute client's local policy (<c>gridsim-worker-policy/1</c>):
/// working windows, the owner's opt-in, stepping aside while the owner is present, yielding a lease part-way with the
/// finished jobs handed back, and the results still equal to a standalone run. Presence is signalled with the client's
/// presence file, so the tests do not depend on anyone touching the keyboard. New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase5Tests : IDisposable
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

    // ---- The policy --------------------------------------------------------------------------------------------------

    [Fact]
    public void Windows_select_the_hours_and_the_share_of_cores()
    {
        WorkerPolicy night = WorkerPolicy.WorkstationNight;
        var monday = new DateTime(2026, 12, 7);   // a Monday
        Assert.Equal(0, night.CoresPctAt(monday.AddHours(10)));          // working hours
        Assert.Equal(75, night.CoresPctAt(monday.AddHours(20)));         // Monday evening
        Assert.Equal(75, night.CoresPctAt(monday.AddDays(1).AddHours(5)));   // Tuesday 05:00: Monday's window past midnight
        Assert.Equal(0, night.CoresPctAt(monday.AddDays(1).AddHours(7)));
        Assert.Equal(90, night.CoresPctAt(monday.AddDays(5).AddHours(12)));  // Saturday noon
        Assert.Equal(75, night.CoresPctAt(monday.AddDays(5).AddHours(3)));   // Saturday 03:00: Friday's night window counts
        Assert.Equal(100, WorkerPolicy.ServerAlwaysOn.CoresPctAt(monday.AddHours(10)));
        Assert.Equal(6, WorkerPolicy.Cores(75, 8));
        Assert.Equal(1, WorkerPolicy.Cores(1, 8));
        Assert.True(night.OwnerOptIn && night.YieldToOwner && night.DetectInput && night.IdlePriority);
    }

    [Fact]
    public void A_policy_file_is_read_strictly()
    {
        string good = Policy(yield: true);
        Assert.Equal("test", WorkerPolicy.Parse(Encoding.UTF8.GetBytes(good)).Name);
        Assert.Throws<InvalidDataException>(() => WorkerPolicy.Parse(Encoding.UTF8.GetBytes(good.Replace("\"memoryPct\": 100", "\"memoryPct\": 0", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => WorkerPolicy.Parse(Encoding.UTF8.GetBytes(good.Replace("\"name\"", "\"extra\": 1, \"name\"", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => WorkerPolicy.Parse(Encoding.UTF8.GetBytes(good.Replace("\"00:00\"", "\"25:00\"", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => WorkerPolicy.Parse(Encoding.UTF8.GetBytes(good.Replace("\"all\", \"from\"", "\"Mon-Fry\", \"from\"", StringComparison.Ordinal))));
    }

    private static string Policy(bool yield, string from = "00:00", string to = "24:00") =>
        "{ \"schema\": \"gridsim-worker-policy/1\", \"name\": \"test\", " +
        "\"windows\": [ { \"days\": \"all\", \"from\": \"" + from + "\", \"to\": \"" + to + "\", \"maxCoresPct\": 100 } ], \"outsideWindows\": \"none\", " +
        "\"yieldToOwner\": " + (yield ? "true" : "false") + ", \"idleBeforeStartSeconds\": 1, \"yieldGraceSeconds\": 0, \"memoryPct\": 100, " +
        "\"idlePriority\": true, \"ownerOptIn\": true, \"detectInput\": false }";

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

    private sealed record Server(Process Process, string Url, string Data)
    {
        public string UserToken => Path.Combine(Data, "user.token");
        public string ClientToken => Path.Combine(Data, "client.token");
    }

    private Server StartServer()
    {
        (Process p, StringBuilder output) = Start(Built("GridSim.Compute.Server"), ["--data", P("data"), "--listen", "127.0.0.1:0"], readOut: false);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            Task<string?> line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(90)) || line.Result is null) break;
            if (line.Result.StartsWith("server: listening ", StringComparison.Ordinal))
            {
                _ = Task.Run(async () => { while (await p.StandardOutput.ReadLineAsync() is not null) { } });
                return new Server(p, line.Result["server: listening ".Length..].Trim(), P("data"));
            }
        }
        throw new InvalidOperationException("the server did not start: " + output);
    }

    private (Process Process, StringBuilder Output) StartClient(Server s, string policyFile, params string[] extra) =>
        Start(Built("GridSim.Compute.Client"), new[] { "--server", s.Url, "--token-file", s.ClientToken, "--name", "ws-1", "--gridsim", CliProcess.BuiltCliDll(),
            "--scratch", P("scratch"), "--policy", policyFile, "--presence-file", P("owner-present") }.Concat(extra));

    private static CliProcess.Result Compute(Server s, params string[] args) =>
        CliProcess.RunBuilt(new[] { "compute" }.Concat(args).Concat(["--server", s.Url, "--token-file", s.UserToken]).ToArray());

    private static string JobIdOf(CliProcess.Result submitted)
    {
        Assert.True(submitted.ExitCode == 0, submitted.ToString());
        return submitted.StdOut.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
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

    private void SameAsStandalone(string study, string fetched)
    {
        string standalone = P("standalone");
        Assert.True(CliProcess.RunBuilt("study-case", study, "--out", standalone, "--partition", "5").ExitCode is 0 or 3);
        foreach (string f in Directory.GetFiles(fetched, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(fetched, f);
            Assert.True(File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(standalone, rel))), "differs: " + rel);
        }
    }

    private static bool WaitFor(StringBuilder output, string text, int seconds = 120)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            lock (output) if (output.ToString().Contains(text, StringComparison.Ordinal)) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    // ---- Tests -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_workstation_policy_needs_the_owners_opt_in()
    {
        string policy = P("policy.json");
        File.WriteAllText(policy, Policy(yield: true));
        Server server = StartServer();
        foreach (string p in new[] { policy, "workstation-night" })
        {
            (Process c, StringBuilder o) = Start(Built("GridSim.Compute.Client"), ["--server", server.Url, "--token-file", server.ClientToken, "--policy", p, "--once"]);
            Assert.True(c.WaitForExit(60_000));
            c.WaitForExit();   // drain the redirected output
            Assert.Equal(2, c.ExitCode);
            lock (o) Assert.Contains("--owner-opt-in", o.ToString());
        }
    }

    [Fact]
    public void While_the_owner_is_present_nothing_runs_and_afterwards_the_job_completes_unchanged()
    {
        string study = FiveJobStudy();
        string policy = P("policy.json");
        File.WriteAllText(policy, Policy(yield: true));
        File.WriteAllText(P("owner-present"), "");
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        // --idle-exit counts the time the owner is present too: 8 s let a slow runner's client stop before the presence file
        // was removed, and the job then never ran. The client is killed at the end, so a long limit costs nothing.
        (Process client, StringBuilder output) = StartClient(server, policy, "--owner-opt-in", "--idle-exit", "120");
        Assert.True(WaitFor(output, "not working: the presence signal is set"), output.ToString());
        Thread.Sleep(2000);
        Assert.Contains("queued", Compute(server, "status", job).StdOut);
        Assert.Contains("away", Compute(server, "hosts").StdOut);

        File.Delete(P("owner-present"));
        Assert.True(Compute(server, "status", job, "--wait").ExitCode == 0, output.ToString());
        Assert.True(WaitFor(output, "working again"));
        Assert.Equal(0, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        SameAsStandalone(study, P("fetched"));
        client.Kill(entireProcessTree: true);
    }

    [Fact]
    public void The_owners_return_part_way_through_a_lease_hands_back_the_finished_jobs_and_the_rest_runs_later()
    {
        string study = FiveJobStudy();
        string policy = P("policy.json");
        File.WriteAllText(policy, Policy(yield: true));
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        (Process client, StringBuilder output) = StartClient(server, policy, "--owner-opt-in", "--idle-exit", "30");
        Assert.True(WaitFor(output, "jobs 1..5"), output.ToString());
        // The owner returns as soon as the lease starts. A fixed wait here let a fast machine finish all five jobs first,
        // so the yield was never exercised; the client checks for the owner between jobs, so it yields part way through.
        File.WriteAllText(P("owner-present"), "");
        Assert.True(WaitFor(output, "yielded to the owner"), output.ToString());
        string status = Compute(server, "status", job).StdOut;
        Assert.DoesNotContain("completed", status);

        File.Delete(P("owner-present"));
        Assert.True(Compute(server, "status", job, "--wait").ExitCode == 0, output.ToString());
        Assert.Equal(0, Compute(server, "fetch", job, "--out", P("fetched")).ExitCode);
        SameAsStandalone(study, P("fetched"));
        client.Kill(entireProcessTree: true);
        lock (output)
        {
            // The second lease starts after the jobs that were handed back.
            string log = output.ToString();
            int yieldAt = log.IndexOf("yielded to the owner", StringComparison.Ordinal);
            Assert.Contains(" job(s)", log[yieldAt..]);
        }
    }

    [Fact]
    public void Outside_its_windows_a_client_claims_nothing()
    {
        string study = FiveJobStudy();
        DateTime now = DateTime.Now;
        string from = now.AddHours(2).ToString("HH:mm", CultureInfo.InvariantCulture), to = now.AddHours(3).ToString("HH:mm", CultureInfo.InvariantCulture);
        string policy = P("policy.json");
        File.WriteAllText(policy, Policy(yield: false, from, to));
        Server server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study, "--partition", "5"));
        (Process client, StringBuilder output) = StartClient(server, policy, "--owner-opt-in", "--idle-exit", "3");
        Assert.True(client.WaitForExit(60_000));
        client.WaitForExit();
        lock (output) Assert.Contains("not working: outside the policy's working windows", output.ToString());
        Assert.Contains("queued", Compute(server, "status", job).StdOut);
    }
}
