using System.Numerics;
using GridSim.Core.Abstractions;
using GridSim.Core.Model;
using GridSim.Core.Numerics;

namespace GridSim.Core.Harmonics;

/// <summary>One harmonic voltage measurement: the measured complex voltage at a bus at a given order, and its
/// standard deviation (for weighting).</summary>
public sealed record HarmonicVoltageMeasurement(int Bus, Complex Voltage, double Sigma = 1e-3);

/// <summary>The result of estimating the harmonic sources at one order.</summary>
/// <param name="Order">The harmonic order estimated.</param>
/// <param name="SourceBuses">The candidate source buses whose injections were estimated.</param>
/// <param name="Injection">The estimated complex injection current at each source bus (pu).</param>
/// <param name="ResidualNorm">The weighted measurement residual norm at the estimate.</param>
public sealed record HarmonicStateEstimate(
    int Order,
    IReadOnlyList<int> SourceBuses,
    Complex[] Injection,
    double ResidualNorm);

/// <summary>
/// Harmonic state estimation: recover the harmonic SOURCE injections (and hence the whole harmonic state)
/// from a handful of harmonic voltage measurements. It is the natural inverse of penetration, and the
/// on-brand extension of GridSim's estimator identity to the harmonic domain. At a single order the problem
/// is LINEAR - the measurements are <c>z = H x + noise</c> with <c>H = Z(h)[measured, source]</c> (columns of
/// the harmonic impedance matrix) and <c>x</c> the unknown injections - so it is a complex weighted
/// least-squares solve, reusing the complex-solver seam for both the impedance columns and the small normal
/// equations. It never nowcasts: harmonic measurements are dated inputs guarded upstream like any other.
///
/// <para><b>Experimental</b> (R062, October 2026): reached from the CLI by the <c>harmonic-se</c> verb (dated
/// <c>gridsim-harmonic-meas/1</c> measurement files, guarded like every other dated input), which prints and writes an
/// EXPERIMENTAL label. Still needs validation against an independent reference.</para>
/// </summary>
public static class HarmonicStateEstimator
{
    /// <summary>Estimate the injections at <paramref name="candidateSourceBuses"/> at one order from the
    /// harmonic voltage measurements.</summary>
    public static HarmonicStateEstimate Estimate(
        GridModel model,
        int order,
        IReadOnlyList<HarmonicVoltageMeasurement> measurements,
        IReadOnlyList<int> candidateSourceBuses,
        HarmonicModelOptions? options = null,
        IComplexLinearSolver? solver = null)
    {
        if (measurements.Count < candidateSourceBuses.Count)
            throw new ArgumentException("under-determined: need at least as many measurements as candidate sources.");

        HarmonicModelOptions opt = options ?? new HarmonicModelOptions();
        solver ??= new RealExpandedComplexSolver();

        int n = model.BusCount;
        var index = new Dictionary<int, int>(n);
        for (int i = 0; i < n; i++) index[model.Buses[i].Id] = i;
        // ANA-12: a candidate source bus is checked like a measurement bus (it threw KeyNotFoundException).
        for (int j = 0; j < candidateSourceBuses.Count; j++)
            if (!index.ContainsKey(candidateSourceBuses[j]))
                throw new ArgumentException(FormattableString.Invariant($"Harmonic state estimation: candidate source {j} names bus {candidateSourceBuses[j]}, which is not in the model."), nameof(candidateSourceBuses));

        ComplexCsr y = FrequencyDependentYBus.Build(model, order, opt);

        int s = candidateSourceBuses.Count;
        int m = measurements.Count;

        // Build H (m x s): column j is the harmonic impedance column of source bus j, restricted to the
        // measured buses. Z column j solves Y(h) x = e_j - the SAME matrix for every j, so factor Y(h)
        // once and back-substitute each unit-vector RHS (one factorization instead of s).
        var zcol = new Complex[s][];
        // N012: a singular Y(h) used to give an all-zero impedance column (fac null, or a null solve, replaced by
        // new Complex[n]), so the estimator silently fitted against zeros. Fail loud as every other harmonic study
        // does.
        IComplexLinearFactorization fac = solver.Factor(y)
            ?? throw new SingularHarmonicNetworkException("harmonic state estimation", order);
        for (int j = 0; j < s; j++)
        {
            var e = new Complex[n];
            e[index[candidateSourceBuses[j]]] = Complex.One;
            zcol[j] = fac.Solve(e) ?? throw new SingularHarmonicNetworkException("harmonic state estimation", order);
        }

        var h = new Complex[m, s];
        var z = new Complex[m];
        var w = new double[m];
        for (int i = 0; i < m; i++)
        {
            HarmonicVoltageMeasurement meas = measurements[i];
            // A measurement must name a bus of the model and carry a usable sigma (finite, above 0): an unknown bus
            // threw a bare KeyNotFoundException, and a zero, negative or NaN sigma gave an infinite or NaN weight.
            if (!index.TryGetValue(meas.Bus, out int bi))
                throw new ArgumentException($"Harmonic state estimation: measurement {i} names bus {meas.Bus}, which is not in the model.", nameof(measurements));
            if (!GridSim.Core.Distribution.ThreePhaseSigmaChecks.IsUsable(meas.Sigma))
                throw new ArgumentException(FormattableString.Invariant($"Harmonic state estimation: measurement {i} at bus {meas.Bus} has sigma {meas.Sigma}, not a finite number above 0."), nameof(measurements));
            // GR-469: a NaN or infinite measured voltage went into the right-hand side and came back as NaN injections.
            if (!double.IsFinite(meas.Voltage.Real) || !double.IsFinite(meas.Voltage.Imaginary))
                throw new ArgumentException(FormattableString.Invariant($"Harmonic state estimation: measurement {i} at bus {meas.Bus} has voltage ({meas.Voltage.Real}, {meas.Voltage.Imaginary}), not a finite number."), nameof(measurements));
            for (int j = 0; j < s; j++) h[i, j] = zcol[j][bi];
            z[i] = meas.Voltage;
            w[i] = 1.0 / (meas.Sigma * meas.Sigma);
        }

        // Complex weighted normal equations: (H^H W H) x = H^H W z, solved densely (s is small).
        (Complex[,] gram, Complex[] rhs) = NormalEquations(h, z, w, m, s);
        // #834 (rule 5): the overflow branch. Each weight 1 / sigma^2 is finite, but the Gram matrix or the right-hand side
        // can overflow (weights near 8e307). Only then are they formed again with every weight divided by 2^e,
        // e = ilogb(largest weight), which is exact: the Gram matrix and right-hand side are both 2^-e times the true ones,
        // and the LU solve (magnitude pivoting, Smith division) carries a common power of two through exactly, so x is the
        // solution the unscaled arithmetic would have given without overflowing. A finite system keeps its bits.
        int wShift = 0;
        if (!AllFinite(gram, rhs, s))
        {
            double wMax = 0.0;
            foreach (double wi in w) wMax = Math.Max(wMax, wi);
            if (wMax > 1.0)
            {
                wShift = Math.ILogB(wMax) / 2 * 2;   // even, for the exact square root below
                for (int i = 0; i < m; i++) w[i] = Math.ScaleB(w[i], -wShift);
                (gram, rhs) = NormalEquations(h, z, w, m, s);
            }
        }

        // N012: the clamping solve silently zeroed an unobservable source (a Gram matrix singular to working
        // precision: two candidate sources the measurements cannot tell apart). The honest path gives the same bits
        // on an observable set and refuses an unobservable one.
        Complex[] xEst = DenseComplexLuSolver.SolveDenseOrNull(gram, rhs, s)
            ?? throw new InvalidOperationException(
                $"harmonic state estimation at order {order}: the candidate sources are not observable from these " +
                "measurements (the weighted Gram matrix is singular to working precision); add measurements or remove " +
                "candidates that the measurements cannot distinguish.");

        // Weighted residual norm at the estimate.
        double resSq = ResidualSquared(h, z, w, xEst, m, s);
        // #834: the sum can overflow on its own (a finite norm above 1.3e154); only then are the weights scaled for it, as
        // for the normal equations above.
        if (!double.IsFinite(resSq) && wShift == 0)
        {
            double wMax = 0.0;
            foreach (double wi in w) wMax = Math.Max(wMax, wi);
            if (wMax > 1.0)
            {
                wShift = Math.ILogB(wMax) / 2 * 2;
                for (int i = 0; i < m; i++) w[i] = Math.ScaleB(w[i], -wShift);
                resSq = ResidualSquared(h, z, w, xEst, m, s);
            }
        }

        // #834: with scaled weights resSq is 2^-wShift times the true sum; wShift is even (see above) so the square root
        // scales back exactly (sqrt(4^k x) = 2^k sqrt(x)). wShift = 0 on every system that did not overflow.
        double norm = Math.Sqrt(resSq);
        if (wShift != 0) norm = Math.ScaleB(norm, wShift / 2);
        return new HarmonicStateEstimate(order, candidateSourceBuses, xEst, norm);
    }

