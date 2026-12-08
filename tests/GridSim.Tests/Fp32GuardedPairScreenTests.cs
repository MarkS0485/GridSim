using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace GridSim.Tests;

/// <summary>
/// Tier C: the FP32 guarded pair screen must produce exactly the FP64 screen's verdicts. Every pair status and every finding
/// (count, worst branch, worst loading, bit for bit) is compared with <see cref="CpuPairScreenBackend"/>, and the fraction of
/// pairs that needed FP64 confirmation is reported.
/// </summary>
public class Fp32GuardedPairScreenTests
{
    private readonly ITestOutputHelper _out;
    public Fp32GuardedPairScreenTests(ITestOutputHelper output) => _out = output;

    private static GridModel Case(string rel, double ratingScale)
    {
        GridModel m = S10TestSupport.LoadMatpower(rel).Model;
        var br = m.Branches.Select(b => b with { RateAMva = b.RateAMva * ratingScale, RateBMva = b.RateBMva * ratingScale, RateCMva = b.RateCMva * ratingScale }).ToList();
        return m.CopyWith(branches: br);
    }

    private (double fraction, long flagged) AssertIdentical(string label, PairScreenProblem p, int chunkRows = 16)
    {
        PairScreenResult exact = PairOutageScreen.Run(p, new CpuPairScreenBackend(), chunkRows);
        using var be = new Fp32GuardedPairScreenBackend();
        PairScreenResult tierC = PairOutageScreen.Run(p, be, chunkRows);

        Assert.Equal(exact.PairsScreened, tierC.PairsScreened);
        Assert.Equal(exact.Secure, tierC.Secure);
        Assert.Equal(exact.Flagged, tierC.Flagged);
        Assert.Equal(exact.Islanded, tierC.Islanded);
        Assert.Equal(exact.MemberIslanded, tierC.MemberIslanded);
        Assert.Equal(exact.Findings.Count, tierC.Findings.Count);
        for (int i = 0; i < exact.Findings.Count; i++)
        {
            PairFinding a = exact.Findings[i], b = tierC.Findings[i];
            Assert.Equal(a.First, b.First); Assert.Equal(a.Second, b.Second);
            Assert.Equal(a.Status, b.Status); Assert.Equal(a.Violations, b.Violations);
            Assert.Equal(a.WorstBranch, b.WorstBranch);
            Assert.Equal(BitConverter.DoubleToInt64Bits(a.WorstLoadingPct), BitConverter.DoubleToInt64Bits(b.WorstLoadingPct));
        }
        _out.WriteLine($"{label} {p.Mode}: {tierC.PairsScreened:N0} pairs, {exact.Flagged:N0} flagged, float-screened {be.ResolvedInFloat + be.ConfirmedInFp64:N0}, " +
                       $"settled in FP32 {be.ResolvedInFloat:N0}, FP64-confirmed {be.ConfirmedInFp64:N0} ({be.Fp64ConfirmationFraction:P2}), structural {be.Structural:N0}");
        return (be.Fp64ConfirmationFraction, exact.Flagged);
    }

    [Theory]
    [InlineData(PairScreenMode.NMinus2)]
    [InlineData(PairScreenMode.NMinus1Minus1)]
    public void Verdicts_equal_the_fp64_screen_on_case30(PairScreenMode mode)
    {
        // At 0.6x every applicable, non-structural pair is flagged, and a flagged pair can never be settled in float (that would
        // change its verdict), so the FP64 fraction here is necessarily 100 %: this case checks verdict identity only.
        var (_, flagged) = AssertIdentical("case30", PairScreenProblem.Build(Case("lib/case30.m", 0.6), mode));
        Assert.True(flagged > 0, "the scaled ratings should leave some pairs flagged");
    }

    [Theory]
    [InlineData(PairScreenMode.NMinus2)]
    [InlineData(PairScreenMode.NMinus1Minus1)]
    public void The_float_pass_settles_secure_pairs_on_case30_at_full_rating(PairScreenMode mode)
    {
        // At the case's own ratings most pairs are secure with margin, so the float pass must settle some of them.
        var (fraction, _) = AssertIdentical("case30(1.0x)", PairScreenProblem.Build(Case("lib/case30.m", 1.0), mode));
        Assert.True(fraction < 1.0, "the float pass must settle some secure pairs");
    }

    [Fact]
    public void Verdicts_equal_the_fp64_screen_on_case118()
        => AssertIdentical("case118", PairScreenProblem.Build(Case("lib/case118.m", 0.7), PairScreenMode.NMinus2));

    [Fact]
    public void Verdicts_equal_the_fp64_screen_on_case300()
        => AssertIdentical("case300", PairScreenProblem.Build(Case("lib/case300.m", 0.7), PairScreenMode.NMinus2));

    [Fact]
    public void Verdicts_equal_the_fp64_screen_on_case1354pegase_at_rating_scale_1_5()
    {
        GridModel m = Case("pegase/case1354pegase.m", 1.5);
        // A deterministic candidate subset keeps the pair grid small enough for a laptop: every 8th in-service branch.
        var cand = Enumerable.Range(0, m.Branches.Count).Where(i => m.Branches[i].InService && i % 8 == 0).ToList();
        AssertIdentical("case1354pegase(1.5x, every 8th branch)", PairScreenProblem.Build(m, PairScreenMode.NMinus2, candidates: cand), 8);
    }

    [Fact]
    public void A_problem_with_non_float_safe_inputs_is_settled_entirely_in_fp64()
    {
        PairScreenProblem good = PairScreenProblem.Build(Case("lib/case30.m", 0.6), PairScreenMode.NMinus2);
        // Scale the base flows beyond the float-safe range: every pair must fall to FP64 and still agree.
        var big = new PairScreenProblem
        {
            Mode = good.Mode, BranchCount = good.BranchCount, Candidates = good.Candidates, Lodf = good.Lodf,
            CandidateIslands = good.CandidateIslands, BaseFlow = good.BaseFlow.Select(v => v * 1e20).ToArray(),
            Limit = good.Limit.Select(v => v * 1e20).ToArray(),
        };
        var (fraction, _) = AssertIdentical("case30 x1e20", big);
        Assert.Equal(1.0, fraction);
    }

    [Fact]
    public void The_float_bound_constants_are_the_stated_ones()
    {
        double u = Math.Pow(2, -24);
        Assert.Equal(Fp32GuardedPairScreenBackend.UnitRoundoff32, u);
        Assert.Equal(32 * u / (1 - 32 * u), Fp32GuardedPairScreenBackend.Gamma32);
        Assert.True(Fp32GuardedPairScreenBackend.Gamma32 > 1000 * PairScreenMath.Gamma);
    }
}
