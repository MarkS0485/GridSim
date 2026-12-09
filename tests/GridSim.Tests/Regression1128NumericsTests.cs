using System.Numerics;
using GridSim.Core.Numerics;
using GridSim.Core.PowerFlow;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Defect sweep 2026-11-28, numerical primitives at the edges of the double range (CBH-001 to CBH-006, CBH-021): finite,
/// well-conditioned inputs whose intermediate squares or products overflow or underflow, and the CSR-aliasing ordering
/// cache. Ordinary-range arithmetic is unchanged (pinned elsewhere); these pin the guarded branches.
/// </summary>
public sealed class Regression1128NumericsTests
{
    private static CsrMatrix One()
    {
        var b = new CsrMatrix.Builder(1);
        b.Add(0, 0, 1.0);
        return b.Build();
    }

    [Fact]
    public void CBH001_the_true_residual_check_does_not_accept_an_unsolved_system_when_the_norms_under_or_overflow()
    {
        CsrMatrix a = One();
        Assert.Null(TrueResidual.Verified(a, [1e-200], [0.0], 1e-12));               // residual 1, both squares underflow
        Assert.Null(TrueResidual.Verified(a, [0.0], [1e-200], 1e-12));               // b = 0 but A x is not zero
        Assert.Null(TrueResidual.Verified(a, [1e160], [1e160 * (1 + 1e-10)], 1e-12)); // relative residual 1e-10, ||b||^2 overflows
        Assert.Null(TrueResidual.Verified(a, [1.0], [0.0], 1e-12));                  // control
        // Solved systems at the same extreme scales are still accepted.
        Assert.NotNull(TrueResidual.Verified(a, [1e-200], [1e-200], 1e-12));
        Assert.NotNull(TrueResidual.Verified(a, [1e160], [1e160], 1e-12));
        Assert.NotNull(TrueResidual.Verified(a, [0.0], [0.0], 1e-12));
        Assert.NotNull(TrueResidual.Verified(a, [1e160], [1e160 * (1 + 1e-14)], 1e-12));
    }

    [Theory]
    [InlineData(1e154)]
    [InlineData(1e155)]
    [InlineData(1e200)]
    public void CBH002_qr_solves_a_huge_but_well_conditioned_least_squares_problem(double s)
    {
        double[] x = HouseholderQr.SolveLeastSquares(new double[,] { { s }, { s } }, [s, s]);
        Assert.Equal(1.0, x[0], 14);
    }

    [Fact]
    public void CBH002_qr_ordinary_scales_keep_their_bits()
    {
        foreach (double s in new[] { 1.0, 1e-200, 1e77, 1e153 })
            Assert.Equal(0x3FF0000000000000L, BitConverter.DoubleToInt64Bits(HouseholderQr.SolveLeastSquares(new double[,] { { s }, { s } }, [s, s])[0]));
    }

    [Theory]
    [InlineData(1e-4)]
    [InlineData(1e-6)]
    [InlineData(1e-8)]
    [InlineData(1e-10)]
    public void CBH003_complex_tanh_near_its_pole_matches_the_cancellation_free_identity(double a)
    {
        double b = Math.PI / 2;
        Complex t = DetMath.Tanh(new Complex(a, b));
        double sa = DetMath.Sinh(a), ca = DetMath.Cosh(a), sb = DetMath.Sin(b), cb = DetMath.Cos(b);
        double d = sa * sa + cb * cb;
        double re = sa * ca / d, im = sb * cb / d;
        Assert.True(double.IsFinite(t.Real) && double.IsFinite(t.Imaginary), $"tanh = {t}");
        Assert.True(Math.Abs(t.Real - re) <= 1e-13 * Math.Abs(re), FormattableString.Invariant($"real {t.Real:R} vs {re:R}"));
        Assert.True(Math.Abs(t.Imaginary - im) <= 1e-13 * Math.Abs(im), FormattableString.Invariant($"imag {t.Imaginary:R} vs {im:R}"));
    }

    [Theory]
    [InlineData(1e-170)]
    [InlineData(1e-200)]
    [InlineData(1e-300)]
    public void CBH004_jacobi_rotates_a_tiny_symmetric_matrix_instead_of_declaring_it_diagonal(double s)
    {
        double[] ev = SymmetricEigen.Eigenvalues(new double[,] { { 2 * s, s }, { s, 2 * s } });
        Assert.Equal(1.0, ev[0] / s, 12);
        Assert.Equal(3.0, ev[1] / s, 12);
        (double[] values, double[,] vectors) = SymmetricEigen.EigenDecomposition(new double[,] { { 2 * s, s }, { s, 2 * s } });
        Assert.Equal(1.0, values[0] / s, 12);
        Assert.Equal(Math.Sqrt(0.5), Math.Abs(vectors[0, 0]), 12);
    }

