using GridSim.Core.Analysis;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.Model;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// experiment/accel-tier: the N-1-1 pair screen with the operator's corrective redispatch between the outages. The first
/// state follows the AC N-1-1 screen's construction (remove, plan the minimum-MW redispatch, carry the dispatch back);
/// the second outage then uses the LODF of the network without the first branch, L' = (L[:,m] + L[:,k] L[k,m]) / d.
/// That formula is checked here against a fresh DC factorisation of each corrected network.
/// </summary>
public class AccelCorrectiveN11Tests
{
    private static GridModel Case30Tight()
    {
        GridModel m = S10TestSupport.LoadMatpower("lib/case30.m").Model;
        return m.CopyWith(branches: m.Branches.Select(b => b with { RateAMva = b.RateAMva * 0.6 }).ToList());
    }

    [Fact]
    public void Corrective_N11_matches_a_fresh_dc_solve_of_each_corrected_network_on_case30()
    {
        GridModel model = Case30Tight();
        PairScreenProblem p = PairScreenProblem.Build(model, PairScreenMode.NMinus1Minus1, firstState: PairScreenProblem.CorrectiveFirstState(model));
        PairScreenProblem plain = PairScreenProblem.Build(model, PairScreenMode.NMinus1Minus1);
        int kc = p.CandidateCount;
        var chunk = new PairScreenChunk(kc, kc);
        using (var be = new CpuPairScreenBackend()) { be.Bind(p); be.RunChunk(0, kc, chunk); }

        int redispatched = 0, checkedPairs = 0;
        for (int i = 0; i < kc; i++)
        {
            if (p.CandidateIslands[i] != 0) continue;
            int k = p.Candidates[i];
            bool moved = false;
            for (int l = 0; l < p.BranchCount && !moved; l++)
                moved = Math.Abs(p.FirstFlow![(long)i * p.BranchCount + l] - plain.FirstFlow![(long)i * p.BranchCount + l]) > 1e-6;
            if (!moved) continue;
            redispatched++;

            // Independent route: the corrected network with k switched out, freshly factorised, screened for each m.
            GridModel postFirst = model.CopyWith(branches: model.Branches.Where((_, x) => x != k).ToList());
            GridModel corrected = model.CopyWith(generators: ContingencyAnalysis.PlanCorrectiveRedispatch(postFirst).Model.Generators);
            var br = corrected.Branches.ToList();
            br[k] = br[k] with { InService = false };
            GridModel withKOut = corrected.CopyWith(branches: br);
            DistributionFactors df = DistributionFactors.Build(withKOut);
            for (int j = 0; j < kc; j++)
            {
                int s = i * kc + j;
                if (chunk.Status[s] is not ((byte)PairStatus.Secure or (byte)PairStatus.Flagged)) continue;
                int m = p.Candidates[j];
                if (df.OutageIslands(m)) continue;
                DcContingencyRow row = DcContingencyScreen.Screen(withKOut, PostFaultRating.RateA, new[] { m }).Rows[0];
                Assert.Equal(row.WorstLoadingPct, chunk.WorstLoadingPct[s], 6);
                Assert.Equal(row.ViolationCount, chunk.Violations[s]);
                checkedPairs++;
            }
        }
        Assert.True(redispatched > 0, "at 60 % ratings some first outages must leave an overload the redispatch acts on");
        Assert.True(checkedPairs > 20, $"only {checkedPairs} redispatched pairs checked");
    }

    [Fact]
    public void The_parallel_first_state_build_is_bit_for_bit_repeatable()
    {
        GridModel model = Case30Tight();
        PairScreenProblem a = PairScreenProblem.Build(model, PairScreenMode.NMinus1Minus1, firstState: PairScreenProblem.CorrectiveFirstState(model));
        PairScreenProblem b = PairScreenProblem.Build(model, PairScreenMode.NMinus1Minus1, firstState: PairScreenProblem.CorrectiveFirstState(model));
        Assert.Equal(a.FirstFlow!.Select(BitConverter.DoubleToInt64Bits), b.FirstFlow!.Select(BitConverter.DoubleToInt64Bits));
    }
}
