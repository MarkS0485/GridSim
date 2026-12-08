using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using GridSimSample.OutOfProcess;
using Xunit;

namespace GridSimSample.Tests;

/// <summary>The sample with its rpc broker on: the out-of-process path, started from the real gridsim CLI.</summary>
public sealed class RpcFactory : IDisposable
{
    public RpcFactory()
    {
        WorkFolder = Repo.TempFolder();
        Factory = new ConfiguredFactory(new Dictionary<string, string?>
        {
            ["GridSim:RpcCli"] = Repo.Cli(),
            ["GridSim:RpcWorkFolder"] = WorkFolder,
        });
    }

    public ConfiguredFactory Factory { get; }

    public string WorkFolder { get; }

    public void Dispose()
    {
        Factory.Dispose();
        try { Directory.Delete(WorkFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The two integration paths give the same bits: every case solved in process (POST /api/pf) and through the gridsim
/// rpc socket (POST /api/rpc/pf) has the same result hash, the same case identity and the same numbers.
/// </summary>
public sealed class RpcParityTests : IClassFixture<RpcFactory>
{
    private readonly RpcFactory _rpc;

    public RpcParityTests(RpcFactory rpc) => _rpc = rpc;

    [Theory]
    [InlineData("case9")]
    [InlineData("case14")]
    [InlineData("case30")]
    [InlineData("case118")]
    [InlineData("case300")]
    public async Task In_process_and_socket_give_the_same_result_hash(string caseId)
    {
        HttpClient client = _rpc.Factory.CreateClient();
        PowerFlowResponse? inProcess = await (await client.PostAsJsonAsync("/api/pf", new PowerFlowRequest(caseId), Repo.Json))
            .Content.ReadFromJsonAsync<PowerFlowResponse>(Repo.Json);
        RpcSolveResult? socket = await (await client.PostAsJsonAsync("/api/rpc/pf", new PowerFlowRequest(caseId), Repo.Json))
            .Content.ReadFromJsonAsync<RpcSolveResult>(Repo.Json);
        Assert.NotNull(inProcess);
        Assert.NotNull(socket);

        Assert.Equal(inProcess.Evidence.ResultSha256, socket.ResultSha256);
        Assert.Equal(inProcess.Evidence.CaseSha256, socket.CaseSha256);
        Assert.Equal(inProcess.Iterations, socket.Iterations);
        for (int i = 0; i < socket.BusIds.Count; i++)
            Assert.Equal(BitConverter.DoubleToInt64Bits(inProcess.Buses[i].VmPu), BitConverter.DoubleToInt64Bits(socket.VmPu[i]));
        Assert.Equal("gridsim " + GridSim.Core.BuildInfo.InformationalVersion, socket.Tool);
    }

    [Fact]
    public async Task An_uploaded_file_has_the_same_identity_and_bits_on_both_paths()
    {
        HttpClient client = _rpc.Factory.CreateClient();
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(await File.ReadAllBytesAsync(Repo.Matpower("case57.m")));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "case57.m");
        StudyEndpoints.UploadResponse? up = await (await client.PostAsync(new Uri("/api/cases", UriKind.Relative), form))
            .Content.ReadFromJsonAsync<StudyEndpoints.UploadResponse>(Repo.Json);
        Assert.NotNull(up);

        PowerFlowResponse? inProcess = await (await client.PostAsJsonAsync("/api/pf", new PowerFlowRequest(up.Case), Repo.Json))
            .Content.ReadFromJsonAsync<PowerFlowResponse>(Repo.Json);
        RpcSolveResult? socket = await (await client.PostAsJsonAsync("/api/rpc/pf", new PowerFlowRequest(up.Case), Repo.Json))
            .Content.ReadFromJsonAsync<RpcSolveResult>(Repo.Json);
        Assert.NotNull(inProcess);
        Assert.NotNull(socket);
        Assert.Equal(up.CaseSha256, socket.CaseSha256);
        Assert.Equal(inProcess.Evidence.ResultSha256, socket.ResultSha256);
    }

    [Fact]
    public async Task The_rpc_host_answers_protocol_errors_as_error_responses()
    {
        await using RpcConnection rpc = await RpcConnection.StartAsync(Repo.Cli(), _rpc.WorkFolder, CancellationToken.None);
        RpcException unknown = await Assert.ThrowsAsync<RpcException>(() =>
            rpc.CallAsync("solve", new JsonObject { ["handle"] = "case-99" }, CancellationToken.None));
        Assert.Equal("unknown-handle", unknown.Kind);
        RpcException outside = await Assert.ThrowsAsync<RpcException>(() =>
            rpc.CallAsync("load", new JsonObject { ["case"] = Repo.Matpower("case9.m") }, CancellationToken.None));
        Assert.Equal("bad-argument", outside.Kind);   // over --listen a case file must lie inside the host's working folder
        (JsonElement stats, _) = await rpc.CallAsync("stats", null, CancellationToken.None);
        Assert.Equal(0, stats.GetProperty("loads").GetInt32());
    }
}

/// <summary>The GridSim web host's streaming WebSocket, started as a child process.</summary>
public sealed class SimSocketTests
{
    [Fact]
    public async Task Ws_sim_streams_topology_then_state_and_answers_a_bad_frame_with_an_error()
    {
        string folder = Repo.TempFolder();
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(Repo.Web());
        psi.ArgumentList.Add("--urls");
        psi.ArgumentList.Add($"http://127.0.0.1:{port}");
        using Process web = Process.Start(psi)!;
        web.OutputDataReceived += (_, _) => { };
        web.ErrorDataReceived += (_, _) => { };
        web.BeginOutputReadLine();
        web.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            using var started = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (true)
            {
                try { if ((await http.GetAsync(new Uri("/api/cases", UriKind.Relative), started.Token)).IsSuccessStatusCode) break; }
                catch (HttpRequestException) { await Task.Delay(250, started.Token); }
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await using var sim = new SimSocketClient();
            await sim.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/sim"), timeout.Token);
            await sim.SendAsync(new JsonObject { ["action"] = "start", ["case"] = "case9" }, timeout.Token);

            using JsonDocument? topology = await sim.ReceiveTypeAsync("topology", timeout.Token);
            Assert.NotNull(topology);
            await sim.SendAsync(new JsonObject { ["action"] = "step" }, timeout.Token);
            using JsonDocument? state = await sim.ReceiveTypeAsync("state", timeout.Token);
            Assert.NotNull(state);

            await sim.SendAsync(new JsonObject { ["action"] = "jump" }, timeout.Token);
            using JsonDocument? error = await sim.ReceiveTypeAsync("error", timeout.Token);
            Assert.NotNull(error);
            Assert.Contains("jump", error.RootElement.GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            if (!web.HasExited) web.Kill(entireProcessTree: true);
            await web.WaitForExitAsync();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
