using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using GridSim.Core.Analysis;
using GridSim.Core.IO;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using GridSim.Core.Scheduling;
using GridSim.Core.Simulation;
using Xunit;

namespace GridSim.Tests.Scheduling;

/// <summary>
/// experiment/accel-tier: the accelerator lane beside the High and Low tiers. The cycle never waits for it; a slow run
/// finishes on its own frame and says which; a newer frame replaces a queued one; the DC pair screen hands its worst pairs
/// to the Low-tier AC verification job.
/// </summary>
public class AccelLaneTests
{
    private static SimFrame Frame(GridModel m, int tick)
    {
        PowerFlowResult r = new NewtonRaphsonPowerFlow().Solve(m);
        return new SimFrame(m, r, 0, tick, 50.0, r.PInjMw.Where(p => p > 0).Sum(), m.Buses.Sum(b => b.Pd));
    }

    private static CycleContext Ctx(SimFrame f, long cycle) => new() { Frame = f, CycleIndex = cycle, SolverFactory = () => new NewtonRaphsonPowerFlow() };

    private static GridModel Case30Tight()
    {
        GridModel m = S10TestSupport.LoadMatpower("lib/case30.m").Model;
        return m.CopyWith(branches: m.Branches.Select(b => b with { RateAMva = b.RateAMva * 0.6 }).ToList());
    }

    [Fact]
    public void A_newer_frame_replaces_a_queued_post_and_results_carry_their_own_frame()
    {
        using var gate = new ManualResetEventSlim(false);
        var ran = new List<long>();
        var slow = new AcceleratorWork { Id = "slow", Name = "slow", Run = (ctx, ct) => { gate.Wait(ct); lock (ran) ran.Add(ctx.CycleIndex); return ctx.CycleIndex; } };
        var other = new AcceleratorWork { Id = "other", Name = "other", Run = (ctx, ct) => { lock (ran) ran.Add(100 + ctx.CycleIndex); return null; } };
        GridModel m = IeeeCases.Case9();
        SimFrame f = Frame(m, 1);

        using var lane = new AcceleratorLane();
        lane.Post(slow, Ctx(f, 0));                 // starts at once and blocks on the gate
        SpinWait.SpinUntil(() => lane.Running == "slow", TimeSpan.FromSeconds(10));
        lane.Post(slow, Ctx(f, 1));                 // queued
        lane.Post(other, Ctx(f, 1));
        lane.Post(slow, Ctx(f, 2));                 // replaces the queued cycle-1 post, keeps its place
        Assert.Equal(2, lane.Pending);
        gate.Set();
        Assert.True(lane.WaitIdle(TimeSpan.FromSeconds(10)));

        Assert.Equal(new long[] { 0, 2, 101 }, ran);
        IReadOnlyList<AcceleratorResult> done = lane.Drain();
        Assert.Equal(new long[] { 0, 2, 1 }, done.Select(r => r.FrameCycle));
        Assert.All(done, r => Assert.Equal(JobOutcome.Completed, r.Outcome));
        Assert.Empty(lane.Drain());
    }

    [Fact]
    public void A_faulted_run_is_reported_and_dispose_cancels_a_running_one()
    {
        GridModel m = IeeeCases.Case9();
        SimFrame f = Frame(m, 1);
        var lane = new AcceleratorLane();
        lane.Post(new AcceleratorWork { Id = "bad", Name = "bad", Run = (_, _) => throw new InvalidOperationException("boom") }, Ctx(f, 0));
        Assert.True(lane.WaitIdle(TimeSpan.FromSeconds(10)));
        AcceleratorResult bad = Assert.Single(lane.Drain());
        Assert.Equal(JobOutcome.Faulted, bad.Outcome);
        Assert.Contains("boom", bad.Error);

        lane.Post(new AcceleratorWork { Id = "forever", Name = "forever", Run = (_, ct) => { ct.WaitHandle.WaitOne(); ct.ThrowIfCancellationRequested(); return null; } }, Ctx(f, 1));
        SpinWait.SpinUntil(() => lane.Running == "forever", TimeSpan.FromSeconds(10));
        lane.Dispose();
        Assert.Equal(JobOutcome.Cancelled, Assert.Single(lane.Drain()).Outcome);
        Assert.Throws<ObjectDisposedException>(() => lane.Post(new AcceleratorWork { Id = "x", Name = "x", Run = (_, _) => null }, Ctx(f, 2)));
    }

