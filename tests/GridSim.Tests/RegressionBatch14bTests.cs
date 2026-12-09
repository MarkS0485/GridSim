using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using GridSim.Core.Diagnostics;
using GridSim.Core.Events;
using GridSim.Core.Evidence;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.Net;
using GridSim.Core.PowerFlow;
using GridSim.Core.Qsts;
using GridSim.Core.Replay;
using GridSim.Ui.Schematic;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 14b (2026-12-06): the schematic world bounds, the avoided-cost product, the replay credibility
/// gate's tolerances, the bridge client's lifetime token and the QSTS watt-priority rating. Each test names its tracker
/// id. Valid ordinary inputs give what they gave. (#997 and #1469 are in GridSim.App.Tests BridgeTests and
/// ShellV2PickersTests; #1423 is in Rc5Wp11RpcV2ProcessTests.)
/// </summary>
public sealed class RegressionBatch14bTests
{
    // ------------------------------------------------------------------------------------------------ schematic (#990)

    [Fact]
    public void Bug990_finite_coordinates_whose_extent_overflows_are_refused_and_an_ordinary_case_still_loads()
    {
        GridModel c9 = IeeeCases.Case9();
        new SchematicView().Load(c9);   // unchanged: an ordinary case lays out
        var buses = c9.Buses.Select((b, i) => b with { X = i == 0 ? -1e308 : i == 1 ? 1e308 : 0.0 }).ToList();
        var extreme = new GridModel { BaseMva = c9.BaseMva, Buses = buses, Generators = c9.Generators, Branches = c9.Branches };
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new SchematicView().Load(extreme));
        Assert.Contains("finite", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ avoided cost (#1015)

    [Fact]
    public void Bug1015_an_avoided_cost_product_that_overflows_is_refused()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => AvoidedCost.FromLfddAvoided(1e300, new AvoidedCostInputs(VollPerMwh: 1e300, LfddDurationHours: 1e10)));
        Assert.Contains("overflows", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1000.0 * 6000.0 * 0.5, AvoidedCost.FromLfddAvoided(1000.0, new AvoidedCostInputs()).AvoidedCostGbp);
    }

    // ------------------------------------------------------------------------------------------------ replay gate (#1284)

    private static GridEvent Event() => new(
        "t", "t", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), 155_000, 32_000,
        new List<PowerStep> { new(1.0, -1000, "loss", ProvenanceTag.Synthetic) },
        new List<RecordedAction>(),
        new RecordedOutcome(-0.1, 49.5, 49.8, 0, null, ProvenanceTag.Synthetic),
        ProvenanceTag.Synthetic);

    [Theory]
    [InlineData(double.PositiveInfinity, 0.15, 0.05, 2.0)]
    [InlineData(0.15, double.PositiveInfinity, 0.05, 2.0)]
    [InlineData(0.15, 0.15, double.PositiveInfinity, 2.0)]
    [InlineData(0.15, 0.15, 0.05, double.NaN)]
    [InlineData(-0.1, 0.15, 0.05, 2.0)]
    public void Bug1284_a_tolerance_that_is_not_a_finite_number_of_zero_or_more_is_refused(double rocof, double nadir, double rmse, double time)
    {
        var tol = new ReplayTolerance(rocof, nadir, rmse, time);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => ReplayValidator.Validate(Event(), null, tol));
        Assert.Contains("must be a finite number >= 0", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ bridge client (#1316)

    [Fact]
    public async Task Bug1316_cancelling_the_connect_token_ends_the_socket_as_well_as_the_receive_loop()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); }
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        // A server that accepts the WebSocket and then says nothing.
        Task<HttpListenerWebSocketContext> server = Task.Run(async () =>
        {
            HttpListenerContext ctx = await listener.GetContextAsync();
            return await ctx.AcceptWebSocketAsync(null);
        });
        await using var client = new GridBridgeClient { AllowUnencryptedEndpoint = true, QueryTimeout = TimeSpan.FromSeconds(60) };
        using var cts = new CancellationTokenSource();
        await client.ConnectAsync(new Uri($"ws://localhost:{port}/"), cts.Token);
        HttpListenerWebSocketContext held = await server;
        try
        {
            Assert.Equal(WebSocketState.Open, client.State);
            cts.Cancel();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (client.State == WebSocketState.Open && sw.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(10);
            Assert.NotEqual(WebSocketState.Open, client.State);
        }
        finally { held.WebSocket.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------ QSTS (#1434)

    [Fact]
    public void Bug1434_watt_priority_holds_P_within_the_rating_when_a_profile_sample_is_above_1()
    {
        GridModel m = QstsEngineTests.Feeder(oltc: false, loadMw: 0.2);
        var sun = new QstsProfile("sun", 60, new[] { 2.0, 2.0 }, Wrap: true);
        var pv = new QstsPvUnit("PV6", 6, 4.0, 4.0, "sun", new InverterSettings(Priority: InverterPriority.Watt));
        QstsResult q = new QstsEngine(new BackwardForwardSweep(), QstsEngineTests.Opt)
            .Run(m, new QstsStudy { StepSeconds = 60, Steps = 1, Profiles = new[] { sun }, Pv = new[] { pv } });
        Assert.Equal(4.0, q.Steps[0].PvP[0]);   // the 4 MVA rating, not 2 x 4 MW
        Assert.Equal(0.0, q.Steps[0].PvQ[0]);
    }
}