    /// <summary>sum w_i |z_i - (H x)_i|^2, in the order the estimator always summed it.</summary>
    private static double ResidualSquared(Complex[,] h, Complex[] z, double[] w, Complex[] xEst, int m, int s)
    {
        double resSq = 0;
        for (int i = 0; i < m; i++)
        {
            Complex pred = Complex.Zero;
            for (int j = 0; j < s; j++) pred += h[i, j] * xEst[j];
            Complex e = z[i] - pred;
            resSq += w[i] * (e.Real * e.Real + e.Imaginary * e.Imaginary);
        }
        return resSq;
    }

    /// <summary>The weighted normal equations H^H W H and H^H W z, summed in the order the estimator always used.</summary>
    private static (Complex[,] Gram, Complex[] Rhs) NormalEquations(Complex[,] h, Complex[] z, double[] w, int m, int s)
    {
        var gram = new Complex[s, s];
        var rhs = new Complex[s];
        for (int a = 0; a < s; a++)
        {
            for (int b = 0; b < s; b++)
            {
                Complex acc = Complex.Zero;
                for (int i = 0; i < m; i++) acc += Complex.Conjugate(h[i, a]) * w[i] * h[i, b];
                gram[a, b] = acc;
            }
            Complex r = Complex.Zero;
            for (int i = 0; i < m; i++) r += Complex.Conjugate(h[i, a]) * w[i] * z[i];
            rhs[a] = r;
        }
        return (gram, rhs);
    }

    /// <summary>#834: true when every entry of the Gram matrix and the right-hand side is finite.</summary>
    private static bool AllFinite(Complex[,] gram, Complex[] rhs, int s)
    {
        for (int a = 0; a < s; a++)
        {
            if (!double.IsFinite(rhs[a].Real) || !double.IsFinite(rhs[a].Imaginary)) return false;
            for (int b = 0; b < s; b++)
                if (!double.IsFinite(gram[a, b].Real) || !double.IsFinite(gram[a, b].Imaginary)) return false;
        }
        return true;
    }
}
