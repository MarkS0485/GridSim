using System.Reflection;
using GridSim.Core.Estimation;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.PowerFlow.Equivalents;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, power-flow batch (2026-12-05): the guards and corrections in GridSim.Core/PowerFlow. Each test names its
/// tracker id. None of them touches the default path of a valid case: they drive the bad input or the corner the fix
/// covers, and where a valid input runs through the changed code they check it is unchanged.
/// </summary>
public class PowerFlowBatchGuardTests
{
    private static readonly PowerFlowOptions Opt = new() { MaxIterations = 100, EnforceQLimits = true };

    // ---- #910 distributed slack --------------------------------------------------------------------------------

    [Fact]
    public void Bug910_an_undefined_participation_rule_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DistributedSlackPowerFlow(new NewtonRaphsonPowerFlow(), (ParticipationRule)99));
    }

    // ---- #729 / #912 / #1085 / #961 area interchange ------------------------------------------------------------------

    [Fact]
    public void Bug729_participation_ranges_whose_sum_overflows_still_share_the_correction()
    {
        GridModel c9 = IeeeCases.Case9();
        var gens = c9.Generators.Select(g => g with { Pmin = 0, Pmax = 1e308 }).ToArray();
        GridModel m = c9.CopyWith(generators: gens);
        MethodInfo shares = typeof(AreaInterchangePowerFlow).GetMethod("Shares", BindingFlags.NonPublic | BindingFlags.Static)!;
        var a = (double[])shares.Invoke(null, new object[] { m, new[] { 0, 1 } })!;
        Assert.Equal(new[] { 1.0, 1.0 }, a);
        (double[] p, double unplaced) = DistributedSlackPowerFlow.Allocate(new[] { 10.0, 20.0 }, a, new[] { 0.0, 0.0 }, new[] { 1e308, 1e308 }, 10.0);
        Assert.Equal(new[] { 15.0, 25.0 }, p);
        Assert.Equal(0.0, unplaced);

        // Ranges that do not overflow keep their values (no scaling).
        GridModel n = c9.CopyWith(generators: c9.Generators.Select(g => g with { Pmin = 10, Pmax = 250 }).ToArray());
        Assert.Equal(new[] { 240.0, 240.0 }, (double[])shares.Invoke(null, new object[] { n, new[] { 0, 1 } })!);
    }

    private static (GridModel Model, List<int> Buses, double Export, int Tie) AreaCase()
    {
        GridModel m = IeeeCases.Case9();
        var buses = new List<int> { 2, 8 };
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m, Opt);
        Assert.True(r.Converged);
        double export = AreaInterchangePowerFlow.Export(m, r, buses, null);
        int tie = Enumerable.Range(0, m.Branches.Count).First(k => buses.Contains(m.Branches[k].From) != buses.Contains(m.Branches[k].To));
        return (m, buses, export, tie);
    }

    [Fact]
    public void Bug912_Bug1085_changing_the_callers_collections_after_construction_changes_nothing()
    {
        (GridModel m, List<int> buses, double export, _) = AreaCase();
        var metered = new Dictionary<int, BranchEnd>();
        var aic = new AreaInterchangePowerFlow(new NewtonRaphsonPowerFlow(),
            new[] { new AreaInterchangeSpec(1, 2, export, 1.0, buses) }, metered);
        buses.Add(1);                          // the slack bus: the validated area never held it
        metered[999] = BranchEnd.To;           // a branch the model does not have
        PowerFlowResult r = aic.Solve(m, Opt);
        Assert.True(r.Converged);
        Assert.True(aic.Settled, aic.LastNote);
        Assert.Equal(AreaInterchangeStatus.Ok, aic.LastAreas.Single().Status);
    }

    [Fact]
    public void Bug961_an_undefined_metered_end_is_refused()
    {
        (GridModel m, List<int> buses, double export, int tie) = AreaCase();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m, Opt);
        var bad = new Dictionary<int, BranchEnd> { [tie] = (BranchEnd)7 };
        Assert.Throws<ArgumentException>(() => AreaInterchangePowerFlow.Export(m, r, buses, bad));
        Assert.Throws<ArgumentException>(() => new AreaInterchangePowerFlow(new NewtonRaphsonPowerFlow(),
            new[] { new AreaInterchangeSpec(1, 2, export, 1.0, buses) }, bad));
        // The defined ends are read as before.
        var to = new Dictionary<int, BranchEnd> { [tie] = BranchEnd.To };
        Assert.True(double.IsFinite(AreaInterchangePowerFlow.Export(m, r, buses, to)));
    }

    // ---- #774 / #775 / #776 switched shunts ---------------------------------------------------------------------------

    private static SwitchedShunt Bank(IReadOnlyList<double> levels, int? controls = null) =>
        new(5, 1.0, 0, 2, 0, 1.05, 1.10, "C5") { StepLevelsMvar = levels, ControlsBus = controls };

    [Fact]
    public void Bug774_the_step_levels_are_copied_at_construction()
    {
        GridModel m = IeeeCases.Case9();
        var levels = new List<double> { 0, 10, 20 };
        var mutated = new SwitchedShuntPowerFlow(new NewtonRaphsonPowerFlow(), new[] { Bank(levels) });
        var fresh = new SwitchedShuntPowerFlow(new NewtonRaphsonPowerFlow(), new[] { Bank(new List<double> { 0, 10, 20 }) });
        levels[1] = 500;
        levels.RemoveAt(2);
        PowerFlowResult a = mutated.Solve(m, Opt);
        PowerFlowResult b = fresh.Solve(m, Opt);
        Assert.True(a.Converged && b.Converged);
        Assert.Equal(fresh.LastSteps, mutated.LastSteps);
        Assert.Equal(b.Vm.Select(BitConverter.DoubleToInt64Bits), a.Vm.Select(BitConverter.DoubleToInt64Bits));
    }

    [Fact]
    public void Bug775_a_non_finite_step_level_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new SwitchedShuntPowerFlow(new NewtonRaphsonPowerFlow(),
            new[] { Bank(new[] { 0.0, 10.0, double.PositiveInfinity }) }));
    }

    [Fact]
    public void Bug776_a_remote_bus_in_another_island_is_refused()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel m = c9.CopyWith(buses: c9.Buses.Append(new Bus(100, BusType.Pq)).ToList());
        var ss = new SwitchedShuntPowerFlow(new NewtonRaphsonPowerFlow(), new[] { Bank(new[] { 0.0, 10.0, 20.0 }, controls: 100) });
        ArgumentException ex = Assert.Throws<ArgumentException>(() => ss.Solve(m, Opt));
        Assert.Contains("island", ex.Message);
    }

    // ---- #957 / #911 / #1211 / #579 / #1088 undefined options -----------------------------------------------------------

    [Fact]
    public void Bug957_an_undefined_fast_decoupled_variant_is_refused_by_the_matrix_builder()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FdlfMatrices.Build(IeeeCases.Case9(), (FdlfVariant)5));
    }

    [Fact]
    public void Bug911_an_undefined_solver_kind_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentOutOfRangeException>(() => SolverSelector.Create((SolverKind)42, m));
        Assert.Throws<ArgumentOutOfRangeException>(() => SolverSelector.Label((SolverKind)42));
        Assert.Equal("Newton-Raphson (dense)", SolverSelector.Label(SolverKind.DenseNewton));
    }

    [Fact]
    public void Bug1211_an_undefined_post_fault_rating_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PowerFlowOptions { PostFaultRating = (PostFaultRating)9 });
        Assert.Equal(PostFaultRating.RateB, new PowerFlowOptions { PostFaultRating = PostFaultRating.RateB }.PostFaultRating);
        Assert.Equal(PostFaultRating.RateA, new PowerFlowOptions().PostFaultRating);
    }

    [Fact]
    public void Bug579_undefined_equivalent_method_and_rei_grouping_are_refused()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m, Opt);
        int[] keep = { 1, 4, 5, 6 };
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkReduction.Reduce(m, r, new ReductionSpec(keep, (EquivalentMethod)77)));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkReduction.Reduce(m, r, new ReductionSpec(keep, EquivalentMethod.Rei, (ReiGrouping)5)));
    }

    [Fact]
    public void Bug1088_a_negative_oltc_pass_cap_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SteadyStateSolver().Solve(IeeeCases.Case9(), null, -1));
    }

    // ---- #1166 non-finite aggregates ------------------------------------------------------------------------------------

    [Fact]
    public void Bug1166_an_infinite_branch_loading_is_not_reported_converged()
    {
        GridModel c9 = IeeeCases.Case9();
        var branches = c9.Branches.Select((b, i) => i == 0 ? b with { RateAMva = 1e-310 } : b).ToArray();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(c9.CopyWith(branches: branches), Opt);
        Assert.False(r.Converged);
        Assert.Equal(PowerFlowStatus.NonFinite, r.Status);

        PowerFlowResult ok = new NewtonRaphsonPowerFlow().Solve(c9, Opt);
        Assert.True(ok.Converged);
        Assert.Equal(PowerFlowStatus.Converged, ok.Status);
    }

    // ---- #1239 mixed-sign slack units ----------------------------------------------------------------------------------

    [Fact]
    public void Bug1239_mixed_sign_units_at_the_slack_bus_keep_their_schedules_and_share_the_change_by_mbase()
    {
        GridModel c9 = IeeeCases.Case9();
        int slack = c9.Buses.First(b => b.Type == BusType.Slack).Id;
        var gens = c9.Generators.Select(g => g.Bus == slack ? g with { Pg = 60, MBase = 300 } : g)
            .Append(new Generator(slack, -50, MBase: 100, Name: "pump")).ToArray();
        GridModel m = c9.CopyWith(generators: gens);
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m, Opt);
        Assert.True(r.Converged);

        int row = r.BusIds.ToList().IndexOf(slack);
        double busGen = r.PInjMw[row] + m.Buses.First(b => b.Id == slack).Pd;
        int[] at = Enumerable.Range(0, gens.Length).Where(i => gens[i].Bus == slack).ToArray();
        double sum = 0;
        foreach (int i in at)
        {
            double p = SolvedGeneration.UnitOutput(m, r, i).PMw;
            double expect = gens[i].Pg + (busGen - 10.0) * (gens[i].MBase / 400.0);
            Assert.True(Math.Abs(p - expect) <= 1e-9 * Math.Max(1, Math.Abs(expect)), $"unit {i}: {p:R} vs {expect:R}");
            sum += p;
        }
        Assert.True(Math.Abs(sum - busGen) <= 1e-9 * Math.Max(1, Math.Abs(busGen)));
        // The pump still pumps (the proportional rule made it -50 / 10 of the bus total).
        Assert.True(SolvedGeneration.UnitOutput(m, r, at[^1]).PMw < 0);
    }

    // ---- #795 / #796 / #804 HVDC ----------------------------------------------------------------------------------------

    private static readonly double K = 3.0 * Math.Sqrt(2.0) / Math.PI;

    private static MtdcConverter Conv(int bus, int dcBus, double setpoint, double vd0Kv, double tapStep = 0, double tapMin = 1, double tapMax = 1) =>
        new(bus, 1, 90, 0, 0, 0, vd0Kv / K, 1, 1, tapMax, tapMin, tapStep, setpoint, dcBus);

    [Fact]
    public void Bug795_a_second_converter_on_the_voltage_converters_ac_bus_is_refused()
    {
        var link = new MtdcLink("M", LccMode.Power, 2,
            new[] { Conv(2, 1, 500, 500), Conv(2, 2, 50, 600) },
            new[] { new MtdcDcBus(1, 2, 0, "D1"), new MtdcDcBus(2, 2, 0, "D2") },
            new[] { new MtdcDcLine(1, 2, 25) });
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => MtdcLinks.Solve(link, new Dictionary<int, double> { [2] = 1.0 }));
        Assert.Contains("ambiguous", ex.Message);
    }

    [Fact]
    public void Bug796_an_mtdc_voltage_converter_tap_search_is_bounded()
    {
        var link = new MtdcLink("M", LccMode.Power, 2,
            new[] { Conv(2, 1, 600, 500, tapStep: 1e-6, tapMin: 0.5, tapMax: 1.5), Conv(3, 2, 50, 600) },
            new[] { new MtdcDcBus(1, 2, 0, "D1"), new MtdcDcBus(2, 3, 0, "D2") },
            new[] { new MtdcDcLine(1, 2, 25) });
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            MtdcLinks.Solve(link, new Dictionary<int, double> { [2] = 1.0, [3] = 1.0 }));
        Assert.Contains("still moving", ex.Message);
    }

    [Fact]
    public void Bug796_an_lcc_inverter_tap_search_is_bounded()
    {
        var rect = new LccConverter(1, 2, 25, 5, 0, 0, 230, 1.0, 1.0, 1.5, 0.5, 0.00625);
        var inv = new LccConverter(3, 2, 25, 15, 0, 0, 230, 1.0, 1.0, 1.5, 0.5, 1e-6);
        double vd = 2 * K * 230 * Math.Cos(15 * Math.PI / 180);
        var link = new LccDcLink("T", LccMode.Current, 0, 200, 1.2 * vd, 0, 0, 0.15, rect, inv);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => LccDcLinks.SolveLink(link, 1.0, 1.0));
        Assert.Contains("LCC tap search", ex.Message);
    }

    [Fact]
    public void Bug804_an_lcc_state_with_a_negative_inverter_dc_voltage_is_refused()
    {
        // Inverter: one bridge, Xc 50 ohm, tap fixed, gamma 15: Vdi = k 230 cos 15 - (3/pi) 50 I, negative at I = 10 kA.
        // Rectifier: 400 kV base, tap fixed, alpha 5..80: Vdr = Vdi + 50 I is reachable, so the normal path is taken.
        var rect = new LccConverter(1, 1, 80, 5, 0, 0, 400, 1.0, 1.0, 1.1, 0.9, 0);
        var inv = new LccConverter(3, 1, 25, 15, 0, 50, 230, 1.0, 1.0, 1.1, 0.9, 0);
        var link = new LccDcLink("N", LccMode.Current, 50, 10_000, 300, 0, 0, 0.15, rect, inv);
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => LccDcLinks.SolveLink(link, 1.0, 1.0));
        Assert.Contains("inverter DC voltage", ex.Message);
    }

    // ---- #790 RMPCT shares --------------------------------------------------------------------------------------------

    [Fact]
    public void Bug790_rmpcts_whose_sum_overflows_share_as_their_proportions()
    {
        GridModel c9 = IeeeCases.Case9();
        GridModel With(double rmpct) => c9.CopyWith(staticVarCompensators: new[]
        {
            new StaticVarCompensator(5, -100, 100, 0, 1.0, 1.0, "S1") { RmpctPercent = rmpct },
            new StaticVarCompensator(5, -100, 100, 0, 1.0, 1.0, "S2") { RmpctPercent = rmpct },
        });
        PowerFlowResult half = new NewtonRaphsonPowerFlow().Solve(With(50), Opt);
        PowerFlowResult huge = new NewtonRaphsonPowerFlow().Solve(With(1e308), Opt);
        Assert.True(half.Converged && huge.Converged);
        Assert.NotNull(huge.StaticVarCompensators);
        Assert.All(huge.StaticVarCompensators!, s => Assert.NotEqual(0.0, s.Mvar));
        Assert.Equal(half.StaticVarCompensators!.Select(s => BitConverter.DoubleToInt64Bits(s.Mvar)),
            huge.StaticVarCompensators!.Select(s => BitConverter.DoubleToInt64Bits(s.Mvar)));
    }
}
