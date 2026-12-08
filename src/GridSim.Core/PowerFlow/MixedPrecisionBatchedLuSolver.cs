using GridSim.Core.Abstractions;

namespace GridSim.Core.PowerFlow;

/// <summary>
/// Tier B/C reference: a batched dense solve that factors in binary32 and refines with binary64 residuals (classic
/// Wilkinson / Moler iterative refinement; for the theory of the three-precision variant see Carson and Higham, "Accelerating
/// the solution of linear systems by iterative refinement in three precisions", SIAM J. Sci. Comput. 40(2), 2018). Opt-in:
/// <see cref="CpuBatchedLuSolver"/> stays the canonical Tier A solver, and nothing here changes it.
/// <para>
/// <b>Declared tier: B.</b> The answer is an FP64 answer within a stated bound, not the bits of the FP64 LU. This solver
/// never claims bit identity with <see cref="CpuBatchedLuSolver"/>, except on a system it hands to that solver (the
/// fallback), which is then bit-identical because it IS that solver's arithmetic.
/// </para>
/// <para>
/// <b>Method.</b> Per system: (1) copy A to binary32 and factor it with partial pivoting; (2) estimate kappa_1(A) = ||A||_1
/// ||A^-1||_1 with Hager's estimator (Higham, ch. 15) using the float factors, a lower bound that is nearly always within a
/// small factor of the truth; refuse the float route when <c>kappa * u32 &gt; <see cref="MaxKappaTimesU32"/></c> (the
/// refinement contraction factor is about <c>kappa u32</c>, so convergence needs it well below 1); (3) iterate
/// <c>x_0 = solve32(b)</c>, then <c>r = b - A x</c> in FP64, <c>c = solve32(r)</c>, <c>x += c</c>.
/// </para>
/// <para>
/// <b>Convergence criterion and stated bound.</b> Let <c>c_k</c> be the k-th correction. Refinement is accepted when the
/// last two corrections contracted (<c>||c_k|| &lt;= <see cref="MaxContraction"/> ||c_{k-1}||</c>) and
/// <c>||c_k||_inf &lt;= <see cref="RelativeTolerance"/> ||x_k||_inf</c>. With observed contraction rho &lt;= 1/2 the remaining
/// error is at most about <c>rho/(1-rho) ||c_k|| &lt;= ||c_k||</c>, so the accepted solution satisfies
/// <c>||x - x*||_inf &lt;= RelativeTolerance ||x||_inf</c> up to the limiting accuracy of an FP64 residual,
/// <c>O(n u64 cond(A, x))</c> (u64 = 2^-53), which for a system that passed the kappa test is about <c>n kappa 1.1e-16</c>.
/// Anything else - a singular or overflowing float factor, kappa too large, no contraction, or
/// <see cref="MaxIterations"/> reached - falls back to the full FP64 LU on that system.
/// </para>
/// </summary>
public sealed class MixedPrecisionBatchedLuSolver : IBatchedLinearSolver, IPrecisionTiered
{
    /// <summary>Unit round-off of binary32, 2^-24.</summary>
    public const double UnitRoundoff32 = 5.9604644775390625e-8;

    /// <summary>The float route is refused when the estimated condition number times <see cref="UnitRoundoff32"/> exceeds this
    /// (kappa above about 1.7e6): convergence needs kappa u32 comfortably below 1.</summary>
    public const double MaxKappaTimesU32 = 0.1;

    /// <summary>Accept when the last correction is at most this fraction of the last solution norm (infinity norm).</summary>
    public const double RelativeTolerance = 1e-13;

    /// <summary>Each correction must be at most this multiple of the previous one, or the system falls back.</summary>
    public const double MaxContraction = 0.5;

    /// <summary>Refinement steps allowed before the fallback.</summary>
    public const int MaxIterations = 10;

    private long _refined, _fellBack, _iterations;

    /// <inheritdoc/>
    public string Name => "batched-dense-lu (cpu, fp32 factor + fp64 refinement)";

    /// <summary>Tier B: FP64 accuracy within the stated bound; the bits differ from the FP64 LU.</summary>
    public PrecisionTier Tier => PrecisionTier.B;

    /// <summary>Systems answered by refinement (since construction).</summary>
    public long RefinedCount => Interlocked.Read(ref _refined);

    /// <summary>Systems handed to the FP64 LU (kappa too large, no convergence, float factor failed).</summary>
    public long FallbackCount => Interlocked.Read(ref _fellBack);

