using GridSim.Core.Abstractions;
using GridSim.Core.Analysis.Contingency;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>Precision tiers: the contract (technical chapter 48). Existing CPU solvers read as Tier A without any change to
/// their output; an undeclared external type reads as Tier B; a declaration wins.</summary>
public class PrecisionTierContractTests
{
    private sealed class ExternalSolver : IBatchedLinearSolver
    {
        public string Name => "external";
        public bool[] SolveBatch(int count, int n, double[] aFlat, double[] bFlat) => new bool[count];
    }

    private sealed class DeclaredC : IPrecisionTiered
    {
        public PrecisionTier Tier => PrecisionTier.C;
    }

    [Fact]
    public void Canonical_cpu_implementations_are_tier_A()
    {
        Assert.Equal(PrecisionTier.A, PrecisionTiers.Of(new CpuBatchedLuSolver()));
        Assert.Equal(PrecisionTier.A, PrecisionTiers.Of(new DenseLuSolver()));
        using var be = new CpuPairScreenBackend();
        Assert.Equal(PrecisionTier.A, PrecisionTiers.Of(be));
    }

    [Fact]
    public void Reduced_precision_references_declare_their_tier()
    {
        Assert.Equal(PrecisionTier.B, PrecisionTiers.Of(new MixedPrecisionBatchedLuSolver()));
        using var be = new Fp32GuardedPairScreenBackend();
        Assert.Equal(PrecisionTier.C, PrecisionTiers.Of(be));
    }

    [Fact]
    public void An_undeclared_external_type_is_not_assumed_canonical_and_a_declaration_wins()
    {
        Assert.Equal(PrecisionTier.B, PrecisionTiers.Of(new ExternalSolver()));
        Assert.Equal(PrecisionTier.C, PrecisionTiers.Of(new DeclaredC()));
    }

    [Fact]
    public void Only_tier_A_may_enter_evidence()
    {
        Assert.True(PrecisionTiers.MayEnterEvidence(PrecisionTier.A));
        foreach (var t in new[] { PrecisionTier.B, PrecisionTier.C, PrecisionTier.D })
            Assert.False(PrecisionTiers.MayEnterEvidence(t));
        foreach (PrecisionTier t in Enum.GetValues<PrecisionTier>())
            Assert.StartsWith("tier " + t, PrecisionTiers.Describe(t));
    }

    [Fact]
    public void The_pair_screen_result_records_the_backend_tier_and_defaults_to_A()
    {
        var m = S10TestSupport.LoadMatpower("lib/case30.m").Model;
        var p = PairScreenProblem.Build(m, PairScreenMode.NMinus2);
        Assert.Equal(PrecisionTier.A, PairOutageScreen.Run(p).Tier);
        using var be = new Fp32GuardedPairScreenBackend();
        Assert.Equal(PrecisionTier.C, PairOutageScreen.Run(p, be).Tier);
    }
}
