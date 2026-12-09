using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GridSim.Core.Harmonics.Planning;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 12a (GridSim.Cli): regression tests for the command-line fixes that can be driven without a GPU or a
/// long study. The output-policy fixes (#1365, #1370, #1372) are in CliFilesTests, which owns CliFiles' process-wide state.
/// </summary>
public sealed class RegressionBatch12aCliTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-gpt12a-" + Guid.NewGuid().ToString("N"));

    public RegressionBatch12aCliTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    // #653: a key given twice in a connection-rule file let one copy silently win; it is refused at the parse.
    [Fact]
    public void Fix_653_a_rule_file_key_given_twice_is_refused()
    {
        var ex = Assert.Throws<FormatException>(() => ConnectionRuleSet.Parse(
            "{\"schema\":\"gridsim-connection-rules/1\",\"id\":\"x\",\"id\":\"y\",\"rules\":[]}"));
        Assert.Contains("not valid JSON", ex.Message, StringComparison.Ordinal);
    }

    // #746: RAWX let a repeated "fields" (or "data", or "network") silently replace the first one.
    [Fact]
    public void Fix_746_rawx_refuses_a_member_given_twice_inside_a_section()
    {
        const string json = """
        {"network":{
          "caseid":{"fields":["sbase","ic","rev","basfrq","title1","title2","xfrrat","nxfrat"],"data":[100.0,0,35,50.0,"T1","T2",0,1]},
          "bus":{"fields":["name","ibus","baskv","ide","vm","va","area","zone","owner"],"data":[["A",1,132.0,3,1.04,0.0,1,1,1],["B",2,132.0,1,1.0,-1.0,1,1,1]]},
          "load":{"fields":["pl","ql","ibus","loadid"],"data":[[30.0,10.0,2,"1"]],"data":[[99.0,10.0,2,"1"]]},
          "generator":{"fields":["pg","ibus","machid","vs","qt","qb","pt","pb","mbase","zx"],"data":[[35.0,1,"1",1.04,40.0,-40.0,100.0,0.0,100.0,0.2]]},
          "acline":{"fields":["xpu","rpu","jbus","ibus","ckt","bpu","rate1"],"data":[[0.1,0.01,2,1,"1",0.04,150.0]]}
        }}
        """;
        var ex = Assert.Throws<InvalidDataException>(() => GridSim.Core.IO.Psse.PsseRawParser.ParseWithDiagnostics(json, "mini"));
        Assert.Contains("gives the member 'data' twice", ex.Message, StringComparison.Ordinal);
    }

    // #820: --seed keys scatter only; on encode it was parsed and ignored.
    [Fact]
    public void Fix_820_ref_refuses_seed_outside_scatter()
    {
        CliProcess.Result r = CliProcess.RunBuilt("ref", "encode", "12", "--seed", "4");
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("--seed applies to scatter only", r.StdErr, StringComparison.Ordinal);
    }

    // #1371: a template is always JSON, so --format with --template-for is a usage error (it was accepted and ignored).
    [Fact]
    public void Fix_1371_report_template_for_refuses_format()
    {
        CliProcess.Result r = CliProcess.RunBuilt("report", "--template-for", P("result.json"), "--out", P("t.json"), "--format", "csv");
        Assert.Equal(2, r.ExitCode);
        Assert.False(File.Exists(P("t.json")));
    }

    // #837: the shared --json result is written last and replaced the report named by --out; the clash is refused first.
    [Fact]
    public void Fix_837_report_out_naming_the_shared_result_file_is_refused()
    {
        string same = P("x.json");
        CliProcess.Result r = CliProcess.RunBuilt("report", P("template.json"), P("result.json"), "--out", same, "--json", same);
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("names the same file as the result file", r.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(same));
    }

    // #943: a second --importLicence was ignored and the first file installed; a run installs one licence.
    [Fact]
    public void Fix_943_a_repeated_import_licence_is_refused()
    {
        CliProcess.Result r = CliProcess.RunBuilt("--importLicence", P("a.gridsim"), "--importLicence=" + P("b.gridsim"));
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("--importLicence given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // #949: "--all --all case14" escaped the --all-plus-case refusal and ran the whole registry.
    [Fact]
    public void Fix_949_a_repeated_all_is_refused()
    {
        CliProcess.Result r = CliProcess.RunBuilt("nminus1-sweep", "--all", "--all", "case14");
        Assert.Equal(2, r.ExitCode);
        Assert.Contains("--all given more than once", r.StdErr, StringComparison.Ordinal);
    }

    // #1365: modal's valueless --json hid the case after it from the output guard, so --export could replace it.
    [Fact]
    public void Fix_1365_modal_export_never_replaces_the_case_after_its_json_switch()
    {
        string m = P("case9.m");
        File.Copy(Path.Combine(CliProcess.Root(), "data", "matpower", "lib", "case9.m"), m);
        byte[] before = File.ReadAllBytes(m);
        CliProcess.Result r = CliProcess.RunBuilt("modal", "--json", m, "--export", m);
        Assert.Equal(2, r.ExitCode);
        Assert.Equal(before, File.ReadAllBytes(m));
    }

    // #1421: a JSON-RPC batch is capped at RpcCommand.MaxBatchRequests requests; a larger one is refused whole.
    [Fact]
    public void Fix_1421_an_oversized_json_rpc_batch_is_refused_whole()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < 1025; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"jsonrpc\":\"2.0\",\"method\":\"stats\",\"id\":").Append(i).Append('}');
        }
        sb.Append(']');
        string[] lines = JsonRpcSession(sb.ToString());
        Assert.Single(lines);
        using JsonDocument d = JsonDocument.Parse(lines[0]);
        Assert.Equal(JsonValueKind.Object, d.RootElement.ValueKind);
        Assert.Equal(-32600, d.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("at most 1024", d.RootElement.GetProperty("error").GetProperty("message").GetString() ?? "", StringComparison.Ordinal);
    }

    /// <summary>Run <c>gridsim rpc --protocol jsonrpc</c> over stdin and stdout (as Bug443RpcJsonRpcProcessTests); the answer lines.</summary>
    private string[] JsonRpcSession(params string[] lines)
    {
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet")
        {
            WorkingDirectory = _dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        psi.ArgumentList.Add(CliProcess.BuiltCliDll());
        psi.ArgumentList.Add("rpc");
        psi.ArgumentList.Add("--protocol");
        psi.ArgumentList.Add("jsonrpc");
        psi.Environment["GRIDSIM_CRASH_DIR"] = Path.Combine(_dir, "crash");
        psi.Environment.Remove("GRIDSIM_LICENCE");
        psi.Environment["GRIDSIM_LICENCE_FILE"] = Path.Combine(_dir, CliProcess.IsolatedLicenceFileName);
        using Process p = Process.Start(psi)!;
        Task<string> err = p.StandardError.ReadToEndAsync();
        Task<string> outText = p.StandardOutput.ReadToEndAsync();
        foreach (string l in lines) p.StandardInput.Write(l + "\n");
        p.StandardInput.Close();
        Assert.True(p.WaitForExit(300_000), "rpc did not finish");
        p.WaitForExit();
        _ = err.Result;
        return outText.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