    /// <summary>Total refinement corrections applied over the refined systems.</summary>
    public long RefinementIterations => Interlocked.Read(ref _iterations);

    /// <summary>
    /// Same contract as <see cref="IBatchedLinearSolver.SolveBatch"/>. Unlike the canonical solver this leaves
    /// <paramref name="aFlat"/> unmodified for every system the float route answers (the FP64 fallback factors in place, as
    /// the canonical solver does).
    /// </summary>
    public bool[] SolveBatch(int count, int n, double[] aFlat, double[] bFlat)
    {
        if (count < 0 || n < 0) throw new ArgumentOutOfRangeException(nameof(count), "count and n must be non-negative.");
        if (aFlat.Length < (long)count * n * n) throw new ArgumentException("aFlat is too short for count*n*n.", nameof(aFlat));
        if (bFlat.Length < (long)count * n) throw new ArgumentException("bFlat is too short for count*n.", nameof(bFlat));
        var ok = new bool[count];
        if (count == 0 || n == 0) { Array.Fill(ok, true); return ok; }

        Parallel.For(0, count, s =>
        {
            int aOff = s * n * n, bOff = s * n;
            Span<double> a = aFlat.AsSpan(aOff, n * n);
            Span<double> b = bFlat.AsSpan(bOff, n);
            int iters = TryRefine(a, b, n);
            if (iters >= 0)
            {
                Interlocked.Increment(ref _refined);
                Interlocked.Add(ref _iterations, iters);
                ok[s] = true;
                return;
            }
            Interlocked.Increment(ref _fellBack);
            ok[s] = FallbackFp64(a, b, n);
        });
        return ok;
    }

    private static bool FallbackFp64(Span<double> a, Span<double> b, int n)
    {
        try
        {
            DenseLuSolver.FactorSolveInPlace(a, b, n);
            foreach (double v in b) if (!double.IsFinite(v)) { b.Fill(double.NaN); return false; }
            return true;
        }
        catch (InvalidOperationException)
        {
            b.Fill(double.NaN);
            return false;
        }
    }

    /// <summary>Refine into <paramref name="b"/>; returns the correction count, or -1 (b and a untouched) for the fallback.</summary>
    private static int TryRefine(ReadOnlySpan<double> a, Span<double> b, int n)
    {
        var lu = new float[n * n];
        var piv = new int[n];
        double anorm1 = 0.0;
        double[] colSum = new double[n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double v = a[i * n + j];
                if (!double.IsFinite(v) || Math.Abs(v) > 1e30) return -1;
                colSum[j] += Math.Abs(v);
                lu[i * n + j] = (float)v;
            }
        foreach (double c in colSum) if (c > anorm1) anorm1 = c;
        foreach (double v in b) if (!double.IsFinite(v)) return -1;
        if (!Factor32(lu, piv, n)) return -1;

        // Condition estimate (lower bound) from the float factors.
        double kappa = anorm1 * EstimateInvNorm1(lu, piv, n);
        if (!double.IsFinite(kappa) || kappa * UnitRoundoff32 > MaxKappaTimesU32) return -1;

        var x = new double[n];
        var r = new double[n];
        var c32 = new float[n];
        // x0 = solve32(b)
        for (int i = 0; i < n; i++) c32[i] = (float)b[i];
        Solve32(lu, piv, n, c32);
        for (int i = 0; i < n; i++) x[i] = c32[i];

        double prev = double.PositiveInfinity;
        for (int it = 1; it <= MaxIterations; it++)
        {
            double rmax = 0.0;
            for (int i = 0; i < n; i++)
            {
                double acc = b[i];
                int row = i * n;
                for (int j = 0; j < n; j++) acc -= a[row + j] * x[j];   // FP64 residual
                r[i] = acc;
                rmax = Math.Max(rmax, Math.Abs(acc));
            }
            // r scaled into the float range before the float solve (corrections are relative), then scaled back.
            double scale = rmax;
            if (!(scale > 0.0) || !double.IsFinite(scale))
            {
                if (scale == 0.0) { x.CopyTo(b); return it - 1; }   // exact residual: done
                return -1;
            }
            for (int i = 0; i < n; i++) c32[i] = (float)(r[i] / scale);
            Solve32(lu, piv, n, c32);
            double cmax = 0.0, xmax = 0.0;
            for (int i = 0; i < n; i++)
            {
                double ci = c32[i] * scale;
                if (!double.IsFinite(ci)) return -1;
                x[i] += ci;
                cmax = Math.Max(cmax, Math.Abs(ci));
                xmax = Math.Max(xmax, Math.Abs(x[i]));
            }
            if (it >= 2 && cmax > MaxContraction * prev) return -1;     // not contracting
            if (cmax <= RelativeTolerance * xmax && (it >= 2 || cmax == 0.0))
            {
                x.CopyTo(b);
                return it;
            }
            prev = cmax;
        }
        return -1;
    }