    [Fact]
    public void CBH005_mutating_a_matrix_structure_in_place_does_not_keep_the_old_ordering()
    {
        static CsrMatrix Make(int mask)
        {
            var b = new CsrMatrix.Builder(3);
            for (int i = 0; i < 3; i++)
            {
                b.Add(i, i, 4.0);
                b.Add(i, (i + 1 + ((mask >> i) & 1)) % 3, 0.1 * (i + 1));
            }
            return b.Build();
        }
        CsrMatrix a = Make(0), replacement = Make(4);
        double[] rhs = [0.1, 0.2, 0.3];
        var cached = new CpuSparseLuSolver();
        cached.Solve(a, rhs);
        Array.Copy(replacement.ColIdx, a.ColIdx, a.ColIdx.Length);
        Array.Copy(replacement.Val, a.Val, a.Val.Length);
        Array.Copy(replacement.DiagPtr, a.DiagPtr, a.DiagPtr.Length);
        double[] history = cached.Solve(a, rhs)!;
        double[] fresh = new CpuSparseLuSolver().Solve(a, rhs)!;
        for (int i = 0; i < 3; i++) Assert.Equal(BitConverter.DoubleToInt64Bits(fresh[i]), BitConverter.DoubleToInt64Bits(history[i]));
    }

    [Theory]
    [InlineData(1e-155)]
    [InlineData(1e-160)]
    [InlineData(1e-170)]
    [InlineData(1e155)]
    [InlineData(1e200)]
    public void CBH006_complex_2x2_inverse_and_eigenvalues_of_a_scaled_identity(double s)
    {
        Complex2x2 m = Complex2x2.Diagonal(new Complex(s, 0));
        Complex2x2? inv = m.Inverse();
        Assert.NotNull(inv);
        Assert.Equal(1.0, inv!.Value.M11.Real * s, 14);
        Assert.Equal(0.0, inv.Value.M11.Imaginary);
        Assert.Equal(0.0, inv.Value.M12.Real);
        (Complex l1, Complex l2) = m.Eigenvalues();
        Assert.Equal(1.0, l1.Real / s, 14);
        Assert.Equal(1.0, l2.Real / s, 14);
        // A general matrix at the same scale: [[1, 2], [3, 4]] s, inverse [[-2, 1], [1.5, -0.5]] / s, eigenvalues (5 +- sqrt 33) s / 2.
        var g = new Complex2x2(new Complex(s, 0), new Complex(2 * s, 0), new Complex(3 * s, 0), new Complex(4 * s, 0));
        Complex2x2 gi = g.Inverse()!.Value;
        Assert.Equal(-2.0, gi.M11.Real * s, 13);
        Assert.Equal(1.5, gi.M21.Real * s, 13);
        (Complex g1, Complex g2) = g.Eigenvalues();
        Assert.Equal((5 + Math.Sqrt(33)) / 2, g1.Real / s, 13);
        Assert.Equal((5 - Math.Sqrt(33)) / 2, g2.Real / s, 13);
    }

    [Fact]
    public void CBH006_ordinary_scale_complex_2x2_keeps_its_bits()
    {
        var g = new Complex2x2(new Complex(1, 0.5), new Complex(2, -1), new Complex(3, 0.25), new Complex(4, 2));
        Complex det = g.M11 * g.M22 - g.M12 * g.M21;
        Complex inv = Complex.One / det;
        Complex2x2 gi = g.Inverse()!.Value;
        Assert.Equal(BitConverter.DoubleToInt64Bits((g.M22 * inv).Real), BitConverter.DoubleToInt64Bits(gi.M11.Real));
        Assert.Equal(BitConverter.DoubleToInt64Bits((-g.M12 * inv).Imaginary), BitConverter.DoubleToInt64Bits(gi.M12.Imaginary));
    }

    [Theory]
    [InlineData(1e-160)]
    [InlineData(1e-170)]
    [InlineData(1e-200)]
    [InlineData(1e160)]
    [InlineData(1e200)]
    public void CBH021_general_eigen_keeps_a_rotation_pair_at_extreme_scale(double s)
    {
        Complex[] ev = GeneralEigen.Eigenvalues(new double[,] { { 0, -s }, { s, 0 } });
        Assert.Equal(2, ev.Length);
        foreach (Complex e in ev)
        {
            Assert.Equal(0.0, e.Real / s, 14);
            Assert.Equal(1.0, Math.Abs(e.Imaginary) / s, 14);
        }
        Assert.Equal(-Math.Sign(ev[0].Imaginary), Math.Sign(ev[1].Imaginary));   // a conjugate pair (the product would underflow)
    }
}
