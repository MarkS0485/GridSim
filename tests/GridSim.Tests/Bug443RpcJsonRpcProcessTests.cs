using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #443: <c>gridsim rpc --protocol jsonrpc</c>, the JSON-RPC 2.0 framing of the level 2 operations, run as the built CLI over
/// stdin and stdout: the response shape, the id returned with its JSON text and type, notifications unanswered, batches, and
/// the standard error codes (-32700, -32600, -32601, -32602). The default protocol and level 2 are untouched (their own tests).
/// </summary>
public sealed class Bug443RpcJsonRpcProcessTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-443-jsonrpc-" + Guid.NewGuid().ToString("N"));

    public Bug443RpcJsonRpcProcessTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Run <c>gridsim rpc --protocol jsonrpc</c> over stdin and stdout; returns the exit code and the answer lines.</summary>
    private (int Exit, string[] Lines) Session(params string[] lines)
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
        return (p.ExitCode, outText.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static JsonElement J(string line)
    {
        using JsonDocument d = JsonDocument.Parse(line);
        return d.RootElement.Clone();
    }

    private static int Code(JsonElement r) => r.GetProperty("error").GetProperty("code").GetInt32();

    [Fact]
    public void A_request_is_answered_as_json_rpc_2_0_with_its_id_as_written()
    {
        var (exit, lines) = Session(
            """{"jsonrpc":"2.0","method":"hello","id":7}""",
            """{"jsonrpc":"2.0","method":"hello","params":{},"id":"a-1"}""",
            """{"jsonrpc":"2.0","method":"stats","id":1.50}""",
            """{"jsonrpc":"2.0","method":"stats","id":null}""");
        Assert.Equal(0, exit);
        Assert.Equal(4, lines.Length);

        JsonElement hello = J(lines[0]);
        Assert.Equal(new[] { "jsonrpc", "result", "id" }, hello.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2.0", hello.GetProperty("jsonrpc").GetString());
        Assert.EndsWith(",\"id\":7}", lines[0], StringComparison.Ordinal);
        JsonElement result = hello.GetProperty("result");
        Assert.Equal(0, result.GetProperty("exitCode").GetInt32());
        Assert.Equal("jsonrpc-2.0", result.GetProperty("protocol").GetString());
        // The level 2 operations, the object model included.
        Assert.Contains("elements", result.GetProperty("operations").EnumerateArray().Select(e => e.GetString()));

        Assert.EndsWith(",\"id\":\"a-1\"}", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",\"id\":1.50}", lines[2], StringComparison.Ordinal);   // the number's own text
        Assert.EndsWith(",\"id\":null}", lines[3], StringComparison.Ordinal);
        Assert.Equal(4, J(lines[3]).GetProperty("result").GetProperty("requests").GetInt32());
    }

    [Fact]
    public void A_notification_is_run_and_not_answered()
    {
        var (exit, lines) = Session(
            """{"jsonrpc":"2.0","method":"stats"}""",
            """{"jsonrpc":"2.0","method":"no-such-method"}""",
            """[{"jsonrpc":"2.0","method":"stats"},{"jsonrpc":"2.0","method":"hello"}]""",
            """{"jsonrpc":"2.0","method":"stats","id":9}""");
        Assert.Equal(0, exit);
        // Only the last request has an id; the four notifications before it were each run (a failed one too).
        JsonElement r = J(Assert.Single(lines));
        Assert.Equal(9, r.GetProperty("id").GetInt32());
        Assert.Equal(5, r.GetProperty("result").GetProperty("requests").GetInt32());
    }

    [Fact]
    public void A_batch_is_answered_by_one_array_in_request_order_without_its_notifications()
    {
        var (exit, lines) = Session(
            """[{"jsonrpc":"2.0","method":"hello","id":1},{"jsonrpc":"2.0","method":"stats"},{"jsonrpc":"2.0","method":"nope","id":"x"},5]""",
            "[]");
        Assert.Equal(0, exit);
        Assert.Equal(2, lines.Length);
        JsonElement batch = J(lines[0]);
        Assert.Equal(JsonValueKind.Array, batch.ValueKind);
        JsonElement[] answers = batch.EnumerateArray().ToArray();
        Assert.Equal(3, answers.Length);
        Assert.Equal(1, answers[0].GetProperty("id").GetInt32());
        Assert.True(answers[0].TryGetProperty("result", out _));
        Assert.Equal("x", answers[1].GetProperty("id").GetString());
        Assert.Equal(-32601, Code(answers[1]));
        Assert.Equal("unknown-operation", answers[1].GetProperty("error").GetProperty("data").GetProperty("kind").GetString());
        Assert.Equal(-32600, Code(answers[2]));
        Assert.Equal(JsonValueKind.Null, answers[2].GetProperty("id").ValueKind);
        // An empty batch: one Invalid Request error, not an array.
        JsonElement empty = J(lines[1]);
        Assert.Equal(JsonValueKind.Object, empty.ValueKind);
        Assert.Equal(-32600, Code(empty));
    }

    [Fact]
    public void The_standard_error_codes()
    {
        var (exit, lines) = Session(
            "{not json",
            """{"jsonrpc":"1.0","method":"hello","id":3}""",
            """{"jsonrpc":"2.0","method":5,"id":4}""",
            """{"jsonrpc":"2.0","method":"hello","params":[1],"id":5}""",
            """{"jsonrpc":"2.0","method":"hello","params":{"x":1},"id":6}""",
            """{"jsonrpc":"2.0","method":"hello","op":"stats","id":7}""",
            """{"jsonrpc":"2.0","method":"hello","id":8}""");
        Assert.Equal(0, exit);
        Assert.Equal(7, lines.Length);
        JsonElement[] r = lines.Select(J).ToArray();
        Assert.Equal(-32700, Code(r[0]));
        Assert.Equal(JsonValueKind.Null, r[0].GetProperty("id").ValueKind);
        Assert.Equal((-32600, 3), (Code(r[1]), r[1].GetProperty("id").GetInt32()));
        Assert.Equal((-32600, 4), (Code(r[2]), r[2].GetProperty("id").GetInt32()));
        Assert.Equal((-32602, 5), (Code(r[3]), r[3].GetProperty("id").GetInt32()));
        Assert.Equal((-32602, 6), (Code(r[4]), r[4].GetProperty("id").GetInt32()));   // hello takes no 'x': bad-argument
        Assert.Equal("bad-argument", r[4].GetProperty("error").GetProperty("data").GetProperty("kind").GetString());
        Assert.Equal((-32600, 7), (Code(r[5]), r[5].GetProperty("id").GetInt32()));
        // The session goes on after every error.
        Assert.Equal(8, r[6].GetProperty("id").GetInt32());
        Assert.True(r[6].TryGetProperty("result", out _));
    }

    [Fact]
    public void Other_protocol_values_are_still_refused()
    {
        Assert.Equal(2, CliProcess.RunBuilt("rpc", "--protocol", "3").ExitCode);
        Assert.Equal(2, CliProcess.RunBuilt("rpc", "--protocol", "json-rpc").ExitCode);
    }
}
