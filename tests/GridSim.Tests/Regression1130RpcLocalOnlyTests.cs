using System.Text.Json;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #277 (decision 2026-11-30): GridSim's rpc endpoint is local only. --listen takes a loopback address, or with
/// --allow-non-loopback a private IPv4 address (10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16); a public address is refused
/// even with the flag. Over --listen, run-verb runs only the allow-listed batch study verbs (it was a deny-list).
/// </summary>
public sealed class Regression1130RpcLocalOnlyTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-rpc-local-" + Guid.NewGuid().ToString("N"));

    public Regression1130RpcLocalOnlyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData("8.8.8.8:0")]
    [InlineData("0.0.0.0:0")]
    [InlineData("[::]:0")]
    [InlineData("172.32.0.1:0")]    // just outside 172.16.0.0/12
    [InlineData("192.169.0.1:0")]   // just outside 192.168.0.0/16
    public void Rpc277_a_public_or_wildcard_address_is_refused_even_with_the_flag(string address)
    {
        CliProcess.Result r = CliProcess.RunBuilt("rpc", "--listen", address, "--allow-non-loopback");
        Assert.True(r.ExitCode == 2, r.ToString());
        Assert.Contains("private IPv4 address", r.StdErr, StringComparison.Ordinal);
        Assert.Contains("local only", r.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Rpc277_run_verb_over_listen_runs_only_allow_listed_verbs()
    {
        const string DQ = "\"";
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

            // Not on the list: refused before anything runs.
            foreach (string verb in new[] { "simdcheck", "synth", "breaking-change", "journal" })
            {
                JsonElement e = Regression1125SecurityTests.J(Ask(JsonSerializer.Serialize(new { id = 1, op = "run-verb", verb, args = Array.Empty<string>() })));
                Assert.True(e.GetProperty("status").GetString() == "error", verb + ": " + e);
                Assert.Equal("bad-argument", e.GetProperty("error").GetProperty("kind").GetString());
                Assert.Contains("allow-list", e.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            }
            // On the list: a power flow runs.
            JsonElement ok = Regression1125SecurityTests.J(Ask(JsonSerializer.Serialize(new { id = 2, op = "run-verb", verb = "pf", args = new[] { "case9" } })));
            Assert.True(ok.GetProperty("status").GetString() == "ok", ok.ToString());

            Ask("{" + DQ + "id" + DQ + ":99," + DQ + "op" + DQ + ":" + DQ + "shutdown" + DQ + "}");
            Assert.True(p.WaitForExit(60_000));
        }
        finally
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            if (tokenFile is not null) try { File.Delete(tokenFile); } catch (IOException) { }
        }
    }
}
