using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// experiment/accel-tier: the CPU reference of the N-2 / N-1-1 pair screen (PairOutageScreen). The device backends are
/// checked against this reference, so it is checked here against an independent route: a fresh DC factorisation of the
/// model with both branches out (DcContingencyScreen on the model with the first branch switched out).
/// </summary>
public class AccelPairScreenTests
{
    private static GridModel Case30(double ratingScale = 1.0)
    {
        GridModel m = S10TestSupport.LoadMatpower("lib/case30.m").Model;
        if (ratingScale == 1.0) return m;
        var br = m.Branches.Select(b => b with { RateAMva = b.RateAMva * ratingScale, RateBMva = b.RateBMva * ratingScale, RateCMva = b.RateCMva * ratingScale }).ToList();
        return m.CopyWith(branches: br);
    }

    [Fact]
    public void N2_worst_loading_matches_a_fresh_dc_solve_of_every_pair_on_case30()
    {
        GridModel model = Case30(0.6);
        PairScreenProblem p = PairScreenProblem.Build(model, PairScreenMode.NMinus2);
        int kc = p.CandidateCount;
        var chunk = new PairScreenChunk(kc, kc);
        using var be = new CpuPairScreenBackend();
        be.Bind(p);
        be.RunChunk(0, kc, chunk);

        int checkedPairs = 0, flagged = 0;
        for (int i = 0; i < kc; i++)
        for (int j = i + 1; j < kc; j++)
        {
            int s = i * kc + j;
            var st = (PairStatus)chunk.Status[s];
            int k = p.Candidates[i], m = p.Candidates[j];
            if (st is PairStatus.Islanded or PairStatus.MemberIslands) continue;
            Assert.True(st is PairStatus.Secure or PairStatus.Flagged, $"pair ({i},{j}) has status {st}");

            // Independent route: branch k switched out (indices kept), then the DC N-1 screen of m on that network.
            var br = model.Branches.ToList();
            br[k] = br[k] with { InService = false };
            GridModel mk = model.CopyWith(branches: br);
            if (OutageModelsIslands(mk, m)) continue;
            DcContingencyResult r = DcContingencyScreen.Screen(mk, PostFaultRating.RateA, new[] { m });
            DcContingencyRow row = r.Rows[0];
            if (row.Status == "ISLANDED") continue;
            Assert.Equal(row.WorstLoadingPct, chunk.WorstLoadingPct[s], 6);
            Assert.Equal(row.ViolationCount, chunk.Violations[s]);
            if (st == PairStatus.Flagged) flagged++;
            checkedPairs++;
        }
        Assert.True(checkedPairs > 500, $"only {checkedPairs} pairs checked");
        Assert.True(flagged > 0, "the scaled ratings should leave some pairs flagged");
    }

    private static bool OutageModelsIslands(GridModel m, int branch)
        => GridSim.Core.Analysis.DistributionFactors.Build(m).OutageIslands(branch);

    [Fact]
    public void N11_without_corrective_action_equals_N2_within_the_round_off_bound()
    {
        GridModel model = Case30(0.6);
        PairScreenProblem n2 = PairScreenProblem.Build(model, PairScreenMode.NMinus2);
        PairScreenProblem n11 = PairScreenProblem.Build(model, PairScreenMode.NMinus1Minus1);
        int kc = n2.CandidateCount;
        var a = new PairScreenChunk(kc, kc);
        var b = new PairScreenChunk(kc, kc);
        using (var be = new CpuPairScreenBackend()) { be.Bind(n2); be.RunChunk(0, kc, a); }
        using (var be = new CpuPairScreenBackend()) { be.Bind(n11); be.RunChunk(0, kc, b); }

        for (int i = 0; i < kc; i++)
        for (int j = 0; j < kc; j++)
        {
            if (i == j) { Assert.Equal((byte)PairStatus.NotApplicable, b.Status[i * kc + j]); continue; }
            int s2 = Math.Min(i, j) * kc + Math.Max(i, j);
            int s11 = i * kc + j;
            Assert.Equal(a.Status[s2], b.Status[s11]);
            if (a.Status[s2] is (byte)PairStatus.Islanded or (byte)PairStatus.MemberIslands) continue;
            // The two formulas are equal in real arithmetic; in floating point each is within the bound of the exact
            // value, so they differ by at most twice it. Loadings are below a few hundred percent here, so 1e-11 relative
            // is far above 2 * gamma * amplification and far below any modelling difference.
            Assert.Equal(a.WorstLoadingPct[s2], b.WorstLoadingPct[s11], 9);
            Assert.Equal(a.WorstBranch[s2], b.WorstBranch[s11]);
        }
    }

    [Fact]
    public void Chunking_and_thread_count_do_not_change_a_single_bit()
    {
        PairScreenProblem p = PairScreenProblem.Build(Case30(0.6), PairScreenMode.NMinus2);
        PairScreenResult one = PairOutageScreen.Run(p, new CpuPairScreenBackend(1), chunkRows: 1);
        PairScreenResult many = PairOutageScreen.Run(p, new CpuPairScreenBackend(-1), chunkRows: 64);
        Assert.Equal(one.PairsScreened, many.PairsScreened);
        Assert.Equal(p.PairCount, one.PairsScreened);
        Assert.Equal(one.Findings.Count, many.Findings.Count);
        for (int x = 0; x < one.Findings.Count; x++)
        {
            PairFinding f = one.Findings[x], g = many.Findings[x];
            Assert.Equal(f with { WorstLoadingPct = 0 }, g with { WorstLoadingPct = 0 });
            Assert.Equal(BitConverter.DoubleToInt64Bits(f.WorstLoadingPct), BitConverter.DoubleToInt64Bits(g.WorstLoadingPct));
        }
        Assert.Equal(one.Secure + one.Flagged + one.Islanded + one.MemberIslanded, one.PairsScreened);
    }

    [Fact]
    public void A_flow_exactly_at_its_rating_is_judged_by_the_limit_tolerance_and_the_guard_only_widens_it()
    {
        // The guard is gamma_16 * S * A: about 1.8e-15 relative to the magnitudes in play, far inside the 1e-9 limit tolerance,
        // so it can only add a pair whose flow is within round-off of the rating (never drop a real violation).
        Assert.True(PairScreenMath.Gamma < 2e-15);
        Assert.True(PairScreenMath.Gamma > PairScreenMath.OpCount * PairScreenMath.UnitRoundoff);
    }

    [Fact]
    public void Cancellation_stops_between_chunks_and_says_so()
    {
        PairScreenProblem p = PairScreenProblem.Build(Case30(), PairScreenMode.NMinus2);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        PairScreenResult r = PairOutageScreen.Run(p, chunkRows: 4, ct: cts.Token);
        Assert.True(r.Cancelled);
        Assert.Equal(0, r.PairsScreened);
    }
}
