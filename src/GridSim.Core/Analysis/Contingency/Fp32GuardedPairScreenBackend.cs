using GridSim.Core.Abstractions;

namespace GridSim.Core.Analysis.Contingency;

/// <summary>
/// Tier C reference: an opt-in FP32 pre-screen of the N-2 / N-1-1 pair screen, with an FP64 confirmation of everything
/// the float arithmetic cannot decide. The default screen (<see cref="CpuPairScreenBackend"/>) is untouched.
/// <para>
/// <b>What it guarantees.</b> The <see cref="PairStatus"/> of every pair, and every <see cref="PairFinding"/> (violation
/// count, worst branch, worst loading) equal those of <see cref="CpuPairScreenBackend"/> exactly. A pair is settled in
/// float only when it is certainly <see cref="PairStatus.Secure"/>; its per-pair worst-branch and worst-loading outputs are
/// then not computed (0 and -1), which no consumer reads for a secure pair (secure pairs are counted, not listed). Every
/// other pair (possibly violating, inside the guard band, structurally islanded, or with a non-finite or out-of-range
/// float input) is evaluated by <see cref="PairScreenMath.EvaluatePair"/> in FP64.
/// </para>
/// <para>
/// <b>Guard band.</b> The float pass computes <c>post32</c> from the inputs rounded to binary32 (unit round-off
/// <c>u32 = 2^-24</c>). By the standard forward analysis (Higham, Accuracy and Stability of Numerical Algorithms, 2nd ed.,
/// ch. 3: <c>|fl(sum) - sum| &lt;= gamma_n * sum |terms|</c>, <c>gamma_n = n u / (1 - n u)</c>), and counting each input
/// rounding as one more operation, <c>|post32 - post| &lt;= gamma_n32 * S * A</c> with n = <see cref="OpCount32"/> (at most
/// about 14 operations and input roundings stand between an input and <c>post</c>; 32 leaves margin), where <c>S</c> is the
/// absolute-value sum (<see cref="PairScreenMath.Magnitude"/>) and <c>A</c> the cancellation amplification of
/// <c>d = 1 - L[k,m] L[m,k]</c>, both exactly as the FP64 screen bounds its own error. The FP64 screen then flags a branch
/// when <c>|post64| + b64 &gt; thr</c> (<c>b64 = gamma_n64 S A</c>, <c>thr = limit (1 + tol)</c>); since
/// <c>|post64| &lt;= |post32| + e32 + b64</c>, a branch is certainly not flagged when
/// <c>|post32| + e32 + 2 b64 &lt;= thr</c>. The float pass settles a pair as secure only if that holds for every monitored
/// branch, with the whole band widened by <see cref="BandMargin"/> (for the rounding of the double comparison) plus
/// <see cref="UnderflowFloor"/> (the absolute error of binary32 underflow, far below any physical limit). S and A are
/// evaluated in double from the original double inputs, so the band does not depend on any float rounding.
/// </para>
/// </summary>
public sealed class Fp32GuardedPairScreenBackend : IPairScreenBackend, IPrecisionTiered
{
    /// <summary>Unit round-off of binary32, 2^-24.</summary>
    public const double UnitRoundoff32 = 5.9604644775390625e-8;

    /// <summary>The operation count the float bound is stated for (operations plus input roundings, with margin).</summary>
    public const int OpCount32 = 32;

    /// <summary>gamma_n for <see cref="OpCount32"/> at binary32: n u / (1 - n u).</summary>
    public static readonly double Gamma32 = OpCount32 * UnitRoundoff32 / (1.0 - OpCount32 * UnitRoundoff32);

    /// <summary>Relative widening of the band for the rounding of the double-precision comparison itself.</summary>
    public const double BandMargin = 1e-9;

    /// <summary>Absolute allowance (MW) for binary32 underflow (flush of subnormals), orders of magnitude below any rating.</summary>
    public const double UnderflowFloor = 1e-30;

    /// <summary>Inputs above this magnitude, or non-finite, are not screened in float (overflow safety).</summary>
    public const double MaxFloatInput = 1e18;

