namespace GridSim.Core.Numerics;

/// <summary>
/// The success check every Krylov solver applies before it hands back a solution: the TRUE residual b - A x, computed
/// with one more product, must meet the relative tolerance. BiCGSTAB's residual is updated by recurrence and drifts away
/// from b - A x in finite precision, worst on the ill-conditioned systems that reach an iterative fallback; deciding on
/// the recursive residual alone could return a step that was never solved to the stated tolerance.
/// </summary>
public static class TrueResidual
{
    /// <summary>
    /// <paramref name="x"/> when ||b - A x|| / ||b|| is below <paramref name="tol"/>, otherwise null (the caller's
    /// failure path: a fallback or a reported failure). A null <paramref name="x"/> passes through as null. A zero right
    /// side is met by any x that makes A x zero to the bit, which the solvers' own early return already covers. Vectors whose
    /// squares under- or overflow are compared after scaling by their largest entry (CBH-001).
    /// </summary>
    public static double[]? Verified(CsrMatrix a, double[] b, double[]? x, double tol)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (x is null) return null;
        var ax = new double[b.Length];
        a.Multiply(x, ax);
        double num = 0.0, den = 0.0;
        for (int i = 0; i < b.Length; i++)
        {
            double d = b[i] - ax[i];
            num += d * d;
            den += b[i] * b[i];
        }
        // CBH-001 (defect sweep 2026-11-28): the plain sums of squares underflow for entries below about 1e-154 and overflow
        // above about 1e154. Both sums at zero read as "b is zero and so is the residual", and an overflowed ||b|| made any
        // residual look relatively zero, so an unsolved system was accepted. Those cases are decided on the vectors scaled
        // by their largest entry; every sum in the ordinary range takes the plain test exactly as before.
        if (!(den >= TinySumOfSquares) || !double.IsFinite(den) || !double.IsFinite(num)) return VerifiedScaled(b, ax, x, tol);
        return Math.Sqrt(num) / Math.Sqrt(den) < tol ? x : null;
    }

    /// <summary>A sum of squares below this has underflowed or lost digits in the subnormals (as in
    /// <see cref="HouseholderQr"/>).</summary>
    private const double TinySumOfSquares = HouseholderQr.TinySumOfSquares;

    /// <summary>The relative test on b and the residual scaled by the largest magnitude of either: exact zeros stay zero,
    /// so a zero b is met only by a residual that is zero to the bit.</summary>
    private static double[]? VerifiedScaled(double[] b, double[] ax, double[] x, double tol)
    {
        double scale = 0.0;
        for (int i = 0; i < b.Length; i++)
        {
            double d = b[i] - ax[i];
            if (!double.IsFinite(d)) return null;   // the residual itself overflowed: not solved
            scale = Math.Max(scale, Math.Max(Math.Abs(b[i]), Math.Abs(d)));
        }
        if (scale == 0.0) return x;                 // b = 0 and A x = 0 exactly
        double num = 0.0, den = 0.0;
        for (int i = 0; i < b.Length; i++)
        {
            double d = (b[i] - ax[i]) / scale, bs = b[i] / scale;
            num += d * d;
            den += bs * bs;
        }
        if (den == 0.0) return null;                // b is zero (or negligible next to the residual) and the residual is not
        return Math.Sqrt(num) / Math.Sqrt(den) < tol ? x : null;
    }
}
