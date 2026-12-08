using GridSim.Core.Assets;
using GridSim.Core.Model;
using GridSim.Core.Simulation;
using GridSim.Ui.Assets.Editing;
using GridSim.Ui.Diagrams;
using GridSim.Ui.Hosting;
using GridSim.Ui.Models;
using GridSim.Ui.Schematic;
using GridSim.Ui.Tabs.InverterFleet;
using GridSim.Ui.Tabs.Market;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, batch 11 (2026-12-05): GridSim.Ui (tabs, assets, hosting, diagrams, models). Each test names its tracker
/// id. Valid inputs give what they gave; these are the stale values, the castable views, the undefined enums and the
/// unguarded host settings that used to get through.
/// </summary>
public sealed class UiBatch11GuardTests
{
    // ------------------------------------------------------------------------------------------------ tabs

    [Fact]
    public void Bug982_the_market_carbon_is_cleared_when_a_frame_has_no_generation()
    {
        var market = new MarketModel();
        SimFrame f = WebProjectionFixtures.Solve(WebProjectionFixtures.CoalOnlyFleet());
        market.Update(f, "00:00");
        Assert.NotEqual(" - ", market.Carbon);

        var off = new GridModel
        {
            BaseMva = f.Model.BaseMva,
            Buses = f.Model.Buses,
            Branches = f.Model.Branches,
            Generators = f.Model.Generators.Select(g => g with { Pg = 0 }).ToArray(),
        };
        market.Update(f with { Model = off }, "00:30");
        Assert.Equal(" - ", market.Carbon);
        Assert.Equal(" - ", market.RenewableShare);
    }

    [Fact]
    public void Bug932_the_inverter_fleet_summary_goes_back_to_off_when_the_rollups_go()
    {
        var fleet = new InverterFleetModel();
        string offStatus = fleet.Status;
        SimFrame f = WebProjectionFixtures.Solve(WebProjectionFixtures.CoalOnlyFleet());
        fleet.Update(f with { AssetFleet = [new AssetClassRollup("BESS", "grid-forming", 4, 12.5, 1, 50)], AssetFleetNetMw = 12.5 });
        Assert.True(fleet.Active);
        Assert.Equal("1", fleet.TotalTripped);

        fleet.Update(f);   // a case with no authored inverter dynamics
        Assert.False(fleet.Active);
        Assert.Equal(offStatus, fleet.Status);
        Assert.Equal(" - ", fleet.NetFleetMw);
        Assert.Equal("0", fleet.ClassCount);
        Assert.Equal("0", fleet.TotalUnits);
        Assert.Equal("0", fleet.TotalTripped);
        Assert.Equal("", fleet.LomWarning);
    }

    // ------------------------------------------------------------------------------------------------ hosting

    [Fact]
    public void Bug903_bug1405_the_host_refuses_an_unpaced_rate_and_an_invalid_step()
    {
        var host = new SimHost();
        Assert.Throws<ArgumentOutOfRangeException>(() => host.PlaybackRate = double.PositiveInfinity);
        Assert.Throws<ArgumentOutOfRangeException>(() => host.PlaybackRate = 1e300);
        host.PlaybackRate = SimHost.BasePlaybackMs / SimHost.MinIntervalMs;   // the fastest allowed: a 1 ms wait
        Assert.Equal(TimeSpan.FromMilliseconds(1), host.Interval);
        host.PlaybackRate = 60;

        foreach (double bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => host.StepMinutes = bad);
        Assert.Equal(SimHost.DefaultStepMinutes, host.StepMinutes);   // nothing stored
        host.StepMinutes = 1.0 / 60;
        Assert.Equal(1.0 / 60, host.StepMinutes);
    }

    [Fact]
    public async Task Bug902_a_second_play_loop_on_the_same_host_is_refused()
    {
        var host = new SimHost();
        using var cts = new CancellationTokenSource();
        Task first = host.RunAsync(_ => Task.CompletedTask, cts.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunAsync(_ => Task.CompletedTask, cts.Token));
        await cts.CancelAsync();
        await first;

        // Once the first has ended, a new loop may run.
        using var again = new CancellationTokenSource();
        await again.CancelAsync();
        await host.RunAsync(_ => Task.CompletedTask, again.Token);
    }

    // ------------------------------------------------------------------------------------------------ models

    [Fact]
    public void Bug1290_sources_compare_paths_as_the_file_system_does()
    {
        string root = AppContext.BaseDirectory;   // only compared as text: nothing is created
        var upper = new ModelSource("a", Path.Combine(root, "UnitA"));
        var lower = new ModelSource("b", Path.Combine(root, "unita"));
        Assert.Equal(OperatingSystem.IsWindows(), upper.SameSourceAs(lower));
        Assert.True(upper.SameSourceAs(new ModelSource("c", Path.Combine(root, "UnitA"))));
        // A bridge endpoint still compares ignoring case.
        Assert.True(new ModelSource("x", "", Bridge: "wss://Host/feed").SameSourceAs(new ModelSource("y", "", Bridge: "wss://host/feed")));
    }

    // ------------------------------------------------------------------------------------------------ assets editing

