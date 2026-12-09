using GridSim.Core.Analysis.Probabilistic;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28, probabilistic studies: unscrambled quasi-Monte Carlo must not sample the Sobol origin (CBH-023); lattice
/// indices stay in the exact integer range (CBH-024); the beta quantile below 2^-80 (CBH-025) and the beta CDF for huge shapes
/// (CBH-026).
/// </summary>
public sealed class Regression1128ProbabilisticTests
{
    private static AdequacyResult Adequacy(AdequacyUnit[] units, double load, ProbabilisticMethod m, int n) =>
        GenerationAdequacy.Run(new AdequacyRequest(units, [load], m, n, null, 1));

    [Fact]
    public void CBH023_an_always_available_unit_never_loses_load_under_unscrambled_qmc()
    {
        AdequacyUnit[] perfect = [AdequacyUnit.TwoState("perfect", 100, 1)];
        foreach (int n in new[] { 1, 16, 1024 })
        {
            AdequacyResult q = Adequacy(perfect, 50, ProbabilisticMethod.QuasiMonteCarlo, n);
            Assert.Equal(ProbabilisticStatus.Complete, q.Status);
            Assert.Equal(0.0, q.Lole);
            Assert.Equal(0.0, q.Eens);
        }
    }

    [Fact]
    public void CBH023_unscrambled_qmc_does_not_put_every_unit_on_outage_in_its_first_sample()
    {
        // Five 100 MW units at availability 0.99 against 50 MW: load is lost only when all five are out, probability 1e-10.
        // With the origin as a sample, every unit was out in sample 0 and LOLE was exactly 1/N (a 1e7-fold overestimate at N=1024).
        AdequacyUnit[] units = Enumerable.Range(0, 5).Select(i => AdequacyUnit.TwoState("u" + i, 100, 0.99)).ToArray();
        double exact = Adequacy(units, 50, ProbabilisticMethod.Convolution, 1).Lole;
        Assert.True(Math.Abs(exact - 1e-10) < 1e-20, $"convolution {exact:R}");
        foreach (int n in new[] { 16, 64, 1024 })
        {
            double q = Adequacy(units, 50, ProbabilisticMethod.QuasiMonteCarlo, n).Lole;
            Assert.True(q < 1.0 / n, FormattableString.Invariant($"N={n}: QMC LOLE {q:R}, exact {exact:R}"));
        }
        // One unit at availability 0.99: exact 0.01; the sampled estimate is within the point set's resolution 1/N.
        AdequacyUnit[] one = [AdequacyUnit.TwoState("u", 100, 0.99)];
        foreach (int n in new[] { 64, 1024 })
        {
            double q = Adequacy(one, 50, ProbabilisticMethod.QuasiMonteCarlo, n).Lole;
            Assert.True(Math.Abs(q - 0.01) <= 1.0 / n, FormattableString.Invariant($"N={n}: QMC LOLE {q:R}"));
        }
    }

    [Fact]
    public void CBH023_the_unscrambled_source_starts_at_sobol_point_one()
    {
        var src = new UniformSource(ProbabilisticMethod.QuasiMonteCarlo, 3, 1, "x");
        var sobol = new GridSim.Core.Stochastic.SobolSequence(3);
        for (int i = 0; i < 64; i++)
            for (int d = 0; d < 3; d++)
                Assert.Equal(BitConverter.DoubleToInt64Bits(sobol.Coordinate((ulong)i + 1, d)), BitConverter.DoubleToInt64Bits(src.U(i, d)));
        for (int d = 0; d < 3; d++) Assert.True(src.U(0, d) > 0.0);
    }

    [Fact]
    public void CBH023_a_zero_mass_atom_is_never_a_quantile()
    {
        var perfect = new TwoStateDistribution(100, 1);
        Assert.Equal(100.0, perfect.Quantile(0.0));
        Assert.Equal(100.0, perfect.Quantile(0.5));
        var never = new TwoStateDistribution(100, 0);
        Assert.Equal(0.0, never.Quantile(0.0));
        Assert.Equal(0.0, never.Quantile(0.999));
        var d = new DiscreteDistribution([(1.0, 0.0), (2.0, 0.25), (3.0, 0.0), (4.0, 0.75)]);
        Assert.Equal(2.0, d.Quantile(0.0));
        Assert.Equal(2.0, d.Quantile(0.25));
        Assert.Equal(4.0, d.Quantile(0.2500001));
    }

