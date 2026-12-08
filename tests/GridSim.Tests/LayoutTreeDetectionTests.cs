using System.Collections.Generic;
using GridSim.Core.Layout;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #212: GraphLayout.EnsureLayout and TopologyTiers.Assign decided "tree" by edge count on a multigraph, so a radial
/// feeder with a double circuit was laid out and tiered as a meshed network, and TopologyTiers took a disconnected graph
/// with a cycle (n-1 edges) for a tree. Both now count distinct neighbour pairs; TopologyTiers also needs connectivity.
/// </summary>
public class LayoutTreeDetectionTests
{
    // Radial feeder 1-2-3-4-5-6 with a 3-7 spur; doubled: a second circuit 2-3 (a parallel line).
    private static GridModel Feeder(bool doubleCircuit)
    {
        var buses = new List<Bus> { new(1, BusType.Slack, BaseKv: 11) };
        for (int id = 2; id <= 7; id++) buses.Add(new Bus(id, BusType.Pq, Pd: 1, BaseKv: 11));
        var branches = new List<Branch>
        {
            new(1, 2, 0.01, 0.1), new(2, 3, 0.01, 0.1), new(3, 4, 0.01, 0.1), new(4, 5, 0.01, 0.1), new(5, 6, 0.01, 0.1),
            new(3, 7, 0.01, 0.1),
        };
        if (doubleCircuit) branches.Add(new Branch(2, 3, 0.01, 0.1, Name: "2-3 circuit 2"));
        return new GridModel { BaseMva = 100, Buses = buses, Generators = new List<Generator> { new(1, Pg: 6) }, Branches = branches };
    }

    [Fact]
    public void A_double_circuit_feeder_gets_the_radial_layout_of_the_same_feeder_with_one_circuit()
    {
        GridModel single = GraphLayout.EnsureLayout(Feeder(doubleCircuit: false));
        GridModel doubled = GraphLayout.EnsureLayout(Feeder(doubleCircuit: true));
        for (int i = 0; i < single.Buses.Count; i++)
        {
            Assert.Equal(single.Buses[i].X, doubled.Buses[i].X);
            Assert.Equal(single.Buses[i].Y, doubled.Buses[i].Y);
        }
    }

    private static List<IReadOnlyList<int>> Adjacency(int n, params (int A, int B)[] edges)
    {
        var adj = new List<List<int>>();
        for (int i = 0; i < n; i++) adj.Add(new List<int>());
        foreach ((int a, int b) in edges) { adj[a].Add(b); adj[b].Add(a); }
        return adj.ConvertAll(l => (IReadOnlyList<int>)l);
    }

    [Fact]
    public void A_double_circuit_tree_is_tiered_as_the_same_tree_with_one_circuit()
    {
        var single = Adjacency(7, (0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (2, 6));
        var doubled = Adjacency(7, (0, 1), (1, 2), (1, 2), (2, 3), (3, 4), (4, 5), (2, 6));
        Assert.Equal(TopologyTiers.Assign(7, single, 0), TopologyTiers.Assign(7, doubled, 0));
    }

    [Fact]
    public void A_disconnected_graph_with_a_cycle_is_not_tiered_as_a_tree()
    {
        // A 4-cycle 0-1-2-3 plus an isolated bus 4: n - 1 = 4 edges, but not a tree. Betweenness is the same on every
        // cycle bus and 0 on the isolated one, so the ranks are the index order and the pyramid gives tiers 3, 3, 4, 4
        // to buses 1 to 4 (bus 0, the highest degree, is pinned to 0). The subtree-size path ranked bus 3 second
        // (it roots the DFS branch 3-2), giving { 0, 3, 4, 3, 4 }.
        var adj = Adjacency(5, (0, 1), (1, 2), (2, 3), (3, 0));
        Assert.Equal(new[] { 0, 3, 3, 4, 4 }, TopologyTiers.Assign(5, adj, -1));
    }
}
