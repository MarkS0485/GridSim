using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using GridSim.Cli;
using GridSim.Cli.Interpose;
using GridSim.Core.Interpose;
using GridSim.Core.Interpose.Protocols;
using GridSim.Core.IO;
using GridSim.Core.Journal;
using GridSim.Core.Model;
using GridSim.Web.Api;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D5 (2026-12-06): protocols, net, security and the journal. IEC 104 data is taken only after
/// STARTDT con and only in sequence (#1301, #1354, IEC 60870-5-104 clause 5.3 and the sequence check); a Modbus response
/// whose unit or function code differs from the pending request is refused (#1356); a bridge state that omits model buses
/// is not converged (#1474); the CLI output guard and the replay topology cache compare file identity (#839 / #122, #589);
/// legacy RPC token files are swept only past their time to live and when owned by this user (#1420); journal reads are
/// held to the input-file limit (#1446) and the journal can see the bytes the loaders read (#1445). Each test names its
/// tracker id.
/// </summary>
public sealed class RegressionDeferredD5Tests
{
    private static readonly byte[] StartDtCon = { 0x68, 0x04, 0x0B, 0x00, 0x00, 0x00 };

    private static byte[] IFrame(int ns) => Iec104TestFrames.IFrame(ns, new byte[] { 13, 0x01, 0x03, 0x00, 0x01, 0x00 });

    // ------------------------------------------------------------------------------------------------ #1301 / #1354

    [Fact]
    public void D1301_an_i_frame_before_startdt_con_closes_the_connection_and_is_withheld()
    {
        var st = new Iec104ControllingStation();
        st.Connected(0);
        Assert.Null(st.FrameReceived(IFrame(0), 1));
        Assert.True(st.CloseRequested);
        Assert.True(st.LastIFrameWithheld);
        Assert.Equal(0, st.ReceiveSequence);
        Assert.Contains("before STARTDT con", st.CloseReason, StringComparison.Ordinal);
    }

    [Fact]
    public void D1301_after_startdt_con_an_in_sequence_i_frame_is_accepted_and_u_frames_are_never_withheld()
    {
        var st = new Iec104ControllingStation();
        st.Connected(0);
        st.FrameReceived(StartDtCon, 1);
        Assert.False(st.LastIFrameWithheld);
        st.FrameReceived(IFrame(0), 2);
        Assert.False(st.LastIFrameWithheld);
        Assert.Equal(1, st.ReceiveSequence);
        Assert.False(st.CloseRequested);
    }

    [Fact]
    public void D1354_an_out_of_sequence_i_frame_is_withheld()
    {
        var st = new Iec104ControllingStation();
        st.Connected(0);
        st.FrameReceived(StartDtCon, 1);
        st.FrameReceived(IFrame(0), 2);
        st.FrameReceived(IFrame(2), 3);
        Assert.True(st.LastIFrameWithheld);
        Assert.True(st.CloseRequested);
    }

    [Fact]
    public void D1301_the_transport_does_not_hand_up_an_i_frame_sent_before_startdt_con()
    {
        long now = 0;
        using var t = new TcpDelimitedFrameTransport("127.0.0.1", 0, startByte: 0x68, station: new Iec104ControllingStation(), clockMs: () => now);
        using var c = new TcpClient();
        c.Connect(IPAddress.Loopback, t.LocalEndpoint.Port);
        NetworkStream s = c.GetStream();
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (c.Available < 6 && DateTime.UtcNow < end) _ = t.TryReadFrame(out _, TimeSpan.FromMilliseconds(50));   // STARTDT act sent

        s.Write(IFrame(0));
        var got = new List<byte[]>();
        end = DateTime.UtcNow.AddSeconds(5);
        while (t.ClientResets == 0 && DateTime.UtcNow < end)
            if (t.TryReadFrame(out byte[] f, TimeSpan.FromMilliseconds(50))) got.Add(f);
        Assert.Empty(got);
        Assert.Equal(1, t.ClientResets);
    }

    [Fact]
    public void D1354_the_transport_hands_up_the_in_sequence_frames_but_not_the_out_of_sequence_one()
    {
        long now = 0;
        using var t = new TcpDelimitedFrameTransport("127.0.0.1", 0, startByte: 0x68, station: new Iec104ControllingStation(), clockMs: () => now);
        using var c = new TcpClient();
        c.Connect(IPAddress.Loopback, t.LocalEndpoint.Port);
        NetworkStream s = c.GetStream();
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (c.Available < 6 && DateTime.UtcNow < end) _ = t.TryReadFrame(out _, TimeSpan.FromMilliseconds(50));

        byte[] i0 = IFrame(0);
        s.Write(StartDtCon);
        s.Write(i0);
        s.Write(IFrame(2));   // N(S) 1 is missing
        var got = new List<byte[]>();
        end = DateTime.UtcNow.AddSeconds(5);
        while (t.ClientResets == 0 && DateTime.UtcNow < end)
            if (t.TryReadFrame(out byte[] f, TimeSpan.FromMilliseconds(50))) got.Add(f);
        Assert.Equal(new[] { StartDtCon, i0 }, got);
        Assert.Equal(1, t.ClientResets);
    }

