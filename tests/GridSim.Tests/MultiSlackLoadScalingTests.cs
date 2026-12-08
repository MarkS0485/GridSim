using System.Collections.Generic;
using System.Linq;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Qsts;
using GridSim.Core.Simulation;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #200 / #192: GridScenario.AtLoad and QSTS generationFollowsLoad treated only the FIRST slack bus as the balancer, so
/// the units at every other island's slack bus had their Pg scaled by the load factor as if they tracked demand. Every
/// slack bus's units are now left unscaled; a one-slack case gives the same model as before.
/// <para>Re-specified 2026-12 (#1281, deferred decision D8): the scaled case is then balanced ISLAND BY ISLAND. The old
/// tests asserted that the second island's slack unit stays at its file value (30 MW) after AtLoad, because the
/// Dispatcher computed one global target and put it all on the first slack bus. That was wrong: island {101, 102} has no
/// branch to case9, so nothing outside it can supply its load or its losses; its slack unit must make its own demand,
/// 20 MW x the load factor, plus the 2 % loss allowance (16 x 1.02 = 16.32 MW at factor 0.8), and the first island's slack
/// must not carry it. Every other assertion is unchanged.</para>
/// </summary>
public class MultiSlackLoadScalingTests
{
    // case9 plus a second island {101, 102} with its own slack unit (bus 101, 30 MW) and 20 MW of load.
    private static GridModel TwoIslands()
    {
        GridModel m = IeeeCases.Case9();
        var buses = m.Buses.ToList();
        buses.Add(new Bus(101, BusType.Slack, BaseKv: 230));
        buses.Add(new Bus(102, BusType.Pq, Pd: 20, Qd: 5, BaseKv: 230));
        var gens = m.Generators.ToList();
        gens.Add(new Generator(101, Pg: 30, Pmax: 100));
        var branches = m.Branches.ToList();
        branches.Add(new Branch(101, 102, 0.01, 0.1, Name: "L101-102"));
        return m.CopyWith(buses: buses, generators: gens, branches: branches);
    }

    [Fact]
    public void AtLoad_balances_each_islands_slack_on_its_own_demand()
    {
        GridModel m = TwoIslands();
        GridModel s = GridScenario.AtLoad(m, 0.8);
        // #1281: the second island's slack unit makes its own island's demand plus the loss allowance (was 30.0, its file
        // value, with that island's 16 MW put on case9's slack).
        Assert.Equal(20 * 0.8 * (1 + 0.02), s.Generators.Single(g => g.Bus == 101).Pg);
        Generator pv = m.Generators.First(g => g.Bus == 2);
        Assert.Equal(pv.Pg * 0.8, s.Generators.First(g => g.Bus == 2).Pg);   // a PV unit still tracks demand
    }

    [Fact]
    public void AtLoad_with_one_slack_is_the_model_it_always_was()
    {
        GridModel m = IeeeCases.Case9();
        GridModel s = GridScenario.AtLoad(m, 0.8);
        int slack = m.Buses.Single(b => b.Type == BusType.Slack).Id;
        for (int i = 0; i < m.Generators.Count; i++)
            Assert.Equal(m.Generators[i].Bus == slack ? s.Generators[i].Pg : m.Generators[i].Pg * 0.8, s.Generators[i].Pg);
    }

    [Fact]
    public void Qsts_generation_following_load_balances_each_islands_slack_on_its_own_demand()
    {
        GridModel m = TwoIslands();
        var prof = new QstsProfile("p", 900, new[] { 0.8, 0.9 });
        var study = new QstsStudy
        {
            StepSeconds = 900, Steps = 2, Profiles = new[] { prof }, Loads = new[] { new QstsLoadBinding(null, "p") }, GenerationFollowsLoad = true,
        };
        QstsResult q = new QstsEngine(new NewtonRaphsonPowerFlow()).Run(m, study);
        Assert.True(q.Completed);
        PowerFlowResult? prev = null;
        for (int k = 0; k < 2; k++)
        {
            GridModel mk = GridScenario.AtLoad(m, prof.Values[k]);
            Assert.Equal(20 * prof.Values[k] * (1 + 0.02), mk.Generators.Single(g => g.Bus == 101).Pg);   // #1281: was 30.0
            if (prev is not null) mk = GridScenario.WithSolvedVoltages(mk, prev);
            PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(mk);
            for (int i = 0; i < r.Vm.Length; i++) Assert.Equal(r.Vm[i], q.Steps[k].Vm![i]);
            Assert.Equal(r.TotalLossMw, q.Steps[k].LossMw);
            prev = r;
        }
    }
}
