using System;
using System.Collections.Generic;
using System.Linq;
using GridSim.Core.Abstractions;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #204: a remote voltage control frozen AT SET-POINT LIMIT was skipped on every later pass, so when another control's
/// step moved its regulated voltage past the target it stayed pinned at the limit and the loop reported Settled. Like
/// AT Q LIMIT, it is now looked at again after every solve and released when its target asks to move back inside.
/// </summary>
public class RemoteVoltageSetPointLimitReleaseTests
{
    // A linear stand-in for the network, so the passes are exact: V3 = 0.4 VgA + 0.7 VgB - 0.1 (A at bus 2 regulates
    // bus 3) and V5 = 0.2 VgB + 0.8 (B at bus 4 regulates bus 5). A hits its 1.2 pu limit while B is still climbing;
    // B's climb then lifts V3 above A's target, which A can reach only by moving back down to 1.0375 pu.
    private sealed class LinearEngine : IPowerFlowSolver
    {
        public PowerFlowResult Solve(GridModel model, PowerFlowOptions? options = null)
        {
            double vgA = model.Generators.Last(g => g.Bus == 2).Vg, vgB = model.Generators.Last(g => g.Bus == 4).Vg;
            var ids = model.Buses.Select(b => b.Id).ToArray();
            var vm = ids.Select(id => id switch
            {
                2 => vgA,
                3 => 0.4 * vgA + 0.7 * vgB - 0.1,
                4 => vgB,
                5 => 0.2 * vgB + 0.8,
                _ => 1.0,
            }).ToArray();
            int n = ids.Length;
            return new PowerFlowResult
            {
                Converged = true, Iterations = 1, MaxMismatch = 0.0, BusIds = ids, Vm = vm, VaDeg = new double[n],
                PInjMw = new double[n], QInjMvar = new double[n], TotalLossMw = 0.0, TotalLossMvar = 0.0,
                LineFlows = Array.Empty<LineFlow>(),
            };
        }
    }

    private static GridModel Model() => new()
    {
        BaseMva = 100,
        Buses = new List<Bus>
        {
            new(1, BusType.Slack, BaseKv: 132), new(2, BusType.Pv, BaseKv: 132), new(3, BusType.Pq, Pd: 10, BaseKv: 132),
            new(4, BusType.Pv, BaseKv: 132), new(5, BusType.Pq, Pd: 10, BaseKv: 132),
        },
        Generators = new List<Generator> { new(1, Pg: 0), new(2, Pg: 10, Vg: 1.19), new(4, Pg: 10, Vg: 0.81) },
        Branches = new List<Branch> { new(1, 2, 0.01, 0.1), new(2, 3, 0.01, 0.1), new(3, 4, 0.01, 0.1), new(4, 5, 0.01, 0.1) },
    };

    [Fact]
    public void A_control_frozen_at_its_set_point_limit_is_released_when_its_target_asks_to_move_back()
    {
        var rv = new RemoteVoltagePowerFlow(new LinearEngine(), new[]
        {
            new RemoteVoltageControl(2, 3, 1.12),
            new RemoteVoltageControl(4, 5, 1.03),
        });
        PowerFlowResult r = rv.Solve(Model());

        Assert.True(rv.Settled);
        RemoteVoltageOutcome a = rv.LastControls[0];
        Assert.Equal(RemoteVoltageStatus.Ok, a.Status);
        Assert.True(Math.Abs(a.RegulatedVpu - 1.12) <= RemoteVoltagePowerFlow.VoltageTolerancePu, $"V3 = {a.RegulatedVpu}");
        Assert.True(a.SetPointPu < RemoteVoltagePowerFlow.MaxSetPointPu);
        Assert.Equal(RemoteVoltageStatus.Ok, rv.LastControls[1].Status);
        Assert.True(r.Converged);
    }

    [Fact]
    public void A_control_still_pushing_against_its_limit_stays_frozen_and_the_loop_settles()
    {
        // Target 1.19 at bus 3 would need VgA = (1.19 + 0.1 - 0.7 * 1.15) / 0.4 = 1.4375 pu: above 1.2 for good.
        var rv = new RemoteVoltagePowerFlow(new LinearEngine(), new[]
        {
            new RemoteVoltageControl(2, 3, 1.19),
            new RemoteVoltageControl(4, 5, 1.03),
        });
        rv.Solve(Model());

        Assert.True(rv.Settled);
        Assert.Equal(RemoteVoltageStatus.AtSetPointLimit, rv.LastControls[0].Status);
        Assert.Equal(RemoteVoltagePowerFlow.MaxSetPointPu, rv.LastControls[0].SetPointPu);
    }
}
