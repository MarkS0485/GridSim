using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using GridSim.Cli;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R2-03 (defect sweep of 2026-11-25, batch 1): the first-request deadline of <c>rpc --listen</c>, measured. Moved out of
/// <see cref="Regression1125SecurityTests"/> (#427) into the non-parallel timing collection: run beside the rest of the
/// suite on windows-latest with <c>DOTNET_EnableHWIntrinsic=0</c>, the close of a 2 s deadline was seen only after
/// 9.18 s, because the stopwatch also measured the test host's and the listener's scheduling under the parallel load.
/// Run alone, it measures the listener. The bound is the listener's own deadline
/// (<see cref="RpcListenLimits.FirstRequestMs"/>) plus a stated margin, not a fixed number.
/// </summary>
[Collection(ParserTimingTestGroup.Name)]
public sealed class Regression1125RpcDeadlineTests : IDisposable
{
    /// <summary>The <c>--idle-seconds</c> the listener runs with; shorter than
    /// <see cref="RpcListenLimits.FirstRequestSeconds"/>, so it is the first-request deadline.</summary>
    private const int IdleSeconds = 2;

    /// <summary>The trickling peer sends one byte per step and watches for the close for up to one step.</summary>
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    /// <summary>The allowance after the deadline: the listener's timer firing and its close reaching the peer, the
    /// scheduling of two processes on a loaded runner (other test assemblies still run beside this collection) and the
    /// slowest CI mode (no hardware intrinsics). It is far shorter than a deadline the trickle had extended: such a peer
    /// would never be closed, and one byte per step for the whole wait would keep it open past the bound.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    /// <summary>The close may be seen at most this long before the deadline: the stopwatch starts when the peer's connect
    /// returns, which is no later than the listener's accept that starts its timer, so only timer resolution is left.</summary>
    private static readonly TimeSpan Early = TimeSpan.FromMilliseconds(250);

    private readonly string _dir = JournalTestSupport.NewDir("bh1125-rpc-deadline");

    public void Dispose() => JournalTestSupport.Delete(_dir);

    [Fact]
    public void The_first_request_deadline_is_ten_seconds_or_the_idle_limit_when_that_is_shorter()
    {
        Assert.Equal(10, RpcListenLimits.FirstRequestSeconds);
        Assert.Equal(10_000, RpcListenLimits.FirstRequestMs(0));          // --idle-seconds 0 (never idle out) keeps the 10 s
        Assert.Equal(10_000, RpcListenLimits.FirstRequestMs(120_000));    // the default idle limit is longer
        Assert.Equal(10_000, RpcListenLimits.FirstRequestMs(10_000));
        Assert.Equal(2_000, RpcListenLimits.FirstRequestMs(IdleSeconds * 1000));
    }

    /// <summary>R2-03: without the token nothing earns an answer that keeps the connection (a bad id is refused as
    /// unauthorised), and a peer that trickles bytes is closed at the first-request deadline: not before it, and within
    /// the stated margin after it, however many bytes it sent meanwhile.</summary>
    [Fact]
    public async Task R2_03_an_unauthenticated_peer_cannot_hold_the_endpoint()
    {
        TimeSpan deadline = TimeSpan.FromMilliseconds(RpcListenLimits.FirstRequestMs(IdleSeconds * 1000));
        using Process p = Process.Start(RpcListenSupport.Rpc(_dir, "--listen", "127.0.0.1:0", "--idle-seconds",
            IdleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)))!;
        string? tokenFile = null;
        try
        {
            _ = p.StandardError.ReadToEndAsync();
            JsonElement banner = Regression1125SecurityTests.J(p.StandardOutput.ReadLine()!);
            tokenFile = banner.GetProperty("token_file").GetString();
            int port = RpcListenSupport.Port(banner);
            using (var c1 = new TcpClient("127.0.0.1", port))
            {
                var (r1, w1) = RpcListenSupport.Streams(c1);
                w1.WriteLine("{\"id\":[],\"op\":\"hello\"}");
                Assert.Equal("unauthorised", Regression1125SecurityTests.J((await r1.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)))!).GetProperty("error").GetProperty("kind").GetString());
                string? after = null;
                try { after = await r1.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)); } catch (IOException) { }
                Assert.Null(after);
            }
            using (var c2 = new TcpClient("127.0.0.1", port))
            {
                NetworkStream s = c2.GetStream();
                var sw = Stopwatch.StartNew();
                TimeSpan giveUp = deadline + Margin + Margin;   // trickle well past the bound, so a missed close shows as one
                bool closed = false;
                int sent = 0;
                while (!closed && sw.Elapsed < giveUp)
                {
                    try { s.WriteByte((byte)'{'); s.Flush(); sent++; }
                    catch (IOException) { closed = true; break; }
                    // Readable with nothing to read is the close; Poll returns as soon as it comes, so the time is not
                    // rounded up to the step.
                    if (c2.Client.Poll((int)Step.TotalMicroseconds, SelectMode.SelectRead) && c2.Client.Available == 0) closed = true;
                }
                TimeSpan at = sw.Elapsed;
                Assert.True(closed, $"a trickling peer was not closed within {giveUp} ({sent} bytes sent; deadline {deadline})");
                Assert.True(sent >= 2, $"only {sent} byte(s) were sent before the close at {at}: the peer did not trickle");
                Assert.True(at >= deadline - Early, $"closed at {at}, before the first-request deadline {deadline}");
                Assert.True(at < deadline + Margin, $"closed only after {at}: deadline {deadline} + margin {Margin}");
            }
            using var client = new TcpClient("127.0.0.1", port);
            var (reader, writer) = RpcListenSupport.Streams(client);
            writer.WriteLine(RpcListenSupport.With("{\"id\":99,\"op\":\"shutdown\"}", RpcListenSupport.Token(banner)));
            reader.ReadLine();
            Assert.True(p.WaitForExit(60_000));
        }
        finally
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            if (tokenFile is not null) try { File.Delete(tokenFile); } catch (IOException) { }
        }
    }
}