    [Fact]
    public void Bug607_bug917_bug947_the_author_map_publishes_snapshots_and_an_undefined_kind_is_refused()
    {
        var buses = new List<AuthorMapBus>();
        var branches = new List<AuthorMapBranch>();
        var notDrawn = new List<string> { "bus record 3: no integer id" };
        var map = new AuthorMap(WebProjectionFixtures.MixedFleet(), buses, branches, false, notDrawn);
        notDrawn.Clear();
        Assert.Single(map.NotDrawn);
        Assert.IsNotType<List<AuthorMapBus>>(map.Buses);
        Assert.IsNotType<List<AuthorMapBranch>>(map.Branches);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)map.NotDrawn).Clear());

        Assert.Equal("line", MapEditing.KindText(MapBranchKind.Line));
        Assert.Equal("transformer", MapEditing.KindText(MapBranchKind.Transformer));
        Assert.Throws<ArgumentOutOfRangeException>(() => MapEditing.KindText((MapBranchKind)7));
    }

    [Fact]
    public void Bug989_an_author_node_keeps_its_own_collections_and_read_only_children()
    {
        var colls = new List<AuthoringRecordSet> { new("buses", "Buses", 0, "bus.json", "", true, 3) };
        var node = new AuthorNode("class:buses", "Buses", "3", AuthorNodeKind.Class, "buses", null, colls, null);
        colls[0] = new AuthoringRecordSet("lines", "Lines", 1, "transmission.json", "", true, 2);
        Assert.Equal("buses", node.Collections[0].Role);
        Assert.IsNotType<List<AuthoringRecordSet>>(node.Collections);
        Assert.IsNotType<List<AuthorNode>>(node.Children);
        Assert.Throws<NotSupportedException>(() => ((ICollection<AuthorNode>)node.Children).Add(node));
        Assert.Empty(node.Children);
    }

    // ------------------------------------------------------------------------------------------------ diagrams

    private static DiagramModel TwoBars()
    {
        var m = new DiagramModel();
        DiagramLayout.BusbarRow(m, "BB1", new ScreenPoint(40, 200), 3);
        DiagramLayout.BusbarRow(m, "BB2", new ScreenPoint(40, 400), 3);
        return m;
    }

    [Fact]
    public void Bug740_a_bay_whose_id_collides_changes_nothing()
    {
        DiagramModel m = TwoBars();
        m.Add(new DiagramSymbol("L1/CT", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(900, 900)));
        int version = m.Version, symbols = m.Symbols.Count, connections = m.Connections.Count;
        Assert.Throws<ArgumentException>(() => DiagramLayout.FeederBay(m, "BB1", 0, "L1", FeederEnd.Line, BayDirection.Up, currentTransformer: true));
        Assert.Equal((version, symbols, connections), (m.Version, m.Symbols.Count, m.Connections.Count));

        m.Add(new DiagramSymbol("T1/CB2", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(950, 950)));
        version = m.Version; symbols = m.Symbols.Count;
        Assert.Throws<ArgumentException>(() => DiagramLayout.TransformerBetween(m, "BB1", 1, "BB2", 1, "T1"));
        Assert.Equal((version, symbols, connections), (m.Version, m.Symbols.Count, m.Connections.Count));

        // Without a collision the same bays are placed as before.
        DiagramModel ok = TwoBars();
        DiagramLayout.FeederBay(ok, "BB1", 0, "L1", FeederEnd.Line, BayDirection.Up, currentTransformer: true);
        DiagramLayout.TransformerBetween(ok, "BB1", 1, "BB2", 1, "T1");
        Assert.Equal(new ScreenPoint[] { new(80, 200), new(80, 180) }, ok.Connection("BB1.T0-L1/DS.A").Points);
    }

    [Fact]
    public void Bug1049_bug1050_bug1053_the_diagram_hands_out_no_mutable_list()
    {
        var m = new DiagramModel();
        var taps = new List<double> { 50.0, 150.0 };
        m.Add(new DiagramSymbol("B", DiagramSymbolKind.Busbar, new ScreenPoint(0, 0), Length: 200, Taps: taps));
        taps[0] = double.NaN;
        taps.Add(999);
        Assert.Equal(new[] { 50.0, 150.0 }, m.Symbol("B").Taps);

        m.Add(new DiagramSymbol("Q1", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(50, 60)));
        DiagramConnection c = m.Connect("B", "T0", "Q1", "A");
        Assert.IsNotType<ScreenPoint[]>(c.Points);
        Assert.IsNotType<List<DiagramSymbol>>(m.Symbols);
        Assert.IsNotType<List<DiagramConnection>>(m.Connections);
        Assert.IsNotType<List<DiagramLabel>>(m.Labels);
        int version = m.Version;
        Assert.Throws<NotSupportedException>(() => ((IList<DiagramSymbol>)m.Symbols).RemoveAt(0));
        Assert.Throws<NotSupportedException>(() => ((IList<ScreenPoint>)c.Points)[0] = new ScreenPoint(1, 1));
        Assert.Equal(version, m.Version);
        Assert.Equal(2, m.Symbols.Count);
    }

    [Fact]
    public void Bug1054_undefined_symbol_enums_are_refused_before_the_model_changes()
    {
        var m = new DiagramModel();
        Assert.Throws<ArgumentException>(() => m.Add(new DiagramSymbol("K", (DiagramSymbolKind)999, new ScreenPoint(0, 0))));
        Assert.Throws<ArgumentException>(() => m.Add(new DiagramSymbol("R", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(0, 0), (DiagramRotation)9)));
        Assert.Throws<ArgumentException>(() => m.Add(new DiagramSymbol("S", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(0, 0))
        {
            State = new DiagramState(true, (DiagramSwitchState)42),
        }));
        Assert.Empty(m.Symbols);
        Assert.Equal(0, m.Version);

        m.Add(new DiagramSymbol("Q1", DiagramSymbolKind.CircuitBreaker, new ScreenPoint(0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.SetState("Q1", new DiagramState(true, (DiagramSwitchState)42)));
        Assert.Equal(DiagramSwitchState.Closed, m.Symbol("Q1").State.Switch);
    }
}