    // ---- binary32 LU with partial pivoting (row-major, in place; piv[k] = row swapped with k) ----

    private static bool Factor32(float[] m, int[] piv, int n)
    {
        for (int k = 0; k < n; k++)
        {
            int p = k;
            float max = Math.Abs(m[k * n + k]);
            for (int i = k + 1; i < n; i++)
            {
                float v = Math.Abs(m[i * n + k]);
                if (v > max) { max = v; p = i; }
            }
            if (!(max > 1e-30f) || !float.IsFinite(max)) return false;
            piv[k] = p;
            if (p != k)
                for (int j = 0; j < n; j++) (m[k * n + j], m[p * n + j]) = (m[p * n + j], m[k * n + j]);
            float inv = 1.0f / m[k * n + k];
            for (int i = k + 1; i < n; i++)
            {
                float f = m[i * n + k] * inv;
                m[i * n + k] = f;
                if (f != 0f)
                    for (int j = k + 1; j < n; j++) m[i * n + j] -= f * m[k * n + j];
            }
        }
        for (int i = 0; i < n * n; i++) if (!float.IsFinite(m[i])) return false;
        return true;
    }

    /// <summary>Solve A x = rhs with the float factors (rhs overwritten).</summary>
    private static void Solve32(float[] m, int[] piv, int n, float[] x)
    {
        for (int k = 0; k < n; k++) if (piv[k] != k) (x[k], x[piv[k]]) = (x[piv[k]], x[k]);
        for (int i = 1; i < n; i++)
        {
            float acc = x[i];
            for (int j = 0; j < i; j++) acc -= m[i * n + j] * x[j];
            x[i] = acc;
        }
        for (int i = n - 1; i >= 0; i--)
        {
            float acc = x[i];
            for (int j = i + 1; j < n; j++) acc -= m[i * n + j] * x[j];
            x[i] = acc / m[i * n + i];
        }
    }

    /// <summary>Solve A^T x = rhs with the float factors (rhs overwritten).</summary>
    private static void SolveTranspose32(float[] m, int[] piv, int n, float[] x)
    {
        // A = P^T L U, so A^T = U^T L^T P: solve U^T z = rhs, L^T w = z, then undo the permutation.
        for (int i = 0; i < n; i++)
        {
            float acc = x[i];
            for (int j = 0; j < i; j++) acc -= m[j * n + i] * x[j];
            x[i] = acc / m[i * n + i];
        }
        for (int i = n - 2; i >= 0; i--)
        {
            float acc = x[i];
            for (int j = i + 1; j < n; j++) acc -= m[j * n + i] * x[j];
            x[i] = acc;
        }
        for (int k = n - 1; k >= 0; k--) if (piv[k] != k) (x[k], x[piv[k]]) = (x[piv[k]], x[k]);
    }

    /// <summary>Hager's 1-norm estimator for ||A^-1||_1 (a lower bound), at most 5 iterations.</summary>
    private static double EstimateInvNorm1(float[] m, int[] piv, int n)
    {
        var x = new float[n];
        Array.Fill(x, 1.0f / n);
        double est = 0.0;
        for (int iter = 0; iter < 5; iter++)
        {
            var y = (float[])x.Clone();
            Solve32(m, piv, n, y);
            double norm = 0.0;
            foreach (float v in y) norm += Math.Abs(v);
            if (!double.IsFinite(norm)) return double.PositiveInfinity;
            if (iter > 0 && norm <= est) break;
            est = norm;
            var xi = new float[n];
            for (int i = 0; i < n; i++) xi[i] = y[i] >= 0f ? 1f : -1f;
            SolveTranspose32(m, piv, n, xi);
            int jmax = 0; float zmax = 0f; double zx = 0.0;
            for (int i = 0; i < n; i++)
            {
                if (Math.Abs(xi[i]) > zmax) { zmax = Math.Abs(xi[i]); jmax = i; }
                zx += xi[i] * x[i];
            }
            if (zmax <= zx) break;
            Array.Clear(x);
            x[jmax] = 1.0f;
        }
        return est;
    }
}
