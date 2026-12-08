using System.Numerics;
using GridSim.Core.Dynamics.SmallSignal;
using GridSim.Core.Numerics;

namespace GridSim.Core.Physics.Experimental;

/// <summary>
/// EXPERIMENTAL, opt-in structural-consistency checks on an assembled small-signal model. Two independent
/// residuals are surfaced DISTINCTLY (one <see cref="LawResult"/> each), mirroring the
/// <see cref="ReciprocityCheck"/> shape:
/// <list type="number">
/// <item><b>COI null mode</b> - the swing-only state matrix has an eigenvalue at the origin (the rigid-body
/// centre-of-inertia mode: a uniform angle shift is a genuine null of the synchronising Laplacian). Residual
/// = the smallest |eigenvalue|.</item>
/// <item><b>K_ext row-sum</b> - the synchronising Laplacian has zero row sums (uniform angle-shift
/// invariance forces sum_j dPe_i/ddelta_j = 0, valid even with transfer losses). Residual = max |row sum|.</item>
/// </list>
/// Like <see cref="ReciprocityCheck"/> this NEVER gates a state (it is not in the hard-gate set); it is a
/// build-time audit of the assembled model.
/// </summary>
public static class SmallSignalConsistency
{
    /// <summary>Both residuals for <paramref name="m"/>.</summary>
    public static SmallSignalConsistencyReport Evaluate(SmallSignalModel m, double tol = 1e-6)
    {
        // (1) COI null mode: smallest |eigenvalue|.
        // protection-025 (#262): a NaN eigenvalue was skipped by '<', and with every eigenvalue NaN, infinite or none the
        // minimum reset from +Infinity to 0 and the law read Holds. A NaN now wins (the law is Violated), an infinite
        // minimum stays infinite (Violated), and an empty A is NotApplicable, as the R091 audits already do.
        double minAbs = double.PositiveInfinity;
        int eigenCount = 0;
        bool nanEigen = false;
        foreach (Complex s in GeneralEigen.Eigenvalues(m.A))
        {
            eigenCount++;
            if (double.IsNaN(s.Magnitude)) nanEigen = true;
            else if (s.Magnitude < minAbs) minAbs = s.Magnitude;
        }
        if (nanEigen) minAbs = double.NaN;
        // Law 16 (was 12 until 1.95.006, which collided with harmonic KCL; R091).
        var coi = eigenCount == 0
            ? new LawResult(PhysicsCheckRegistry.CoiNullModeLaw, PhysicsCheckRegistry.ExperimentalLaws[PhysicsCheckRegistry.CoiNullModeLaw],
                "swing-only A has a rigid-body centre-of-inertia eigenvalue at s = 0",
                LawStatus.NotApplicable, 0.0, "rad/s", tol, "A is empty: no eigenvalue to judge")
            : new LawResult(PhysicsCheckRegistry.CoiNullModeLaw, PhysicsCheckRegistry.ExperimentalLaws[PhysicsCheckRegistry.CoiNullModeLaw],
                "swing-only A has a rigid-body centre-of-inertia eigenvalue at s = 0",
                minAbs <= tol ? LawStatus.Holds : LawStatus.Violated,
                minAbs, "rad/s", tol,
                FormattableString.Invariant($"min |eigenvalue| = {minAbs:E3} rad/s"));

        // (2) K_ext row sums.
        int kn = m.Kext.GetLength(0);
        double maxRow = 0.0;
        double kScale = 0.0;
        bool nanRow = false;   // protection-025 (#262): a NaN row sum wins (it was skipped by '>' and the law read Holds)
        for (int i = 0; i < kn; i++)
        {
            double rs = 0.0;
            for (int j = 0; j < kn; j++) { rs += m.Kext[i, j]; double av = Math.Abs(m.Kext[i, j]); if (av > kScale) kScale = av; }
            if (double.IsNaN(rs)) nanRow = true;
            else if (Math.Abs(rs) > maxRow) maxRow = Math.Abs(rs);
        }
        if (nanRow) maxRow = double.NaN;
        double kTol = tol * Math.Max(1.0, kScale);
        var rowSum = kn == 0
            ? new LawResult(PhysicsCheckRegistry.LaplacianRowSumLaw, PhysicsCheckRegistry.ExperimentalLaws[PhysicsCheckRegistry.LaplacianRowSumLaw],
                "K_ext row sums vanish (uniform angle-shift invariance)",
                LawStatus.NotApplicable, 0.0, "MW/rad", kTol, "K_ext is empty: no row to judge")
            : new LawResult(PhysicsCheckRegistry.LaplacianRowSumLaw, PhysicsCheckRegistry.ExperimentalLaws[PhysicsCheckRegistry.LaplacianRowSumLaw],
                "K_ext row sums vanish (uniform angle-shift invariance)",
                maxRow <= kTol ? LawStatus.Holds : LawStatus.Violated,
                maxRow, "MW/rad", kTol,
                FormattableString.Invariant($"max |row sum| = {maxRow:E3} MW/rad (scale {kScale:E3})"));

        return new SmallSignalConsistencyReport(coi, rowSum);
    }
}

/// <summary>The two distinct small-signal consistency residuals, plus a combined status.</summary>
public sealed record SmallSignalConsistencyReport(LawResult CoiNullMode, LawResult KextRowSum)
{
    /// <summary>Both residuals as a list (worst-residual first).</summary>
    public IReadOnlyList<LawResult> Laws => CoiNullMode.Residual >= KextRowSum.Residual
        ? new[] { CoiNullMode, KextRowSum }
        : new[] { KextRowSum, CoiNullMode };

    /// <summary>Holds only when BOTH residuals hold; NotApplicable when NEITHER can be judged (an empty model, #1272: it
    /// used to read Violated); Violated otherwise.</summary>
    public LawStatus Status =>
        CoiNullMode.Status == LawStatus.Holds && KextRowSum.Status == LawStatus.Holds ? LawStatus.Holds
        : CoiNullMode.Status == LawStatus.NotApplicable && KextRowSum.Status == LawStatus.NotApplicable ? LawStatus.NotApplicable
        : LawStatus.Violated;
}
