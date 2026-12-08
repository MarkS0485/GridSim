using System;
using System.Collections.Generic;
using GridSim.Core.Dynamics.Distributed;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// N042 (the classical twin of R106 / ruling Q15): the CLASSICAL critical clearing time is searched on the
/// integration-step grid and reported as the longest whole-step clearing time that keeps synchronism. These tests
/// pin that contract:
///   - every reported CCT is an exact whole number of 2 ms steps (StableSteps * step, bit for bit);
///   - the bracket is at step resolution: clearing at the CCT holds synchronism in a direct study built exactly
///     as the CLI's `stability --clear` builds it, and clearing one step later loses it;
///   - the exact WSCC-9 values with the CLI's Anderson-Fouad X'd at every bus, against a fine (1 microsecond)
///     continuous bisection of the same data (the continuous boundary lies within the one-step bracket);
///   - the search fails loud on a meaningless step, window or iteration cap.
/// </summary>
public class ClassicalCctStepQuantisedTests
{
    private const double Step = ClassicalInit.CctDefaultStepSeconds;   // 2 ms
    private const double Onset = ClassicalInit.CctOnsetSeconds;         // 0.1 s

    // WSCC-9 solved, with the CLI's Anderson-Fouad transient reactances per machine.
    private static (GridModel Model, PowerFlowResult Pf, double[] Xdp) Case9()
    {
        // Moved 2026-10 (D2 N017 / R238, Ruling R1: Mark delegated EE calls 2026-10-04; source: Anderson and Fouad 2003,
        // Example 2.6, see IeeeCases.Wscc9NominalFrequencyHz): case9 is now the WSCC system's 60 Hz and the CCT / modal paths
        // take the model's frequency. These tests pin the SEARCH / ASSEMBLY ALGORITHM on the network their numbers were captured
        // on, so they keep that network at its old 50 Hz nominal. Before: IeeeCases.Case9() (then 50 Hz). After: the same model
        // CopyWith(frequencyHz: 50.0); every pinned number below is unchanged. The 60 Hz case9 values are new pins.
        GridModel model = IeeeCases.Case9().CopyWith(frequencyHz: 50.0);
        PowerFlowResult pf = new NewtonRaphsonPowerFlow().Solve(model);
        Assert.True(pf.Converged);
        var xdp = new double[model.Generators.Count];
        for (int i = 0; i < xdp.Length; i++) xdp[i] = IeeeCases.Wscc9TransientReactancePu[model.Generators[i].Bus];
        return (model, pf, xdp);
    }

    // One study exactly as the CLI's classical `stability --clear` builds it: fault window [onset, onset + clear),
    // the same step, run to onset + clear + the post-clear window.
    private static bool StudySurvives(GridModel model, PowerFlowResult pf, double[] xdp, int bus, double clear)
    {
        ClassicalInit.Prepared p = ClassicalInit.FromSolvedCase(model, pf, xdp, bus, holdNonMachines: true);
        var fault = new ClassicalMultiMachine.Fault(Onset, Onset + clear, p.YReducedFaulted!);
        return ClassicalMultiMachine.Simulate(p.H, new double[p.H.Length], p.Pm, p.Eq, p.Delta0, p.YReduced,
            50.0, Step, Onset + clear + ClassicalInit.CctPostClearWindowSeconds, fault).StayedInSynchronism;
    }

    // Exact values (whole steps) per WSCC-9 bus, and the continuous boundary inside each bracket.
    // Moved 2026-12 (#350 / #448; Mark's ruling 2026-11-30: case9 machine data on each machine's rating as MBase, the
    // published Anderson-Fouad values). The old pins (bus1 275, bus2 171, bus3 165, bus4 259, bus6 167, bus7 305, bus8 178,
    // bus9 380) were measured on the data Mark ruled wrong, so they are proven wrong with it. Measured on main 823b684d
    // (W:\Claude\reports\350-tail-decisions-2026-12-05.md A2): bus1 184, bus2 124, bus3 146, bus4 172 (a stable pocket at
    // 179), bus6 136, bus7 176, bus8 126, bus9 218; the same values ClassicalFaultEdgeToleranceTests pins.
    // The old third column was the pre-quantisation continuous bisection ON THE OLD DATA (1.95.089); nothing in the new data
    // corresponds to it. It is replaced by a fresh continuous bisection of the current data: starting from one step below
    // the stable end (it holds: the N048 downward check) and the unstable end (it loses), each checked again here, the
    // clearing time is halved down to a 1 microsecond bracket, and
    // the continuous boundary must lie inside the step bracket [StableSteps, StableSteps + 1] steps (to that microsecond).
    // That is the contract this theory always proved: the reported CCT is the step floor of the continuous boundary.
    [Theory]
    [InlineData(1, 184)]
    [InlineData(2, 124)]
    [InlineData(3, 146)]
    [InlineData(4, 172)]
    [InlineData(6, 136)]
    [InlineData(7, 176)]
    [InlineData(8, 126)]
    [InlineData(9, 218)]
    public void Case9_cct_is_an_exact_whole_number_of_steps(int bus, int steps)
    {
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        CctBracket b = ClassicalInit.CriticalClearingBracket(model, pf, xdp, bus, holdNonMachines: true);
        Assert.False(b.UnstableAtZero);
        Assert.Equal(steps, b.StableSteps);
        Assert.Equal(steps + 1, b.UnstableSteps);
        Assert.True(b.AtStepResolution);
        Assert.Equal(steps * Step, b.StableSeconds);
        Assert.Equal(b.StableSeconds, ClassicalInit.CriticalClearingTimeSeconds(model, pf, xdp, bus, holdNonMachines: true));
        (double lo, double hi) = FineBisection(model, pf, xdp, bus, (steps - 1) * Step, (steps + 1) * Step);
        Assert.True(hi - lo <= FineBracketSeconds);
        // To the bisection's own resolution (the midpoints are rounded doubles, so the boundary is located to +-1 us).
        Assert.InRange(lo - b.StableSeconds, -FineBracketSeconds, Step + FineBracketSeconds);
        Assert.InRange(hi - b.StableSeconds, -FineBracketSeconds, Step + FineBracketSeconds);
        if (bus == 4)
        {
            // Bus 4 is not monotone: clearing after 179 steps holds again above the first loss at 173 (the N048 note).
            Assert.True(b.NonMonotone);
            Assert.Equal(179, b.PocketStableSteps);
            Assert.True(StudySurvives(model, pf, xdp, 4, 179 * Step));
        }
    }

