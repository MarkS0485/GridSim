using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using GridSim.Core.Compute;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Compute service phase 6, the pieces built (technical ch. 50): <c>gridsim compute replay</c> (the same contract again,
/// from the files the server holds, must give the same batch hash) and job priorities (high before normal before low,
/// then submission order). New tests; no existing test was changed.
/// </summary>
public sealed class ComputePhase6Tests : IDisposable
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

    private static string Dotnet() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";

    private static string Built(string project)
    {
        string tfmDir = Path.GetDirectoryName(CliProcess.BuiltCliDll())!;
        string cfg = Path.GetFileName(Path.GetDirectoryName(tfmDir)!), tfm = Path.GetFileName(tfmDir);
        return Path.Combine(CliProcess.Root(), "src", project, "bin", cfg, tfm, project + ".dll");
    }

    private Process Start(string dll, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Dotnet()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        Process p = Process.Start(psi)!;
        _processes.Add(p);
        return p;
    }

    private (string Url, string Data) StartServer()
    {
        Process p = Start(Built("GridSim.Compute.Server"), ["--data", P("data"), "--listen", "127.0.0.1:0"]);
        p.BeginErrorReadLine();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            Task<string?> line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(90)) || line.Result is null) break;
            if (line.Result.StartsWith("server: listening ", StringComparison.Ordinal))
            {
                _ = Task.Run(async () => { while (await p.StandardOutput.ReadLineAsync() is not null) { } });
                return (line.Result["server: listening ".Length..].Trim(), P("data"));
            }
        }
        throw new InvalidOperationException("the server did not start");
    }

    private static CliProcess.Result Compute((string Url, string Data) s, params string[] args) =>
        CliProcess.RunBuilt(new[] { "compute" }.Concat(args).Concat(["--server", s.Url, "--token-file", Path.Combine(s.Data, "user.token")]).ToArray());

    private static string JobIdOf(CliProcess.Result submitted)
    {
        Assert.True(submitted.ExitCode == 0, submitted.ToString());
        return submitted.StdOut.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    }

    private string Study()
    {
        string dir = R401Cases.TwoBus(_root);
        string path = P("two.json");
        File.WriteAllText(path, R401Cases.TwoBusStudyCase(R401Cases.Bundle(dir)), new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void A_replay_of_a_completed_job_reproduces_its_batch_hash()
    {
        string study = Study();
        (string Url, string Data) server = StartServer();
        string job = JobIdOf(Compute(server, "submit", study));
        Start(Built("GridSim.Compute.Client"), ["--server", server.Url, "--token-file", Path.Combine(server.Data, "client.token"),
            "--gridsim", CliProcess.BuiltCliDll(), "--scratch", P("scratch"), "--idle-exit", "20"]);
        Assert.Equal(0, Compute(server, "status", job, "--wait").ExitCode);
        CliProcess.Result replay = Compute(server, "replay", job, "--wait");
        Assert.True(replay.ExitCode == 0, replay.ToString());
        Assert.Contains("replay: Reproduced: the same batch hash as job " + job, replay.StdOut);
        Assert.Contains("replay of " + job, replay.StdOut);
        Assert.Equal(1, Compute(server, "replay", "nosuchjob").ExitCode);
    }

    [Fact]
    public async Task High_priority_work_is_handed_out_first()
    {
        string study = Study();
        (string Url, string Data) server = StartServer();
        string low = JobIdOf(Compute(server, "submit", study, "--priority", "low"));
        string normal = JobIdOf(Compute(server, "submit", study));
        string high = JobIdOf(Compute(server, "submit", study, "--priority", "high"));
        Assert.Contains("priority high", Compute(server, "status", high).StdOut);
        Assert.Equal(2, Compute(server, "submit", study, "--priority", "urgent").ExitCode);

        string build = CliProcess.RunBuilt("study-case", study, "--dry-run").StdOut.Split('\n').Single(l => l.StartsWith("build ", StringComparison.Ordinal))["build".Length..].Trim().Split(' ')[0];
        using var http = new HttpClient { BaseAddress = new Uri(server.Url.TrimEnd('/') + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(Path.Combine(server.Data, "client.token")).Trim());
        var order = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage r = await http.PostAsJsonAsync("client/v1/claim", new ClaimRequest("c", build, Environment.Version.Major), ComputeProtocol.Json);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            order.Add((await r.Content.ReadFromJsonAsync<Lease>(ComputeProtocol.Json))!.JobId);
        }
        Assert.Equal([high, normal, low], order);
    }
}
