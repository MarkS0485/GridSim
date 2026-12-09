using System.Collections.Generic;
using System.Linq;
using GridSim.Core.Analysis;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #119: DistributionFactors elects each slack-less DC island's reference "the way the AC island pre-pass does", but
/// when every unit on the island is scheduled at 0 MW it took the first bus carrying ANY generator (a synchronous
/// condenser included), while IslandPartition (defect sweep finding 8) elects the bus with the largest real-power
/// capability. The DC election now follows the AC rule, so the PTDF reference is the AC solve's slack.
/// </summary>
public class DcIslandReferenceElectionTests
{
    // 1 slack + 60 MW unit; L12 open, so {2,3,4} is an island with no slack: 2 load, 3 a synchronous condenser
    // (Pmax 0), 4 a 0 MW unit that can make 50 MW (and 5 a 0 MW unit of 30 MW when withThird).
    private static GridModel Islanded(bool withThird)
    {
        var buses = new List<Bus>
        {
            new(1, BusType.Slack, BaseKv: 132),
            new(2, BusType.Pq, Pd: 20, BaseKv: 132),
            new(3, BusType.Pv, BaseKv: 132),
            new(4, BusType.Pv, BaseKv: 132),
        };
        var gens = new List<Generator>
        {
            new(1, Pg: 60, H: 4, MBase: 100),
            new(3, Pg: 0, Pmax: 0, H: 2, MBase: 100),
            new(4, Pg: 0, Pmax: 50, H: 3, MBase: 100),
        };
        var branches = new List<Branch>
        {
            new(1, 2, 0.01, 0.1, Name: "L12", InService: false),
            new(2, 3, 0.01, 0.1, Name: "L23"),
            new(3, 4, 0.01, 0.1, Name: "L34"),
        };
        if (withThird)
        {
            buses.Add(new Bus(5, BusType.Pv, BaseKv: 132));
            gens.Add(new Generator(5, Pg: 0, Pmax: 30, H: 3, MBase: 100));
            branches.Add(new Branch(2, 5, 0.01, 0.1, Name: "L25"));
        }
        return new GridModel { BaseMva = 100, Buses = buses, Generators = gens, Branches = branches };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_zero_mw_island_gets_the_reference_the_ac_pre_pass_elects(bool withThird)
    {
        GridModel m = Islanded(withThird);
        (_, IslandReport ac) = IslandPartition.Prepare(m);
        int acSlack = Assert.Single(ac.ElectedIslands).SlackBus;
        Assert.Equal(4, acSlack);   // the largest Pmax, not the condenser at bus 3

        IReadOnlyList<DcIsland> dc = DistributionFactors.FindIslands(m);
        DcIsland island = dc.Single(i => i.BusIds.Contains(2));
        Assert.Equal(acSlack, island.ReferenceBusId);
    }
}