    // The fine continuous bisection's bracket width: 1 microsecond.
    private const double FineBracketSeconds = 1e-6;

    // A continuous bisection of the clearing time between lo (must hold) and hi (must lose), each trial built exactly as
    // the CLI's `stability --clear` builds it, until the bracket is at most FineBracketSeconds wide.
    private static (double Lo, double Hi) FineBisection(GridModel model, PowerFlowResult pf, double[] xdp, int bus, double lo, double hi)
    {
        Assert.True(StudySurvives(model, pf, xdp, bus, lo), $"bus {bus}: the fine bisection's lower start {lo:R} s lost synchronism");
        Assert.False(StudySurvives(model, pf, xdp, bus, hi), $"bus {bus}: the fine bisection's upper start {hi:R} s held synchronism");
        while (hi - lo > FineBracketSeconds)
        {
            double mid = lo + (hi - lo) / 2.0;
            if (StudySurvives(model, pf, xdp, bus, mid)) lo = mid; else hi = mid;
        }
        return (lo, hi);
    }

    [Fact]
    public void Case9_bus7_cct_is_exactly_352_ms()
    {
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        // #449: renamed from Case9_bus7_cct_is_exactly_610_ms (the value before #350; the box re-pinned the literal).
        // 176 * 0.002 is the double nearest 0.352.
        Assert.Equal(0.352, ClassicalInit.CriticalClearingTimeSeconds(model, pf, xdp, 7, holdNonMachines: true));
        // The test-suite form (machines not held) gives the same bracket on WSCC-9 (every unit is a machine).
        Assert.Equal(0.352, ClassicalInit.CriticalClearingTimeSeconds(model, pf, xdp, 7));
    }

    [Fact]
    public void Case9_bus5_loses_synchronism_from_236_steps()
    {
        // #446 (#350): bus 5 used to survive the whole 1 s window (500 steps, UnstableSteps null). On the re-based case9
        // data (Mark's #350 ruling: MBase = rating, the published values) it loses synchronism at step 236, measured on
        // main 823b684d (the old Assert.Null(UnstableSteps) failed with 236), so the old claim was a property of the data
        // ruled wrong. The bracket is one step wide (the search's contract, as at every other bus): the first loss from
        // below is 236 steps and the last clearing time that holds is the step before it (235 steps, 0.47 s). The
        // decision table's name (cct_is_236_steps) would state the first loss as the CCT, so the name says what is measured.
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        CctBracket b = ClassicalInit.CriticalClearingBracket(model, pf, xdp, 5, holdNonMachines: true);
        Assert.False(b.UnstableAtZero);
        Assert.Equal(236, b.UnstableSteps);
        Assert.True(b.AtStepResolution);
        Assert.Equal(235, b.StableSteps);
        Assert.Equal(235 * Step, b.StableSeconds);
        Assert.True(StudySurvives(model, pf, xdp, 5, b.StableSeconds));
        Assert.False(StudySurvives(model, pf, xdp, 5, b.UnstableSeconds!.Value));
    }

    [Fact]
    public void The_cct_survives_in_a_cli_style_study_and_one_step_later_does_not()
    {
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        foreach (int bus in new[] { 1, 2, 3, 4, 6, 7, 8, 9 })
        {
            CctBracket b = ClassicalInit.CriticalClearingBracket(model, pf, xdp, bus, holdNonMachines: true);
            Assert.True(b.AtStepResolution, $"bus {bus}: bracket [{b.StableSteps}, {b.UnstableSteps}] is not one step");
            Assert.True(StudySurvives(model, pf, xdp, bus, b.StableSeconds),
                $"bus {bus}: clearing at the CCT {b.StableSeconds:R} s lost synchronism");
            Assert.False(StudySurvives(model, pf, xdp, bus, b.UnstableSeconds!.Value),
                $"bus {bus}: clearing one step later {b.UnstableSeconds:R} s held synchronism");
        }
    }

    [Fact]
    public void The_search_is_bit_identical_across_repeated_runs()
    {
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        CctBracket first = ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, holdNonMachines: true);
        for (int k = 0; k < 3; k++)
            Assert.Equal(first, ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, holdNonMachines: true));
    }

    [Fact]
    public void A_meaningless_step_window_or_cap_fails_loud()
    {
        (GridModel model, PowerFlowResult pf, double[] xdp) = Case9();
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, stepSeconds: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, stepSeconds: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, maxSeconds: -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, maxSeconds: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, maxSeconds: 0.001));   // under one step
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingBracket(model, pf, xdp, 7, iterations: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClassicalInit.CriticalClearingTimeSeconds(model, pf, xdp, 7, stepSeconds: -0.002));
    }
}
