using System.Numerics;
using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Sensitivities;
using GridSim.Core.Estimation;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Protection;
using GridSim.Core.Scheduling;
using GridSim.Core.Simulation;
using GridSim.Core.Viz;
using GridSim.Ui.Visuals;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Deferred decisions batch D7 (2026-12-06): UI, structures, limits and model identity (P3). A solved state, distribution
/// factors and an AC sensitivity engine record the model they came from and are refused with another (#726, #738, #1267);
/// a GridModel holds its own copies of the collections it is given (#824); a display list's commands cannot be cast back to
/// its buffer (#1056); a size-skipped cycle job is Skipped, not Completed (#1327); the viz export, the linear PMU estimate
/// and the study-case expansion refuse work over a documented memory limit, naming it (#1452, #554, #1465). Each test
/// names its tracker id.
/// </summary>
public sealed class RegressionDeferredD7Tests
{
    private static GridModel WithBranchX(GridModel m, int branch, double x) =>
        m.CopyWith(branches: m.Branches.Select((b, i) => i == branch ? b with { X = x } : b).ToList());

    // ------------------------------------------------------------------------------------------------- the fingerprint

    [Fact]
    public void P3_the_fingerprint_is_the_models_content_not_its_instance_layout_or_name()
    {
        GridModel a = IeeeCases.Case9();
        GridModel b = IeeeCases.Case9();
        Assert.NotSame(a, b);
        Assert.Equal(ModelFingerprint.Of(a), ModelFingerprint.Of(b));
        Assert.Equal(64, ModelFingerprint.Of(a).Length);
        // Layout, name and nominal frequency are not part of the solved network.
        GridModel moved = a.CopyWith(buses: a.Buses.Select(x => x with { X = x.X + 0.25, Y = x.Y - 0.5 }).ToList(), name: "renamed", frequencyHz: 50.0);
        Assert.Equal(ModelFingerprint.Of(a), ModelFingerprint.Of(moved));
        // Any electrical change is.
        Assert.NotEqual(ModelFingerprint.Of(a), ModelFingerprint.Of(WithBranchX(a, 0, a.Branches[0].X * 1.5)));
        Assert.NotEqual(ModelFingerprint.Of(a), ModelFingerprint.Of(a.CopyWith(buses: a.Buses.Select((x, i) => i == 4 ? x with { Pd = x.Pd + 1 } : x).ToList())));
    }