    // --------------------------------------------------------------------------------------------------------- #1356

    [Fact]
    public void D1356_a_response_whose_unit_or_function_differs_from_the_pending_request_is_refused()
    {
        var p = new ModbusProtocol();
        Assert.Empty(p.Decode(ModbusTestFrames.ReadRequest(5, 1, 3, 100, 2), QualityFold.Default));
        Assert.Throws<InvalidDataException>(() => p.Decode(ModbusTestFrames.ReadResponse(5, 2, 3, 7, 8), QualityFold.Default));   // unit
        Assert.Throws<InvalidDataException>(() => p.Decode(ModbusTestFrames.ReadResponse(5, 1, 4, 7, 8), QualityFold.Default));   // function
        // The pending request stays for its own response.
        Assert.Equal(new[] { "MB:U1:3:@100", "MB:U1:3:@101" },
            p.Decode(ModbusTestFrames.ReadResponse(5, 1, 3, 9, 10), QualityFold.Default).Select(x => x.Address).ToArray());
        // With no request under the id, the positional fallback is unchanged.
        Assert.Equal("MB:U2:3:0", p.Decode(ModbusTestFrames.ReadResponse(6, 2, 3, 1), QualityFold.Default)[0].Address);
    }

    // --------------------------------------------------------------------------------------------------------- #1474

    private static BridgeProtocol.StateMessage State(bool? converged, params int[] busIds) => new()
    {
        Type = "state",
        T = "2024-01-01T00:00:00Z",
        Result = new BridgeProtocol.StateResultBlock
        {
            Converged = converged,
            Buses = busIds.Select(id => new BridgeProtocol.ResBusDto { Id = id, Vm = 1.0 }).ToList(),
            LineFlows = new(),
        },
    };

    [Fact]
    public void D1474_a_bridge_state_that_omits_or_repeats_a_model_bus_is_not_converged()
    {
        GridModel topo = new()
        {
            BaseMva = 100.0,
            Buses = new[] { new Bus(1, BusType.Slack, BaseKv: 132.0), new Bus(2, BusType.Pq, BaseKv: 132.0) },
            Generators = new[] { new Generator(Bus: 1, Pg: 0.0) },
            Branches = new[] { new Branch(1, 2, R: 0.0, X: 0.1) },
        };
        Assert.True(State(null, 1, 2).ToPowerFlowResult(topo).Converged);
        Assert.True(State(true, 2, 1).ToPowerFlowResult(topo).Converged);
        Assert.False(State(null, 1).ToPowerFlowResult(topo).Converged);
        Assert.False(State(true, 1).ToPowerFlowResult(topo).Converged);       // the flag cannot vouch for a partial state
        Assert.False(State(true, 1, 1).ToPowerFlowResult(topo).Converged);    // a repeated bus
        Assert.False(State(true, 1, 3).ToPowerFlowResult(topo).Converged);    // a bus the topology does not have
    }

    // ---------------------------------------------------------------------------------------------------- #839 / #122

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CreateHardLinkW(string newName, string existingName, IntPtr security);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(byte[] existing, byte[] newName);

    private static bool TryHardLink(string existing, string link)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return CreateHardLinkW(link, existing, IntPtr.Zero) != 0;
            return Link(Encoding.UTF8.GetBytes(existing + "\0"), Encoding.UTF8.GetBytes(link + "\0")) == 0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    [Fact]
    public void D839_a_hard_link_to_an_input_is_the_same_file_and_is_refused_as_an_output()
    {
        using TrackedTempDir d = TestTemp.NewDir("gs-d839-");
        string input = d.File("case.m");
        string other = d.File("other.m");
        string link = d.File("alias.m");
        File.WriteAllText(input, "function mpc = case\n");
        File.WriteAllText(other, "function mpc = case\n");
        if (!TryHardLink(input, link) || FileIdentity.Of(input) is null) return;   // a file system without hard links or ids

        Assert.Equal(FileIdentity.Of(input), FileIdentity.Of(link));
        Assert.True(FileIdentity.SameFile(input, link));
        Assert.False(FileIdentity.SameFile(input, other));
        Assert.Null(FileIdentity.Of(d.File("missing.m")));

        CliFiles.Init(new[] { "pf", input });
        try
        {
            string? why = CliFiles.WhyRefused(link);
            Assert.NotNull(why);
            Assert.Contains("hard link", why, StringComparison.Ordinal);
            Assert.Null(CliFiles.WhyRefused(d.File("fresh.csv")));
        }
        finally
        {
            CliFiles.Init(Array.Empty<string>());
        }
    }

