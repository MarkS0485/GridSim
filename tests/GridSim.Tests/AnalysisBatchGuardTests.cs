using System.Numerics;
using GridSim.Core.Analysis.DistributionOptimisation;
using GridSim.Core.Analysis.PlanningStudies;
using GridSim.Core.Analysis.Probabilistic;
using GridSim.Core.Analysis.Reliability;
using GridSim.Core.Analysis.Reliability.Network;
using GridSim.Core.Analysis.StudyCases;
using GridSim.Core.Analysis.VoltageStability;
using GridSim.Core.Assets;
using GridSim.Core.Distribution.Meshed;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.IO;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, analysis batch 5a (2026-12-05): the guards and defensive copies of GridSim.Core.Analysis (probabilistic,
/// reliability, dynamics study, distribution optimisation, study cases, contingency inputs, voltage stability). Each test
/// names its tracker id. Every valid input is computed exactly as before; these cases are malformed or extreme inputs that
/// used to be accepted (or caller lists that could be changed after validation).
/// </summary>
public sealed class AnalysisBatchGuardTests
{
    // ------------------------------------------------------------------------------------------------ probabilistic

    private static PlfRequest Plf(UncertainInput input, PlfEvaluator evaluator) =>
        new([input], null, evaluator, ProbabilisticMethod.MonteCarlo, 4, null, 1);

    [Fact]
    public void Bug873_an_undefined_evaluator_or_target_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        var ok = new UncertainInput("load5", UncertainTarget.BusLoad, 5, 0, new NormalDistribution(90, 1));
        Assert.ThrowsAny<ArgumentException>(() => ProbabilisticLoadFlow.Run(m, Plf(ok, (PlfEvaluator)99)));
        var badTarget = ok with { Target = (UncertainTarget)9 };
        Assert.ThrowsAny<ArgumentException>(() => ProbabilisticLoadFlow.Run(m, Plf(badTarget, PlfEvaluator.Dc)));
    }

    [Fact]
    public void Bug549_a_dc_sample_that_overflows_fails_instead_of_entering_a_complete_result()
    {
        // ln X ~ N(1000, 1): every quantile is exp(~1000), which overflows to infinity.
        var huge = new UncertainInput("load5", UncertainTarget.BusLoad, 5, 0, new LogNormalDistribution(1000, 1));
        PlfResult r = ProbabilisticLoadFlow.Run(IeeeCases.Case9(), Plf(huge, PlfEvaluator.Dc));
        Assert.Equal(ProbabilisticStatus.Incomplete, r.Status);
        Assert.Equal(0, r.Converged);
        Assert.Equal(4, r.FailedSamples.Count);
        Assert.All(r.FailedSamples, f => Assert.Equal("NonFinite", f.Status));
    }

    [Fact]
    public void Bug553_a_negative_capacity_state_is_refused()
    {
        var units = new[] { new AdequacyUnit("neg", new DiscreteDistribution([(-100.0, 1.0)])) };
        Assert.ThrowsAny<ArgumentException>(() =>
            GenerationAdequacy.Run(new AdequacyRequest(units, [50.0], ProbabilisticMethod.Convolution, 1, null, 1)));
    }

    [Fact]
    public void Bug633_the_atoms_cannot_be_cast_back_and_changed()
    {
        var d = new DiscreteDistribution([(1.0, 0.25), (3.0, 0.75)]);
        Assert.False(d.Atoms is ValueTuple<double, double>[]);
        Assert.Throws<NotSupportedException>(() => ((IList<(double, double)>)d.Atoms)[0] = (5.0, 0.25));
        Assert.Equal(new[] { 1.0, 3.0 }, d.Atoms.Select(a => a.Value).ToArray());
    }

    [Fact]
    public void Bug637_a_convolution_beyond_the_multiply_add_budget_is_refused()
    {
        // About 147 000 cells each (+-7.35 sd at 1e-4): 2.2e10 cell pairs, above the 1e10 budget, though the 294 000-cell
        // output is far inside the size limit.
        LatticePmf a = LatticePmf.OfTerm(new NormalDistribution(0, 1), 1.0, 1e-4);
        LatticePmf b = LatticePmf.OfTerm(new NormalDistribution(0, 1), 1.0, 1e-4);
        Assert.True((long)a.Mass.Length * b.Mass.Length > LatticePmf.MaxConvolutionProducts);
        var ex = Assert.ThrowsAny<InvalidOperationException>(() => a.Convolve(b));
        Assert.Contains("multiply-add", ex.Message, StringComparison.Ordinal);
        // A small convolution is unchanged: two exact unit atoms make the sum's atoms.
        LatticePmf sum = LatticePmf.OfTerm(new DiscreteDistribution([(0.0, 0.5), (1.0, 0.5)]), 1.0, 1.0)
            .Convolve(LatticePmf.OfTerm(new DiscreteDistribution([(0.0, 0.5), (1.0, 0.5)]), 1.0, 1.0));
        Assert.Equal(new[] { 0.25, 0.5, 0.25 }, sum.Mass.ToArray());
    }

    // ------------------------------------------------------------------------------------------------ reliability

    [Fact]
    public void Bug552_the_monte_carlo_rate_bound_is_inside_the_exact_poisson_range()
    {
        // exp(-lambda) underflows near 745; every rate the sampler accepts keeps a normal p0, so the inversion is exact.
        Assert.True(NetworkMonteCarloRunner.MaxFailuresPerYear < 745.0);
        Assert.True(Math.Exp(-NetworkMonteCarloRunner.MaxFailuresPerYear) > 0.0);
        int median = NetworkMonteCarloRunner.Poisson(NetworkMonteCarloRunner.MaxFailuresPerYear, 0.5);
        Assert.InRange(median, 650, 750);
    }

    private static ReliabilityRequest Feeder(double rate, double repair) => new(
        [new ReliabilityComponent("c1", null, false, false, rate, repair)],
        [new ReliabilityLoadPoint("lp", "c1", 10, 1.0)],
        new ReliabilityAssumptions(ReliabilityStudy.IndependentFirstOrder, ReliabilityStudy.NoAlternateSupply, 8760));

    [Fact]
    public void Bug1468_an_overflowing_rate_times_repair_is_refused_not_reported_complete()
    {
        Assert.Equal("COMPLETE", ReliabilityStudy.Run(Feeder(0.1, 5)).Status);
        Assert.Throws<ArgumentException>(() => ReliabilityStudy.Run(Feeder(1e200, 1e200)));
    }

    private static (GridModel Model, BoundGroups Groups) GroupOnBranch0()
    {
        GridModel m = IeeeCases.Case9();
        Branch b0 = m.Branches[0];
        var set = new ModelGroupSet("0", [new ModelGroup("g", GroupKind.Free, null, [], [], [new GroupBranch(0, b0.From, b0.To)], null)]);
        return (m, BoundGroups.Bind(set, m));
    }

    [Fact]
    public void Bug1430_failure_groups_bound_to_another_case_are_refused()
    {
        (GridModel m, BoundGroups groups) = GroupOnBranch0();
        FailureGroupData[] data = [new FailureGroupData("g", null, 0.1, 5.0, 1.0)];
        Assert.Single(FailureModel.Resolve(m, groups, data, []));
        GridModel other = m.CopyWith(branches: m.Branches.Reverse().ToList());
        Assert.NotEqual((m.Branches[0].From, m.Branches[0].To), (other.Branches[0].From, other.Branches[0].To));
        Assert.Throws<ArgumentException>(() => FailureModel.Resolve(other, groups, data, []));
    }

    [Fact]
    public void Bug1325_an_undefined_network_method_is_refused()
    {
        (GridModel m, BoundGroups groups) = GroupOnBranch0();
        var request = new NetworkReliabilityRequest(m, groups, [new FailureGroupData("g", null, 0.1, 5.0, 1.0)], [], [], [], [],
            [new NetworkLoadPoint("lp", 5, 10, null)], null, 8760, new AcVerificationOptions(false), (NetworkMethod)7);
        var ex = Assert.Throws<ArgumentException>(() => NetworkReliabilityStudy.Run(request));
        Assert.Contains("not a defined method", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ study cases

    [Fact]
    public void Bug1431_bound_groups_keep_the_membership_they_validated()
    {
        GridModel m = IeeeCases.Case9();
        var buses = new List<int> { 5, 7 };
        var set = new ModelGroupSet("0", new List<ModelGroup> { new("g", GroupKind.Free, null, buses, [], [], null) });
        BoundGroups bound = BoundGroups.Bind(set, m);
        buses.Add(9);
        buses[0] = 1;
        Assert.Equal(new[] { 5, 7 }, bound.Set.Groups[0].Buses);
        Assert.Equal(new[] { 5, 7 }, bound.Get("g").Group.Buses);
        Assert.Equal(new[] { 5, 7 }, bound.Get("g").BusIds);
        Assert.False(bound.Groups is List<BoundGroup>);
        Assert.False(bound.Get("g").BusIds is int[]);
    }

    [Fact]
    public void Bug962_an_undefined_scenario_quantity_or_action_is_refused()
    {
        static OperationScenario One(ScenarioQuantity q, ScenarioAction a) =>
            new("s", null, [new ScenarioOperation("o", null, q, a, PlanningValue.Of(1.0))]);
        ScenarioExpander.Validate(One(ScenarioQuantity.PdMw, ScenarioAction.Set), null);
        Assert.Throws<StudyCaseException>(() => ScenarioExpander.Validate(One((ScenarioQuantity)99, ScenarioAction.Set), null));
        Assert.Throws<StudyCaseException>(() => ScenarioExpander.Validate(One(ScenarioQuantity.PdMw, (ScenarioAction)5), null));
    }

    [Fact]
    public void Bug1432_a_variation_id_in_the_scenario_namespace_is_refused()
    {
        new VariationSet([new Variation("peak", null, null, [])], []).Validate();
        var ex = Assert.Throws<StudyCaseException>(() => new VariationSet([new Variation("scenario.peak", null, null, [])], []).Validate());
        Assert.Contains("reserved", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ dynamics

    [Fact]
    public void Bug759_a_huge_scan_depth_still_probes_above_the_first_loss()
    {
        // Stable to 4 steps, unstable at 5 to 7, a stable pocket at 8, unstable above. h + int.MaxValue used to wrap
        // negative, so the probe ran zero times and the pocket was missed.
        static bool Survives(int s) => s <= 4 || s == 8;
        CctBracket depth16 = CctSearch.Run(Survives, 20, 0.01, 18, 16);
        CctBracket huge = CctSearch.Run(Survives, 20, 0.01, 18, int.MaxValue);
        Assert.Equal(8, depth16.PocketStableSteps);
        Assert.Equal(8, huge.PocketStableSteps);
        Assert.Equal((depth16.StableSteps, depth16.UnstableSteps), (huge.StableSteps, huge.UnstableSteps));
    }

    // ------------------------------------------------------------------------------------------------ distribution optimisation

    private static PhaseFrameModel PhaseFeeder(bool lateral)
    {
        string[] wires = ["a", "b", "c", "n"];
        var z = new Complex[4, 4];
        for (int i = 0; i < 4; i++) z[i, i] = new Complex(0.01, 0.01);
        Complex V(double deg) => GridSim.Core.Numerics.DetMath.FromPolar(230.0, deg * Math.PI / 180.0);
        double[] kw = [10, 20, 30];
        var loads = kw.Select((p, i) => FrameLoad.Wye($"L{i + 1}", "m", [new Complex(p * 1000.0, 0)], 230.0, phases: ["a"])).ToArray();
        var nodes = new List<FrameNode> { new("s", wires), new("m", wires) };
        var branches = new List<FrameBranch> { new("head", "s", "m", wires, z) };
        if (lateral)
        {
            nodes.Add(new FrameNode("x", wires));
            branches.Add(new FrameBranch("lat", "m", "x", wires, z));
        }
        return new PhaseFrameModel("phase3", nodes, [new FrameSource("s", wires, [V(0), V(-120), V(120), Complex.Zero])], branches, loads);
    }

    [Fact]
    public void Bug1345_a_named_head_branch_must_touch_a_source()
    {
        PhaseFrameModel f = PhaseFeeder(lateral: true);
        Assert.Equal("head", PhaseBalancing.Run(f, new PhaseBalanceOptions { HeadBranch = "head" }).HeadBranch);
        var ex = Assert.Throws<ArgumentException>(() => PhaseBalancing.Run(f, new PhaseBalanceOptions { HeadBranch = "lat" }));
        Assert.Contains("does not touch a source node", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug588_the_unbalance_factor_does_not_depend_on_the_order_the_phases_are_listed()
    {
        PhaseFrameModel f = PhaseFeeder(lateral: false);
        PhaseBalanceResult abc = PhaseBalancing.Run(f);
        PhaseBalanceResult acb = PhaseBalancing.Run(f, new PhaseBalanceOptions { Phases = ["a", "c", "b"] });
        Assert.True(abc.VufBefore < 0.5, FormattableString.Invariant($"VUF {abc.VufBefore:R}"));
        // The before state is the same solve of the same case; only the order listed differed.
        Assert.Equal(BitConverter.DoubleToInt64Bits(abc.VufBefore), BitConverter.DoubleToInt64Bits(acb.VufBefore));
    }

    // ------------------------------------------------------------------------------------------------ contingency inputs

    [Fact]
    public void Bug1298_a_nan_derate_or_a_bad_tap_is_refused()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Throws<ArgumentException>(() => PassivePlantFleet.ApplyTo(m,
            [new BranchPlantState("T1", new PlantStateUpdate(null, double.NaN, 0.0))]));
        Assert.Throws<ArgumentException>(() => PassivePlantFleet.ApplyTo(m,
            [new BranchPlantState("T1", new PlantStateUpdate(0.0, 0.1, 0.0))]));
        Assert.Same(m, PassivePlantFleet.ApplyTo(m, []));
    }

    // ------------------------------------------------------------------------------------------------ voltage stability

    [Fact]
    public void Bug547_983_a_step_too_fine_for_the_sweep_bound_is_refused_before_any_solve()
    {
        Assert.Throws<ArgumentException>(() => QvCurve.Compute(IeeeCases.Case9(), 5, 0.4, 1.2, 1e-300));
        Assert.Throws<ArgumentException>(() => QvCurve.Compute(IeeeCases.Case9(), 5, 0.4, 1.2, 1e-8));
    }

    [Fact]
    public void Bug987_a_range_that_does_not_hold_the_operating_point_is_out_of_scope()
    {
        QvCurveResult r = QvCurve.Compute(IeeeCases.Case9(), 5, 1.15, 1.2, 0.01);
        Assert.StartsWith("OUT OF SCOPE", r.Status, StringComparison.Ordinal);
        Assert.Empty(r.Points);
    }
}