    [Fact]
    public void P3_every_core_engine_records_the_model_it_was_given()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult nr = new NewtonRaphsonPowerFlow().Solve(m);
        PowerFlowResult sparse = new SparseNewtonRaphsonPowerFlow().Solve(m);
        PowerFlowResult steady = new SteadyStateSolver().Solve(m);
        Assert.Equal(ModelFingerprint.Of(m), nr.SolvedModelFingerprint());
        Assert.Equal(ModelFingerprint.Of(m), sparse.SolvedModelFingerprint());
        Assert.Equal(ModelFingerprint.Of(m), steady.SolvedModelFingerprint());
    }

    // ------------------------------------------------------------------------------------------------- #726 protection

    [Fact]
    public void D726_protection_refuses_a_state_solved_from_another_model_and_takes_an_equal_copy()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        Assert.True(r.Converged);
        GridModel other = WithBranchX(m, 2, m.Branches[2].X * 2.0);

        ModelMismatchException ex = Assert.Throws<ModelMismatchException>(() => ProtectionAssessment.Assess(other, r));
        Assert.Contains("Protection assessment", ex.Message, StringComparison.Ordinal);
        Assert.Contains("different model", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ModelFingerprint.Of(m), ex.SourceFingerprint);
        Assert.Equal(ModelFingerprint.Of(other), ex.GivenFingerprint);

        // The same model, or a copy with the same content, is accepted as before.
        Assert.NotNull(ProtectionAssessment.Assess(m, r));
        Assert.NotNull(ProtectionAssessment.Assess(m.CopyWith(), r));
    }

    // ------------------------------------------------------------------------------------------------- #738 fault analysis

    [Fact]
    public void D738_fault_analysis_refuses_another_models_prefault_state_and_a_state_with_no_model_is_accepted()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult pre = new NewtonRaphsonPowerFlow().Solve(m);
        GridModel other = m.CopyWith(buses: m.Buses.Select((x, i) => i == 6 ? x with { Pd = x.Pd + 40 } : x).ToList());
        int bus = m.Buses[4].Id;

        Assert.Throws<ModelMismatchException>(() => FaultAnalysis.ThreePhase(other, pre, bus));
        Assert.Throws<ModelMismatchException>(() => FaultAnalysis.Unbalanced(other, pre, bus, FaultType.LineToLine));

        FaultResult own = FaultAnalysis.ThreePhase(m, pre, bus);
        // The faulted state belongs to the model it was computed for, so the relays can assess it with that model.
        Assert.Equal(ModelFingerprint.Of(m), own.State.SolvedModelFingerprint());

        // A state that records no model (read from disk or the bridge) keeps today's behaviour.
        pre.SolvedFrom = null;
        Assert.Null(pre.SolvedModelFingerprint());
        FaultResult anyway = FaultAnalysis.ThreePhase(other, pre, bus);
        Assert.True(anyway.FaultCurrentPu > 0);
    }

    // ------------------------------------------------------------------------------------------------- #1267 sensitivities

    [Fact]
    public void D1267_sensitivities_refuse_a_model_other_than_the_one_their_state_or_factors_came_from()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m, new PowerFlowOptions { Tolerance = 1e-10 });
        Assert.True(r.Converged);
        GridModel other = WithBranchX(m, 3, m.Branches[3].X * 1.7);

        Assert.Throws<ModelMismatchException>(() => AcSensitivityEngine.Build(other, r));
        AcSensitivityEngine engine = AcSensitivityEngine.Build(m, r);
        int target = m.Buses.First(b => b.Type == BusType.Pq).Id;
        Assert.Throws<ModelMismatchException>(() => EffectivenessFactors.ForTarget(other, engine, target));
        Assert.NotEmpty(EffectivenessFactors.ForTarget(m, engine, target));

        DistributionFactors df = DistributionFactors.Build(m);
        int k = Enumerable.Range(0, m.Branches.Count).First(i => !df.OutageIslands(i));
        Assert.Throws<ModelMismatchException>(() => OutageTransferFactors.Column(other, df, k, m.Buses[1].Id));
        Assert.Throws<ModelMismatchException>(() => PhaseShifterSensitivity.FlowSensitivityMwPerRad(other, df, 0));
        Assert.Equal(m.Branches.Count, PhaseShifterSensitivity.FlowSensitivityMwPerRad(m.CopyWith(), df, 0).Length);
    }

    // ------------------------------------------------------------------------------------------------- #824 owned lists

    [Fact]
    public void D824_a_model_is_not_changed_by_the_lists_its_caller_keeps()
    {
        var buses = new List<Bus> { new(1, BusType.Slack), new(2, BusType.Pq, Pd: 10) };
        var branches = new List<Branch> { new(1, 2, 0.01, 0.1) };
        var gens = new List<Generator> { new(1, 10) };
        var m = new GridModel { BaseMva = 100, Buses = buses, Generators = gens, Branches = branches };
        string before = ModelFingerprint.Of(m);

        buses.Add(new Bus(3, BusType.Pq));
        branches[0] = branches[0] with { X = 5.0 };
        gens.Add(new Generator(2, 99) { InService = false });

        Assert.Equal(2, m.Buses.Count);
        Assert.Equal(0.1, m.Branches[0].X);
        Assert.Single(m.Generators);
        Assert.Single(m.AllGenerators);
        Assert.Equal(before, ModelFingerprint.Of(m));
        // The model's own lists cannot be cast back and changed either.
        Assert.IsNotType<List<Bus>>(m.Buses);
        Assert.IsNotType<Bus[]>(m.Buses);
        // A copy carries the model's own lists by reference (no new allocation per copy).
        Assert.Same(m.Buses, m.CopyWith().Buses);
        Assert.Same(m.Generators, m.CopyWith(branches: m.Branches).Generators);
    }

    // ------------------------------------------------------------------------------------------------- #1056 display list

    [Fact]
    public void D1056_display_list_commands_cannot_be_cast_back_to_the_buffer()
    {
        var list = new VisualDisplayList();
        list.Add(new VisualPushOpacityCommand(0.5));
        list.Add(VisualPopCommand.Instance);
        IReadOnlyList<VisualCommand> commands = list.Commands;
        Assert.IsNotType<List<VisualCommand>>(commands);
        Assert.Equal(2, commands.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<VisualCommand>)commands).RemoveAt(1));
        Assert.Equal(2, list.Commands.Count);
    }

    // ------------------------------------------------------------------------------------------------- #1327 skipped job

    [Fact]
    public void D1327_a_size_gated_harmonics_job_is_skipped_with_its_reason_not_completed()
    {
        GridModel m = IeeeCases.Case9();
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        var frame = new SimFrame(m, r, 0.0, 0, 60.0, 0.0, 0.0);
        var opt = new CycleOptions { Workers = 1, HarmonicsBusLimit = 5 };
        var scheduler = new CycleScheduler(opt, new[] { AnalysisJobLibrary.Harmonics(opt) });
        CycleResult result = scheduler.RunCycle(frame, () => new NewtonRaphsonPowerFlow(), 0.0);

        JobResult job = Assert.Single(result.Results);
        Assert.Equal(JobOutcome.Skipped, job.Outcome);
        Assert.Contains("harmonics bus limit 5", job.Error, StringComparison.Ordinal);
        Assert.IsType<JobSkipped>(job.Payload);
        Assert.Equal(0, result.HighCompleted);
        Assert.Equal(1, result.HighSkipped);
        Assert.True(result.HighTierMet);   // the job ran (the scheduler's guarantee); it is not counted as coverage
    }

    // ------------------------------------------------------------------------------------------------- rule 6 limits

    [Fact]
    public void D1452_a_viz_export_over_the_frame_memory_limit_is_refused_by_name_before_any_solve()
    {
        GridModel m = IeeeCases.Case9();
        long one = VizExport.EstimatedFrameBytes(m.BusCount, 1);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => VizExport.Build(m, 3, 2 * one));
        Assert.Contains("VizExport.DefaultMaxFrameBytes", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, VizExport.Build(m, 2, 2 * one).Frames.Length);
        // The CLI default of 72 frames of gb-full (3,539 buses) is far inside the default limit.
        Assert.True(VizExport.EstimatedFrameBytes(3539, 72) < VizExport.DefaultMaxFrameBytes);
    }

    [Fact]
    public void D554_the_linear_pmu_estimate_has_a_memory_limit_that_admits_gb_full()
    {
        GridModel m = IeeeCases.Case9();
        PmuVoltageMeasurement[] v = m.Buses.Select(b => new PmuVoltageMeasurement(b.Id, new Complex(1.0, 0.0), 0.01)).ToArray();
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() =>
            LinearPmuStateEstimator.Estimate(m, v, Array.Empty<PmuCurrentMeasurement>(), 1024));
        Assert.Contains("LinearPmuStateEstimator.DefaultMaxDenseBytes", ex.Message, StringComparison.Ordinal);
        Assert.True(LinearPmuStateEstimator.Estimate(m, v, Array.Empty<PmuCurrentMeasurement>()).Converged);
        // gb-full with a phasor at every bus and on every branch (about 5,000) is inside the default: never refused.
        Assert.True(LinearPmuStateEstimator.EstimatedDenseBytes(3539, 3539 + 5000) < LinearPmuStateEstimator.DefaultMaxDenseBytes);
    }

    [Fact]
    public void D1465_the_study_case_expansion_estimate_admits_hundreds_of_gb_full_cases()
    {
        GridModel m = IeeeCases.Case9();
        Assert.Equal(0, GridSim.Core.Analysis.StudyCases.StudyCaseExpansion.EstimatedCaseBytes(m, 0));
        long per = GridSim.Core.Analysis.StudyCases.StudyCaseExpansion.EstimatedCaseBytes(m, 1);
        Assert.Equal(256L * (m.Buses.Count + m.Branches.Count + m.AllGenerators.Count + 1), per);
        Assert.True(1000 * 256L * (3539 + 5000 + 2000 + 1) < GridSim.Core.Analysis.StudyCases.StudyCaseExpansion.DefaultMaxCaseBytes);
    }
}