    private PairScreenProblem? _p;
    private float[] _lodf = Array.Empty<float>(), _base = Array.Empty<float>(), _first = Array.Empty<float>();
    private bool[] _floatOk = Array.Empty<bool>();
    private long _resolved32, _confirmed64, _structural;
    private readonly int _maxDegreeOfParallelism;

    /// <param name="maxDegreeOfParallelism">-1 = the runtime default.</param>
    public Fp32GuardedPairScreenBackend(int maxDegreeOfParallelism = -1) => _maxDegreeOfParallelism = maxDegreeOfParallelism;

    /// <inheritdoc/>
    public string Name => "cpu-fp32-guarded";

    /// <summary>Tier C: FP32 screen behind a guard band, FP64-confirmed.</summary>
    public PrecisionTier Tier => PrecisionTier.C;

    /// <summary>Applicable, non-structural pairs settled as secure in float alone (no FP64 evaluation).</summary>
    public long ResolvedInFloat => Interlocked.Read(ref _resolved32);

    /// <summary>Applicable, non-structural pairs sent to FP64 (flagged, inside the guard band, or float-unsafe).</summary>
    public long ConfirmedInFp64 => Interlocked.Read(ref _confirmed64);

    /// <summary>Applicable pairs decided by the O(1) structural tests in FP64 (a member islands, or the pair islands).</summary>
    public long Structural => Interlocked.Read(ref _structural);

    /// <summary>The fraction of float-screened pairs (resolved + confirmed) that needed FP64 confirmation; 0 when none.</summary>
    public double Fp64ConfirmationFraction
    {
        get
        {
            long a = ResolvedInFloat, b = ConfirmedInFp64;
            return a + b == 0 ? 0.0 : (double)b / (a + b);
        }
    }

    /// <inheritdoc/>
    public void Bind(PairScreenProblem problem)
    {
        _p = problem ?? throw new ArgumentNullException(nameof(problem));
        _lodf = ToFloat(problem.Lodf);
        _base = ToFloat(problem.BaseFlow);
        _first = problem.FirstFlow is null ? Array.Empty<float>() : ToFloat(problem.FirstFlow);
        Interlocked.Exchange(ref _resolved32, 0); Interlocked.Exchange(ref _confirmed64, 0); Interlocked.Exchange(ref _structural, 0);
    }

    private static float[] ToFloat(double[] a)
    {
        var f = new float[a.Length];
        for (int i = 0; i < a.Length; i++) f[i] = (float)a[i];
        return f;
    }

    /// <inheritdoc/>
    public void RunChunk(int rowStart, int rowCount, PairScreenChunk output)
    {
        PairScreenProblem p = _p ?? throw new InvalidOperationException("Bind a problem first.");
        int kc = p.CandidateCount;
        Parallel.For(0, rowCount, new ParallelOptions { MaxDegreeOfParallelism = _maxDegreeOfParallelism }, r =>
        {
            int i = rowStart + r;
            long res = 0, conf = 0, st = 0;
            for (int j = 0; j < kc; j++)
            {
                int slot = r * kc + j;
                switch (ScreenPair(p, i, j, output, slot))
                {
                    case 0: res++; break;
                    case 1: conf++; break;
                    default: st++; break;
                }
            }
            Interlocked.Add(ref _resolved32, res);
            Interlocked.Add(ref _confirmed64, conf);
            Interlocked.Add(ref _structural, st);
        });
        output.RowStart = rowStart;
        output.RowCount = rowCount;
    }

    /// <summary>0 = settled secure in float, 1 = confirmed in FP64, 2 = structural / not applicable (FP64, O(1)).</summary>
    private int ScreenPair(PairScreenProblem p, int i, int j, PairScreenChunk o, int slot)
    {
        bool applicable = i != j && (p.Mode == PairScreenMode.NMinus1Minus1 || j > i);
        if (!applicable || p.CandidateIslands[i] != 0 || p.CandidateIslands[j] != 0)
        {
            PairScreenMath.EvaluatePair(p, i, j, o, slot);
            return 2;
        }
        int b = p.BranchCount;
        int k = p.Candidates[i], m = p.Candidates[j];
        long ci = (long)i * b, cj = (long)j * b;
        double lkm = p.Lodf[cj + k], lmk = p.Lodf[ci + m];
        double d = 1.0 - lkm * lmk;
        if (!(Math.Abs(d) >= DistributionFactors.IslandingSensitivityTolerance))
        {
            PairScreenMath.EvaluatePair(p, i, j, o, slot);
            return 2;
        }
        if (TrySecureInFloat(p, k, m, ci, cj, lkm, lmk, d))
        {
            o.Violations[slot] = 0;
            o.WorstBranch[slot] = -1;
            o.WorstLoadingPct[slot] = 0.0;
            o.Status[slot] = (byte)PairStatus.Secure;
            return 0;
        }
        PairScreenMath.EvaluatePair(p, i, j, o, slot);
        return 1;
    }