    [Theory]
    [InlineData(1e-17)]
    [InlineData(1e-19)]
    [InlineData(1e-20)]
    public void CBH024_a_lattice_index_beyond_the_exact_integer_range_is_refused(double step)
    {
        var d = new DiscreteDistribution([(1.0, 1.0)]);
        var ex = Assert.ThrowsAny<InvalidOperationException>(() => LatticePmf.OfTerm(d, 1, step));
        Assert.True(GridSim.Core.Diagnostics.DomainRefusal.IsMarked(ex));
    }

    [Fact]
    public void CBH024_the_outage_table_refuses_an_index_that_would_overflow_and_keeps_representable_lattices()
    {
        var d8 = new DiscreteDistribution([(8.0, 1.0)]);
        var ex = Assert.ThrowsAny<InvalidOperationException>(() => CapacityOutageTable.Build([d8, d8], 1e-18));
        Assert.True(GridSim.Core.Diagnostics.DomainRefusal.IsMarked(ex));
        LatticePmf ok = LatticePmf.OfTerm(new DiscreteDistribution([(1.0, 1.0)]), 1, 1e-3);
        Assert.Equal(1000L, ok.FirstIndex);
        Assert.Equal(2.0, ok.Convolve(ok).Mean, 12);
        // The largest index that still converts exactly: 2^53 cells of 1 is accepted.
        LatticePmf edge = LatticePmf.OfTerm(new DiscreteDistribution([(9007199254740992.0, 1.0)]), 1, 1.0);
        Assert.Equal(9007199254740992L, edge.FirstIndex);
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.001)]
    public void CBH025_beta_quantile_resolves_lower_tails_below_two_to_the_minus_eighty(double a)
    {
        var bd = new BetaDistribution(a, 1);
        double q = bd.Quantile(0.5), exact = Math.Pow(0.5, 1 / a);
        // The CDF itself carries about 1e-15 relative error in ln F, which the inverse of F(x) = x^a multiplies by 1/a.
        Assert.True(Math.Abs(q - exact) <= 1e-14 / a * exact, FormattableString.Invariant($"Beta({a},1).Q(0.5) = {q:R}, exact {exact:R}"));
        Assert.True(Math.Abs(bd.Cdf(q) - 0.5) <= 1e-9, FormattableString.Invariant($"Cdf(q) = {bd.Cdf(q):R}"));
    }

    [Fact]
    public void CBH025_ordinary_beta_quantiles_keep_their_bits()
    {
        // The fixed 80-step bisection is unchanged whenever its bracket leaves zero; this is its arithmetic, verbatim.
        static double Bisect80(BetaDistribution b, double p)
        {
            double lo = 0.0, hi = 1.0;
            for (int i = 0; i < 80; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (SpecialFunctions.RegularisedIncompleteBeta(b.A, b.B, mid) < p) lo = mid; else hi = mid;
            }
            return b.Lo + (b.Hi - b.Lo) * 0.5 * (lo + hi);
        }
        foreach ((double a, double b) in new[] { (0.1, 1.0), (1.0, 1.0), (2.0, 5.0), (10.0, 3.0), (0.5, 0.5) })
            foreach (double p in new[] { 0.01, 0.25, 0.5, 0.9 })
            {
                var bd = new BetaDistribution(a, b);
                Assert.Equal(BitConverter.DoubleToInt64Bits(Bisect80(bd, p)), BitConverter.DoubleToInt64Bits(bd.Quantile(p)));
            }
    }

    [Theory]
    [InlineData(1e8)]
    [InlineData(1e9)]
    [InlineData(1e12)]
    public void CBH026_beta_cdf_refuses_shapes_its_continued_fraction_does_not_converge_for(double a)
    {
        var bd = new BetaDistribution(a, a);
        var ex = Assert.ThrowsAny<InvalidOperationException>(() => bd.Cdf(0.5));
        Assert.True(GridSim.Core.Diagnostics.DomainRefusal.IsMarked(ex));
    }

    [Fact]
    public void CBH026_beta_cdf_ordinary_shapes_converge_as_before()
    {
        Assert.True(Math.Abs(new BetaDistribution(1e4, 1e4).Cdf(0.5) - 0.5) < 1e-11);
        Assert.True(Math.Abs(new BetaDistribution(3, 3).Cdf(0.5) - 0.5) < 1e-14);
    }
}