    [Fact]
    public void The_cycle_does_not_wait_for_the_lane_and_reports_its_results_when_they_land()
    {
        GridModel m = IeeeCases.Case9();
        using var gate = new ManualResetEventSlim(false);
        var bulk = new AcceleratorWork { Id = "bulk", Name = "bulk", Run = (ctx, ct) => { gate.Wait(ct); return "done"; } };
        using var lane = new AcceleratorLane();
        var sched = new CycleScheduler(new CycleOptions { WindowMs = 0, Workers = 2 }, AnalysisJobLibrary.Build(m, new CycleOptions(), new HashSet<string> { "watch" }),
            lane: lane, bulkWork: new[] { bulk });

        CycleResult c0 = sched.RunCycle(Frame(m, 1), () => new NewtonRaphsonPowerFlow(), 0);
        Assert.True(c0.HighTierMet);
        Assert.Empty(c0.AcceleratorResults);              // the bulk run is still blocked: the cycle went on without it
        gate.Set();
        SpinWait.SpinUntil(() => lane.Running is null && lane.Pending == 0, TimeSpan.FromSeconds(10));
        Assert.True(lane.WaitIdle(TimeSpan.FromSeconds(10)));

        CycleResult c1 = sched.RunCycle(Frame(m, 2), () => new NewtonRaphsonPowerFlow(), 0);
        Assert.Contains(c1.AcceleratorResults, r => r.Id == "bulk" && r.FrameCycle == 0 && (string?)r.Payload == "done");
    }

    [Fact]
    public void Bulk_work_without_a_lane_is_refused()
    {
        var w = new AcceleratorWork { Id = "w", Name = "w", Run = (_, _) => null };
        Assert.Throws<ArgumentException>(() => new CycleScheduler(new CycleOptions(), Array.Empty<AnalysisJob>(), bulkWork: new[] { w }));
    }

    [Fact]
    public void The_dc_pair_screen_hands_its_worst_pairs_to_the_ac_verification_job()
    {
        GridModel m = Case30Tight();
        var backlog = new PairVerificationBacklog(capacity: 5);
        AcceleratorWork screen = AcceleratorJobLibrary.PairScreen(() => new CpuPairScreenBackend(), backlog);
        using var lane = new AcceleratorLane();
        SimFrame f = Frame(m, 7);
        lane.Post(screen, Ctx(f, 3));
        Assert.True(lane.WaitIdle(TimeSpan.FromSeconds(60)));
        AcceleratorResult r = Assert.Single(lane.Drain());
        Assert.Equal(JobOutcome.Completed, r.Outcome);
        var dc = (PairScreenResult)r.Payload!;
        Assert.True(dc.Flagged > 5);
        Assert.Equal(5, backlog.Pending);                 // the five worst, not all of them
        Assert.Equal(3, backlog.ScreenCycle);

        AnalysisJob verify = AcceleratorJobLibrary.PairVerify(backlog);
        var verdicts = (IReadOnlyList<PairVerdict>)verify.Run(Ctx(f, 4), CancellationToken.None)!;
        Assert.Equal(5, verdicts.Count);
        Assert.Equal(0, backlog.Pending);
        // Worst first: pairs that island together (the DC screen cannot judge them) lead, then flagged pairs by falling DC
        // loading; and these five are exactly the top five of that order.
        static double Key(PairStatus st, double load) => st == PairStatus.Islanded ? double.PositiveInfinity : load;
        var expected = dc.Findings.OrderByDescending(x => Key(x.Status, x.WorstLoadingPct)).ThenBy(x => x.First).ThenBy(x => x.Second)
            .Take(5).Select(x => (x.FirstBranch, x.SecondBranch)).ToArray();
        Assert.Equal(expected, verdicts.Select(v => (v.Candidate.FirstBranch, v.Candidate.SecondBranch)).ToArray());
        double[] keys = verdicts.Select(v => Key(v.Candidate.Status, v.Candidate.DcWorstLoadingPct)).ToArray();
        Assert.Equal(keys.OrderByDescending(k => k).ToArray(), keys);
        Assert.All(verdicts, v =>
        {
            Assert.False(string.IsNullOrEmpty(v.Ac.Outage));
            Assert.Equal(7, v.Ac.FrameTick);
        });
        Assert.Equal(5, backlog.DrainVerdicts().Count);

        // An older screen never replaces a newer one.
        backlog.Offer(m, 2, dc);
        Assert.Equal(0, backlog.Pending);
    }
}