    // --------------------------------------------------------------------------------------------------------- #589

    [Fact]
    public void D589_a_replacement_keeping_name_size_and_write_time_changes_the_replay_fingerprint()
    {
        using TrackedTempDir d = TestTemp.NewDir("gs-d589-");
        string exports = Path.Combine(d.Path, "exports");
        Directory.CreateDirectory(exports);
        string snap = Path.Combine(exports, "slice-000000001.json");
        File.WriteAllText(snap, "{\"a\":1}");
        if (FileIdentity.Of(snap) is null) return;   // no identity on this platform: the metadata fingerprint stands
        DateTime stamp = File.GetLastWriteTimeUtc(snap);
        string before = ReplayTopologyCache.Fingerprint(d.Path);
        Assert.Equal(before, ReplayTopologyCache.Fingerprint(d.Path));   // stable while nothing changes

        string tmp = Path.Combine(d.Path, "replacement.tmp");
        File.WriteAllText(tmp, "{\"a\":2}");   // same length
        File.SetLastWriteTimeUtc(tmp, stamp);
        File.Move(tmp, snap, overwrite: true);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(snap));
        Assert.NotEqual(before, ReplayTopologyCache.Fingerprint(d.Path));
    }

    // -------------------------------------------------------------------------------------------------------- #1420

    [Fact]
    public void D1420_a_legacy_token_file_is_swept_only_past_its_time_to_live_and_when_owned_by_this_user()
    {
        DateTime now = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        DateTime old = now - RpcTokenFiles.LegacyTtl - TimeSpan.FromMinutes(1);
        DateTime young = now - TimeSpan.FromHours(1);
        Assert.True(RpcTokenFiles.LegacySweepable(old, now, 1000, 1000, windows: false));
        Assert.False(RpcTokenFiles.LegacySweepable(young, now, 1000, 1000, windows: false));   // may be a live host elsewhere
        Assert.False(RpcTokenFiles.LegacySweepable(old, now, 1001, 1000, windows: false));     // another user's file
        Assert.False(RpcTokenFiles.LegacySweepable(old, now, null, 1000, windows: false));     // owner unknown: kept
        Assert.True(RpcTokenFiles.LegacySweepable(old, now, null, null, windows: true));       // the per-user folder
        Assert.False(RpcTokenFiles.LegacySweepable(young, now, null, null, windows: true));
    }

    // -------------------------------------------------------------------------------------------------------- #1446

    [Fact]
    public void D1446_a_journal_file_over_the_limit_is_refused_naming_the_limit()
    {
        using TrackedTempDir d = TestTemp.NewDir("gs-d1446-");
        string journal = d.File("runs.jsonl");
        File.WriteAllText(journal, "{\"not\":\"an entry\"}\n");
        Assert.Single(JournalFile.Read(journal));   // within the default limit: read as before (a damaged line)
        // The refusal is the central reader's InputFileTooLargeException (an IOException, so callers that treat an
        // unreadable input as an input error still do); Assert.Throws matches the exact type, so it names that type.
        var ex = Assert.Throws<InputFileTooLargeException>(() => JournalFile.Read(journal, maxFileBytes: 10));
        Assert.Equal(10, ex.Limit);
        Assert.Contains("10-byte limit", ex.Message, StringComparison.Ordinal);
        Assert.Contains("runs.jsonl", ex.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------------------------------------- #1445

    [Fact]
    public void D1445_the_read_log_holds_the_bytes_the_central_reader_read()
    {
        using TrackedTempDir d = TestTemp.NewDir("gs-d1445-");
        string read = d.File("read.json");
        string unread = d.File("unread.json");
        File.WriteAllText(read, "{\"v\":1}");
        File.WriteAllText(unread, "{\"v\":2}");
        using (InputFile.ReadLog log = InputFile.RecordReads(_ => true))
        {
            File.WriteAllText(read, "{\"v\":3}");   // replaced before the loader reads it
            byte[] got = InputFile.ReadAllBytes(read);
            Assert.True(log.TryGet(Path.GetFullPath(read), out byte[]? bytes, out bool conflict));
            Assert.False(conflict);
            Assert.Equal(got, bytes);
            Assert.Equal("{\"v\":3}", Encoding.UTF8.GetString(bytes!));
            Assert.False(log.TryGet(Path.GetFullPath(unread), out _, out _));
        }
    }
}