    private static bool Safe(double x) => Math.Abs(x) <= MaxFloatInput;

    /// <summary>True only when every monitored branch is certainly not flagged by the FP64 screen.</summary>
    private bool TrySecureInFloat(PairScreenProblem p, int k, int m, long ci, long cj, double lkm, double lmk, double d)
    {
        int b = p.BranchCount;
        double ad = Math.Abs(d);
        double amp = 1.0 + Math.Abs(lkm * lmk) / ad;
        double[] lim = p.Limit;
        float[] lodf = _lodf;
        // Band coefficient on S*A: float error (Gamma32) plus twice the FP64 screen's own bound (it can only move post64 and
        // its own b64 by that much), widened for the double comparison.
        double coeff = (Gamma32 + 2.0 * PairScreenMath.Gamma) * (1.0 + BandMargin);
        const double tol1 = 1.0 + PairScreenMath.LimitTolerance;

        if (p.Mode == PairScreenMode.NMinus2)
        {
            double[] f = p.BaseFlow;
            double fk = f[k], fm = f[m];
            if (!Safe(fk) || !Safe(fm) || !Safe(lkm) || !Safe(lmk) || !double.IsFinite(fk + fm)) return false;
            float lkm32 = (float)lkm, lmk32 = (float)lmk, d32 = 1.0f - lkm32 * lmk32;
            float xk = ((float)fk + lkm32 * (float)fm) / d32;
            float xm = ((float)fm + lmk32 * (float)fk) / d32;
            double xkAbs = (Math.Abs(fk) + Math.Abs(lkm) * Math.Abs(fm)) / ad;
            double xmAbs = (Math.Abs(fm) + Math.Abs(lmk) * Math.Abs(fk)) / ad;
            float[] f32 = _base;
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !double.IsFinite(limit)) continue;
                double lk = p.Lodf[ci + l], lm = p.Lodf[cj + l], fl = f[l];
                if (!Safe(lk) || !Safe(lm) || !Safe(fl)) return false;
                float post = f32[l] + lodf[ci + l] * xk + lodf[cj + l] * xm;
                if (!float.IsFinite(post)) return false;
                double band = coeff * PairScreenMath.Magnitude(fl, lk, xkAbs, lm, xmAbs) * amp + UnderflowFloor;
                if (!(Math.Abs((double)post) + band <= limit * tol1)) return false;
            }
            return true;
        }
        else
        {
            double[] g = p.FirstFlow!;
            double gm = g[ci + m], gmAbs = Math.Abs(gm);
            if (!Safe(gm) || !Safe(lkm)) return false;
            float lkm32 = (float)lkm, d32 = 1.0f - lkm32 * (float)lmk, gm32 = _first[ci + m];
            for (int l = 0; l < b; l++)
            {
                double limit = lim[l];
                if (l == k || l == m || !double.IsFinite(limit)) continue;
                double lk = p.Lodf[ci + l], lm = p.Lodf[cj + l], gl = g[ci + l];
                if (!Safe(lk) || !Safe(lm) || !Safe(gl)) return false;
                float lPrime = (lodf[cj + l] + lodf[ci + l] * lkm32) / d32;
                float post = _first[ci + l] + lPrime * gm32;
                if (!float.IsFinite(post)) return false;
                double s = Math.Abs(gl) + (Math.Abs(lm) + Math.Abs(lk) * Math.Abs(lkm)) / ad * gmAbs;
                double band = coeff * s * amp + UnderflowFloor;
                if (!(Math.Abs((double)post) + band <= limit * tol1)) return false;
            }
            return true;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _p = null;
}
