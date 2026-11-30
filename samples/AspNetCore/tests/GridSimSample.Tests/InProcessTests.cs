using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GridSim.Core.IO;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSimSample.Tests;

/// <summary>The in-process path: GridSim.Core inside the ASP.NET Core host, end to end over HTTP.</summary>
public sealed class InProcessTests : IClassFixture<SampleFactory>
{
    private readonly SampleFactory _factory;

    public InProcessTests(SampleFactory factory) => _factory = factory;

    /// <summary>The result hashes of this build's power flow, pinned. A change that moves one bit of these solved states
    /// fails here (chapter 11: golden results and hash pinning).</summary>
    public static TheoryData<string, string> Golden => new()
    {
        { "case9", GoldenHashes.Case9 },
        { "case14", GoldenHashes.Case14 },
        { "case118", GoldenHashes.Case118 },
        { "case300", GoldenHashes.Case300 },
    };

    [Fact]
    public async Task Getting_started_route_solves_case9()
    {
        HttpClient client = _factory.CreateClient();
        using JsonDocument body = JsonDocument.Parse(await client.GetStringAsync(new Uri("/start/case9", UriKind.Relative)));
        Assert.True(body.RootElement.GetProperty("converged").GetBoolean());
        Assert.Equal(9, body.RootElement.GetProperty("buses").GetArrayLength());
    }

    [Theory]
    [MemberData(nameof(Golden))]
    public async Task Power_flow_answers_the_pinned_result_hash(string caseId, string expected)
    {
        HttpClient client = _factory.CreateClient();
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(client, "/api/pf", new PowerFlowRequest(caseId));
        using (body)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expected, body.RootElement.GetProperty("evidence").GetProperty("resultSha256").GetString());
        }
    }

    [Fact]
    public async Task Json_numbers_round_trip_to_the_same_bits_as_the_in_process_solve()
    {
        // The same solve, done directly against GridSim.Core.
        PowerFlowResult direct = SolverSelector.Create(SolverKind.Auto, IeeeCases.Case118()).solver
            .Solve(IeeeCases.Case118(), PowerFlowService.OptionsFor(new PowerFlowRequest("case118"), CancellationToken.None));

        HttpClient client = _factory.CreateClient();
        PowerFlowResponse? response = await (await client.PostAsJsonAsync("/api/pf", new PowerFlowRequest("case118"), Repo.Json))
            .Content.ReadFromJsonAsync<PowerFlowResponse>(Repo.Json);
        Assert.NotNull(response);
        for (int i = 0; i < direct.BusIds.Count; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(direct.Vm[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].VmPu));
            Assert.Equal(BitConverter.DoubleToInt64Bits(direct.VaDeg[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].VaDeg));
            Assert.Equal(BitConverter.DoubleToInt64Bits(direct.PInjMw[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].PInjMw));
            Assert.Equal(BitConverter.DoubleToInt64Bits(direct.QInjMvar[i]), BitConverter.DoubleToInt64Bits(response.Buses[i].QInjMvar));
        }
        Assert.Equal(StateHash.Of(direct), response.Evidence.ResultSha256);
    }

    [Fact]
    public async Task Concurrent_requests_on_one_shared_model_all_give_the_same_bits()
    {
        HttpClient client = _factory.CreateClient();
        // More requests than solve slots would be refused 503; stay within the processor count.
        int n = Math.Max(2, Environment.ProcessorCount);
        Task<string>[] runs = Enumerable.Range(0, n).Select(async _ =>
        {
            (HttpResponseMessage r, JsonDocument b) = await Repo.PostAsync(client, "/api/pf", new PowerFlowRequest("case300"));
            using (b) return r.IsSuccessStatusCode ? b.RootElement.GetProperty("evidence").GetProperty("resultSha256").GetString()! : r.StatusCode.ToString();
        }).ToArray();
        string[] hashes = await Task.WhenAll(runs);
        Assert.All(hashes, h => Assert.Equal(GoldenHashes.Case300, h));
    }

    [Fact]
    public async Task Unknown_case_is_a_404_problem()
    {
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(_factory.CreateClient(), "/api/pf", new PowerFlowRequest("nope"));
        using (body)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(GridSimExceptionHandler.Types.UnknownCase, body.RootElement.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task An_option_GridSim_refuses_is_a_400_problem_naming_the_rule()
    {
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(_factory.CreateClient(), "/api/pf",
            new PowerFlowRequest("case9", Tolerance: 1.0));
        using (body)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(GridSimExceptionHandler.Types.InvalidOptions, body.RootElement.GetProperty("type").GetString());
            Assert.Contains("PowerFlowOptions.Tolerance", body.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_solve_that_does_not_converge_is_a_422_with_the_marked_state()
    {
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(_factory.CreateClient(), "/api/pf",
            new PowerFlowRequest("case300", FlatStart: true, MaxIterations: 1));
        using (body)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(GridSimExceptionHandler.Types.NotConverged, body.RootElement.GetProperty("type").GetString());
            JsonElement result = body.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("converged").GetBoolean());
            Assert.Equal("MaxIterations", result.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task A_solve_past_its_deadline_is_cancelled_and_answered_504()
    {
        using var factory = new ConfiguredFactory(new Dictionary<string, string?> { ["GridSim:SolveTimeout"] = "00:00:00.0000001" });
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(factory.CreateClient(), "/api/pf", new PowerFlowRequest("case300"));
        using (body)
        {
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.Equal(GridSimExceptionHandler.Types.Timeout, body.RootElement.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task Uploaded_matpower_file_solves_to_the_same_bits_as_the_built_in_case()
    {
        HttpClient client = _factory.CreateClient();
        byte[] bytes = await File.ReadAllBytesAsync(Repo.Matpower("case14.m"));
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "case14.m");
        HttpResponseMessage up = await client.PostAsync(new Uri("/api/cases", UriKind.Relative), form);
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);
        StudyEndpoints.UploadResponse? uploaded = await up.Content.ReadFromJsonAsync<StudyEndpoints.UploadResponse>(Repo.Json);
        Assert.NotNull(uploaded);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), uploaded.CaseSha256);
        Assert.Equal(14, uploaded.Buses);

        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(client, "/api/pf", new PowerFlowRequest(uploaded.Case));
        using (body)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(GoldenHashes.Case14, body.RootElement.GetProperty("evidence").GetProperty("resultSha256").GetString());
        }
    }

    [Theory]
    [InlineData("broken.m", "function mpc = broken\nmpc.baseMVA = 100;\n", HttpStatusCode.BadRequest)]
    [InlineData("tool.exe", "MZ", HttpStatusCode.BadRequest)]
    public async Task Unreadable_uploads_are_refused_with_a_problem(string name, string text, HttpStatusCode expected)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", name);
        HttpResponseMessage response = await _factory.CreateClient().PostAsync(new Uri("/api/cases", UriKind.Relative), form);
        Assert.Equal(expected, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(GridSimExceptionHandler.Types.InvalidCase, body.RootElement.GetProperty("type").GetString());
        Assert.DoesNotContain(Path.GetTempPath(), body.RootElement.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_upload_over_the_size_limit_is_413()
    {
        using var factory = new ConfiguredFactory(new Dictionary<string, string?> { ["GridSim:MaxUploadBytes"] = "1024" });
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(Repo.Matpower("case30.m"))), "file", "case30.m");
        HttpResponseMessage response = await factory.CreateClient().PostAsync(new Uri("/api/cases", UriKind.Relative), form);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Tenants_need_a_key_and_never_see_each_others_uploads()
    {
        using var factory = new ConfiguredFactory(new Dictionary<string, string?>
        {
            ["GridSim:Tenants:north"] = "key-north",
            ["GridSim:Tenants:south"] = "key-south",
        });
        HttpClient anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/api/pf", new PowerFlowRequest("case9"), Repo.Json)).StatusCode);

        HttpClient north = factory.CreateClient();
        north.DefaultRequestHeaders.Add("X-Api-Key", "key-north");
        HttpClient south = factory.CreateClient();
        south.DefaultRequestHeaders.Add("X-Api-Key", "key-south");

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(Repo.Matpower("case30.m"))), "file", "case30.m");
        StudyEndpoints.UploadResponse? up = await (await north.PostAsync(new Uri("/api/cases", UriKind.Relative), form))
            .Content.ReadFromJsonAsync<StudyEndpoints.UploadResponse>(Repo.Json);
        Assert.NotNull(up);

        Assert.Equal(HttpStatusCode.OK, (await north.PostAsJsonAsync("/api/pf", new PowerFlowRequest(up.Case), Repo.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await south.PostAsJsonAsync("/api/pf", new PowerFlowRequest(up.Case), Repo.Json)).StatusCode);
        // Built-in cases are shared by everyone.
        Assert.Equal(HttpStatusCode.OK, (await south.PostAsJsonAsync("/api/pf", new PowerFlowRequest("case9"), Repo.Json)).StatusCode);
    }

    [Fact]
    public async Task Fault_controller_answers_the_iec60909_duty_and_validates_its_input()
    {
        HttpClient client = _factory.CreateClient();
        (HttpResponseMessage ok, JsonDocument duty) = await Repo.PostAsync(client, "/api/fault", new { @case = "case9", bus = 5 });
        using (duty)
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.True(duty.RootElement.GetProperty("ikppKa").GetDouble() > 0);
        }
        (HttpResponseMessage noBus, JsonDocument b1) = await Repo.PostAsync(client, "/api/fault", new { @case = "case9", bus = 999 });
        b1.Dispose();
        Assert.Equal(HttpStatusCode.BadRequest, noBus.StatusCode);
        (HttpResponseMessage zero, JsonDocument b2) = await Repo.PostAsync(client, "/api/fault", new { @case = "case9", bus = 0 });
        b2.Dispose();
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
    }

    [Fact]
    public async Task Dc_opf_dispatches_case9()
    {
        (HttpResponseMessage response, JsonDocument body) = await Repo.PostAsync(_factory.CreateClient(), "/api/dcopf",
            new StudyEndpoints.DcOpfRequest("case9", ComputePrices: true));
        using (body)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(body.RootElement.GetProperty("feasible").GetBoolean());
            Assert.Equal(3, body.RootElement.GetProperty("dispatch").GetArrayLength());
        }
    }

    [Fact]
    public async Task A_recorded_request_reproduces_to_the_bit_and_the_evidence_chain_verifies()
    {
        HttpClient client = _factory.CreateClient();
        PowerFlowResponse? first = await (await client.PostAsJsonAsync("/api/pf", new PowerFlowRequest("case57"), Repo.Json))
            .Content.ReadFromJsonAsync<PowerFlowResponse>(Repo.Json);
        Assert.NotNull(first);

        // Store the evidence block anywhere (a database row, a file); later, send it back.
        string stored = JsonSerializer.Serialize(first.Evidence, Repo.Json);
        EvidenceBlock recorded = JsonSerializer.Deserialize<EvidenceBlock>(stored, Repo.Json)!;
        StudyEndpoints.ReproduceResponse? again = await (await client.PostAsJsonAsync("/api/pf/reproduce", recorded, Repo.Json))
            .Content.ReadFromJsonAsync<StudyEndpoints.ReproduceResponse>(Repo.Json);
        Assert.NotNull(again);
        Assert.True(again.Match);
        Assert.True(again.SameBuild);

        var log = (EvidenceLog)_factory.Services.GetService(typeof(EvidenceLog))!;
        Assert.True(log.VerifyChain());
        Assert.Contains(log.For(TenantMiddleware.Public), e => e.Evidence.ResultSha256 == first.Evidence.ResultSha256);
    }

    [Fact]
    public async Task Health_and_about_describe_the_build()
    {
        HttpClient client = _factory.CreateClient();
        HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync());

        using JsonDocument about = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/about", UriKind.Relative)));
        JsonElement build = about.RootElement.GetProperty("build");
        Assert.Equal(GridSim.Core.BuildInfo.Version, build.GetProperty("version").GetString());
        Assert.Contains(build.GetProperty("buildStatus").GetString(), new[] { "RELEASE", "UNSUPPORTED BUILD" });
        Assert.False(string.IsNullOrEmpty(about.RootElement.GetProperty("licence").GetString()));
    }

    [Fact]
    public async Task Solve_gate_refuses_at_once_when_every_slot_is_busy()
    {
        using var gate = new SolveGate(Microsoft.Extensions.Options.Options.Create(new GridSimOptions { MaxConcurrentSolves = 1 }));
        using var hold = new ManualResetEventSlim();
        Task<int> busy = gate.RunAsync(ct => { hold.Wait(ct); return 1; }, CancellationToken.None);
        while (gate.FreeSlots != 0) await Task.Delay(1);
        await Assert.ThrowsAsync<SolveCapacityException>(() => gate.RunAsync(_ => 2, CancellationToken.None));
        hold.Set();
        Assert.Equal(1, await busy);
    }
}

/// <summary>The pinned result hashes (StateHash) of this build's power flow on the built-in cases.</summary>
public static class GoldenHashes
{
    public const string Case9 = "676958852c6964873e3a93acdef33ec53d9e0065d05ba6d8151020d085fd797c";
    public const string Case14 = "fb66687d763ccc45306789d899360e14aeb2e10c009bb1f7372321452d939357";
    public const string Case118 = "bbbb94967eca9c55620333d6dd843cf7df6b152a1aa204586d646e9c658acd62";
    public const string Case300 = "46693f6f51dd963a213f52252ac9dc7d1669b0869f3bea7fa5ff00a811e36277";
}
