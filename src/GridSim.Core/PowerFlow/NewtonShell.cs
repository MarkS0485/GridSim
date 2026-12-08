using System.Numerics;
using GridSim.Core.Abstractions;
using GridSim.Core.Model;

namespace GridSim.Core.PowerFlow;

/// <summary>
/// Backend-agnostic helpers shared by the dense (<see cref="NewtonRaphsonPowerFlow"/>)
/// and sparse (<see cref="SparseNewtonRaphsonPowerFlow"/>) polar Newton-Raphson solvers.
///
/// These cover the parts of a power-flow solve that do not touch the Jacobian/LU
/// representation: aggregating generator/load injections onto buses (the P/Q specs and
/// the flat/warm start), the reactive-power outer-loop bookkeeping that switches a
/// PV bus to PQ when its generators hit a Q-limit, assembling the
/// <see cref="PowerFlowResult"/> (injections, losses, line flows) - and the Newton step
/// itself: the shared unknown numbering, the canonical linear solve and the damped update.
/// Only the Y-bus, injection and Jacobian ASSEMBLY stay in the two solver files.
///
/// Every helper is a pure function of its inputs, and assembly is exact (same products, same
/// summation order), so on the CPU the two solvers produce bit-for-bit identical results.
/// <c>DenseSparseParityTests</c> pins that on every bundled case the dense engine can hold.
/// </summary>
internal static class NewtonShell
{
    /// <summary>Slack in MVA when comparing a PV bus's reactive output to its generator Q-limits.</summary>
    public const double QLimitTolMva = 1e-3;

    /// <summary>Voltage deadband (pu) for deciding a pinned bus has clearly overshot its setpoint
    /// and should be reverted PQ-&gt;PV. Kept well above solver tolerance so numerical noise at a
    /// correctly-limited bus (Vm essentially equal to Vg) never triggers a spurious revert.</summary>
    public const double RevertVoltTolPu = 1e-4;

    /// <summary>Largest Newton correction (radians for an angle, p.u. for a magnitude) applied undamped. A
    /// bigger step - typically the first one from a flat start on a large stiff network - is scaled down so
    /// its largest component is exactly this, which stops it overshooting into a negative-voltage region.
    /// Near the solution every step is tiny, the scale is 1 and Newton keeps its quadratic convergence, so
    /// the damping changes the path to the root, never the root itself.</summary>
    public const double MaxUndampedStep = 0.4;

    /// <summary>Floor (p.u.) on a PQ bus voltage magnitude after a Newton update. A magnitude at or below zero
    /// has no physical meaning and makes the polar equations degenerate (dP/dV terms divide by Vm), so an
    /// overshooting iterate is held here and the next step corrects it. Never active at a converged point.
    /// <para>The floor must sit below every physical root. It was 0.2 pu, but true roots can lie below that:
    /// case2848rte has a bus at 0.0215 pu, so the old floor excluded the real solution and the iterate sat on the
    /// floor with a growing mismatch (no convergence from flat start). At 0.01 pu that case converges. Across the
    /// 66-case MATPOWER suite no previously converging case ever tripped the old floor, so every such case is
    /// bit-identical to the 0.2 pu build.</para></summary>
    public const double VmFloorPu = 0.01;

    /// <summary>
    /// THE canonical Newton step, shared by the dense and sparse engines so they are bit-identical
    /// (Mark's ruling 2, October 2026). Solves <c>J dx = f</c> with the CPU direct sparse LU (minimum-degree
    /// column order, partial pivoting); if that reports the Jacobian singular, retries with
    /// ILU(0)-preconditioned BiCGSTAB. Returns <c>false</c> - stop, report non-convergence - when neither
    /// produces a step or the step is not finite: a NaN/Inf step must never be applied.
    ///
    /// <para>Why one solver for both engines: two correct LU factorisations (dense row-major elimination
    /// and sparse left-looking elimination) round differently, so each step - and so the converged
    /// voltages - differed in the last bits (about 1e-14 measured on case300 / case1354pegase). Neither
    /// rounding is "more correct": both are backward stable. The sparse one is the only elimination order
    /// that also runs at gb-full scale, so it is the canonical one.</para>
    ///
    /// <para><paramref name="dx"/> is the output only. Whatever it holds on entry (the caller's previous step) is
    /// never used as a starting guess: the direct LU ignores it, and <c>BiCgStab.Solve</c> clears it to zero before
    /// its first iteration, so the BiCGSTAB fallback always starts from zero. <paramref name="maxAbs"/> returns the
    /// largest step component, for the damping rule.</para>
    ///
    /// <para><paramref name="directFallback"/>: when the primary backend is NOT the CPU direct LU (a GPU/ROCm
    /// iterative solver, which returns null on breakdown, stagnation or non-convergence), a null from it is
    /// first retried on this CPU direct LU - exactly what those backends document - before the ILU0/BiCGSTAB
    /// fallback. Before October 2026 (R038) a GPU failure went straight to ILU0/BiCGSTAB and the exact solver
    /// was never tried. Pass null on the CPU path (the primary already is the direct LU).</para>
    /// </summary>
    public static bool SolveStep(
        ISparseLinearSolver sparse, Numerics.CsrMatrix jac, double[] f, double[] dx, PowerFlowOptions opt,
        out double maxAbs, CpuSparseLuSolver? directFallback = null)
    {
        int m = f.Length;
        maxAbs = 0;

        // A NaN in the Jacobian (a stored Vm of 0 at a PQ bus gives P/Vm = 0/0 on the first iteration, or a non-finite
        // start) cannot be solved: the step reports failure and the engine stops as not converged, exactly as for a
        // singular matrix. The sparse LU refuses NaN with an ArgumentException, which used to escape both engines as an
        // unhandled error instead of a status.
        // GR-479: an infinite entry likewise (the sparse LU now refuses it too); the step fails as it always did, through
        // the LU's null and the Krylov fallback's failure before.
        foreach (double jv in jac.Val)
            if (!double.IsFinite(jv)) return false;
        // Bug #40: a non-finite mismatch (a NaN load, say) likewise. The direct solvers now refuse a non-finite right-hand
        // side by name; before, it came back as a non-finite correction, which the check at the end of this method refused,
        // so the step fails here exactly as it failed there (a non-finite right-hand side always gives a non-finite
        // solution entry) and the engine reports the same status.
        foreach (double fv in f)
            if (!double.IsFinite(fv)) return false;

        // Sparse direct LU (exact); fall back to ILU0/BiCGSTAB only if it reports singular.
        double[]? sol = sparse.Solve(jac, f);
        if (sol is null && directFallback is not null && !ReferenceEquals(directFallback, sparse))
            sol = directFallback.Solve(jac, f);   // R038: the GPU solver gave up; try the exact CPU LU first
        if (sol is null)
        {
            Numerics.Ilu0 precond = Numerics.Ilu0.Factor(jac);
            if (!Numerics.BiCgStab.Solve(jac, f, dx, precond, tol: Math.Min(1e-10, opt.Tolerance * 1e-3), maxIter: Numerics.NumericTolerances.DefaultKrylovMaxIterations(m)))   // N008: the shared cap (4m + 200)
                return false; // cannot solve this step; the caller stops and reports non-convergence
        }
        else
        {
            Array.Copy(sol, dx, m);
        }

        // Fail loud on a garbage step rather than applying it (that diverges, or worse, "converges" on NaN).
        for (int k = 0; k < m; k++)
        {
            double v = dx[k];
            if (!double.IsFinite(v)) return false;
            double av = Math.Abs(v);
            if (av > maxAbs) maxAbs = av;
        }
        return true;
    }

    /// <summary>
    /// THE canonical Newton update, shared by both engines: apply step <paramref name="dx"/> to the angles of
    /// every non-slack bus (equation positions <paramref name="pPos"/>) and the magnitudes of every PQ bus
    /// (<paramref name="qPos"/>), damped by <see cref="MaxUndampedStep"/> and floored at <see cref="VmFloorPu"/>.
    /// Bus order (ascending index) and the exact arithmetic are part of the bit-identity contract.
    /// </summary>
    public static void ApplyStep(int n, int[] pPos, int[] qPos, double[] dx, double maxAbs, double[] vm, double[] va)
    {
        double damp = maxAbs > MaxUndampedStep ? MaxUndampedStep / maxAbs : 1.0;
        for (int i = 0; i < n; i++)
        {
            if (pPos[i] >= 0) va[i] += damp * dx[pPos[i]];
            if (qPos[i] >= 0) { vm[i] += damp * dx[qPos[i]]; if (vm[i] < VmFloorPu) vm[i] = VmFloorPu; }
        }
    }

    /// <summary>Largest angle (degrees) across any in-service branch's series element, net of its phase shift, that a
    /// state found by the DC-angle-start retry may have and still be reported. A root with a larger angle lies past the
    /// branch's maximum-transfer point (the far side of its P-delta curve): it satisfies the power-flow equations, but it
    /// is not a usable operating point, so the retry does not report it.</summary>
    public const double MaxRetryBranchAngleDeg = 90.0;

    /// <summary>The stall factor of <see cref="Stalled(double, double)"/>: a failed Newton run whose final mismatch is at or below this
    /// fraction of the mismatch at its own start point was still converging when the iteration cap stopped it.</summary>
    public const double RetryStallFactor = 1e-3;

    /// <summary>
    /// Whether a Newton run that did not converge failed by stalling or diverging, rather than by reaching the iteration
    /// cap while still converging: true unless its final mismatch <paramref name="finalMismatch"/> is at or below
    /// <see cref="RetryStallFactor"/> times the mismatch at its start point <paramref name="startMismatch"/> (a NaN on
    /// either side counts as stalled). Only a stalled run is retried, because <see cref="PowerFlowOptions.MaxIterations"/>
    /// is the caller's budget: a run that has cut its mismatch a thousandfold and been stopped by the cap would converge
    /// with more steps, and solving it again from another start would spend a second budget the caller never gave.
    /// <para>The factor separates the two kinds of failure by orders of magnitude. A Newton run stopped short of a root it
    /// is converging to has cut its mismatch from the start by far more than a thousandfold: on the cases where one fewer
    /// step than convergence needs is allowed (case9, case14, case118 from flat start) the ratio is 2.1e-7, 6.5e-8 and
    /// 3.4e-9. The failed solves the retry is for stay within a few times of where they began: case13659pegase from flat
    /// start ends at 0.31 of its start mismatch after 50 steps, pglib case162_ieee_dtc at 0.30, case240_pserc at 0.63 and
    /// case3_lmbd at 0.76. The line sits more than two orders of magnitude from both groups.</para>
    /// </summary>
    public static bool Stalled(double startMismatch, double finalMismatch) => !(finalMismatch <= RetryStallFactor * startMismatch);

    /// <summary>The last-step factor of <see cref="Stalled(NewtonRunEnd, double)"/>: a Newton run stopped by the iteration
    /// cap after two or more steps whose last step cut the mismatch to this fraction or less of the mismatch it started
    /// from was still converging when the cap stopped it.</summary>
    public const double RetryLastStepFactor = 0.5;

    /// <summary>How a Newton run that did not converge ended: its mismatch at its own start point, its mismatch before its
    /// last step (NaN when it took none), the steps it took and whether the iteration cap stopped it (false when a step
    /// could not be solved or was not finite).</summary>
    public readonly record struct NewtonRunEnd(double StartMismatch, double BeforeLastStepMismatch, int Steps, bool CapReached, bool Diverged = false);

    /// <summary>The divergence stop (<see cref="PowerFlowOptions.DivergeLimitPu"/>): true when <paramref name="mismatch"/>
    /// is above both the limit and the mismatch <paramref name="startMismatch"/> at the pass's starting point. False for
    /// a NaN on either side (a non-finite state has its own status) and when the limit is +Infinity (stop off).</summary>
    public static bool DivergedBeyondLimit(PowerFlowOptions opt, double startMismatch, double mismatch)
        => mismatch > Math.Max(opt.DivergeLimitPu, startMismatch);

    /// <summary>
    /// The retry's stall test (2.1.075): whether a Newton run that did not converge, ending at
    /// <paramref name="finalMismatch"/>, stalled or diverged rather than being stopped by the iteration cap while still
    /// converging. It is <see cref="Stalled(double, double)"/> on the run's start mismatch, with two more ways for a run
    /// stopped by the cap to count as still converging:
    /// <list type="bullet">
    /// <item>a cap of 0 (no step taken): the caller allowed no step, so nothing is solved again;</item>
    /// <item>two or more steps taken and the last one cut the mismatch to <see cref="RetryLastStepFactor"/> of where it
    /// started or less.</item>
    /// </list>
    /// A run of one step keeps the start-ratio test alone (its last-step ratio is its start ratio), and a run ended by a
    /// step that could not be solved is judged as before.
    /// <para>Why the last step: the start ratio alone needs a thousandfold cut, which a quadratically converging run makes
    /// only after about three steps, so a cap of 2 read as a stall: case9 from flat start (1.63, 0.1875, 2.15e-3 pu) was
    /// retried at MaxIterations 2 and, with Tolerance 1e-4, reported converged after four steps against a budget of two.
    /// Its last step cut the mismatch 87-fold (ratio 0.011). The failed solves the retry is for barely move on their
    /// last step: from flat start at 50 steps the ratio is 0.957 on case13659pegase, 0.763 on pglib case162_ieee_dtc (it
    /// alternates between 3.37 and 2.57 pu; the other half of the cycle is above 1), 0.999 on case240_pserc and 1.014 on
    /// case3_lmbd, all at least 1.5 times the factor.</para>
    /// </summary>
    public static bool Stalled(NewtonRunEnd run, double finalMismatch)
    {
        if (run.CapReached && run.Steps == 0) return false;
        if (!Stalled(run.StartMismatch, finalMismatch)) return false;
        if (run.CapReached && run.Steps >= 2 && finalMismatch <= RetryLastStepFactor * run.BeforeLastStepMismatch) return false;
        return true;
    }

    /// <summary>
    /// The automatic retry shared by both engines. <paramref name="attempt"/> runs one complete solve (Q-limit loop
    /// included) with the given options, from the ordinary start (<c>false</c>) or from the DC-angle start
    /// (<c>true</c>, see <see cref="TrySeedDcAngles"/>), and returns its result (null when the DC-angle start cannot be
    /// formed), whether its last Newton run failed to converge, how that run ended (<see cref="NewtonRunEnd"/>, for
    /// <see cref="Stalled(NewtonRunEnd, double)"/>), and the engine's per-solve state to restore.
    ///
    /// <para>The ordinary solve runs first, exactly as before, and is returned untouched whenever it converges, so every
    /// case that converged before gives the same bits. Only when its Newton iteration did not converge (not when the
    /// Q-limit pass cap stopped it), and only when that run stalled or diverged (<see cref="Stalled(NewtonRunEnd, double)"/>: not when the
    /// iteration cap stopped a run that was still converging) and <see cref="PowerFlowOptions.RetryFromDcStart"/> is on,
    /// is the case solved again (never when <see cref="PowerFlowOptions.MaxIterations"/> is 1 or less: one step is no evidence of a
    /// stall, a cap-1 solve is typically a warm start, and a DC-angle restart would exceed the cap and discard it): the same Newton iteration and step rule, the same options
    /// and voltage magnitudes, with the bus angles started from the DC power flow instead, and without a trace (so a
    /// caller's <see cref="PowerFlowOptions.Trace"/> always holds the ordinary attempt: after a converged retry it
    /// describes the failed first solve, not the reported state). A
    /// converged retry whose largest branch angle is within <see cref="MaxRetryBranchAngleDeg"/> is returned; otherwise
    /// the ordinary solve's result is returned, its numbers unchanged, with a note saying what the retry did.</para>
    /// </summary>
    public static PowerFlowResult SolveWithRetry(PowerFlowOptions opt, GridModel model, Func<int, int> indexOf,
        Func<PowerFlowOptions, bool, (PowerFlowResult? Result, bool NewtonFailed, NewtonRunEnd RunEnd, object? State)> attempt,
        Action<object?> restoreFirst)
    {
        (PowerFlowResult? first, bool newtonFailed, NewtonRunEnd runEnd, object? firstState) = attempt(opt, false);
        if (first!.Converged || !newtonFailed || !opt.RetryFromDcStart || opt.MaxIterations <= 1 || !Stalled(runEnd, first.MaxMismatch))
            return first;

        (PowerFlowResult? retry, _, _, _) = attempt(opt with { Trace = null }, true);
        string firstText = FormattableString.Invariant($"{first.Iterations} iteration(s), mismatch {first.MaxMismatch:E2} pu");
        const string what = "the automatic retry from a DC power-flow angle start";
        if (retry is null)
        {
            restoreFirst(firstState);
            first.NewtonRetry = NewtonRetryOutcome.Unavailable;
            first.NewtonRetryNote = "Newton did not converge; " + what + " was not run (it needs one slack bus and a DC "
                + "model that forms a single island).";
            return first;
        }
        if (retry.Converged)
        {
            (double angle, int from, int to) = MaxBranchAngleDeg(model, indexOf, retry.VaDeg);
            if (angle <= MaxRetryBranchAngleDeg)
            {
                retry.NewtonRetry = NewtonRetryOutcome.Converged;
                retry.NewtonRetryNote = "Newton from the ordinary start did not converge (" + firstText + "); converged on "
                    + what + FormattableString.Invariant($" (largest branch angle {angle:F1} deg).");
                return retry;
            }
            restoreFirst(firstState);
            first.NewtonRetry = NewtonRetryOutcome.Rejected;
            first.NewtonRetryNote = "Newton did not converge; " + what + FormattableString.Invariant(
                $" reached a root with {angle:F1} deg across branch {from}-{to}, beyond the {MaxRetryBranchAngleDeg:F0} deg ")
                + "maximum-transfer angle, which is not a usable operating point, so it is not reported.";
            return first;
        }
        restoreFirst(firstState);
        first.NewtonRetry = NewtonRetryOutcome.DidNotConverge;
        first.NewtonRetryNote = "Newton did not converge; " + what + FormattableString.Invariant(
            $" was also tried and did not converge ({retry.Iterations} iteration(s), mismatch {retry.MaxMismatch:E2} pu).");
        return first;
    }

    /// <summary>
    /// Replaces the start angles of every non-slack bus in <paramref name="spec"/> with the DC power flow's
    /// (<see cref="Analysis.DcPowerFlow"/> on the reactance-only legacy view of the model, B33: every tap 1, every phase
    /// shift 0 and every Gs 0, so the retry's start point, and with it which retries converge, is what it always was),
    /// offset by the slack
    /// bus's own start angle. Each DC angle is first reduced to [-180, 180] degrees: the AC equations depend on angles
    /// only through their sines and cosines, so this is the same start point, and a lossless DC model that must push a
    /// large imbalance through the slack's connection (case13659pegase: about 720 degrees) does not leave the reported
    /// angles whole turns away from their usual range. Voltage magnitudes are left as the ordinary start set them. Returns false, changing
    /// nothing, unless the case has exactly one slack bus and its DC model is a single island referenced at that bus,
    /// or when the DC model cannot be formed (singular B').
    /// </summary>
    public static bool TrySeedDcAngles(GridModel model, BusSpec spec, Func<int, int> indexOf)
    {
        int n = spec.Type0.Length, slack = -1, slacks = 0;
        for (int i = 0; i < n; i++) if (spec.Type0[i] == BusType.Slack) { slack = i; slacks++; }
        if (slacks != 1) return false;
        Analysis.DcPowerFlowResult dc;
        try { dc = Analysis.DcPowerFlow.Solve(Analysis.DcDemand.LegacyView(model)); }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }   // NUM-08: a factor with a non-finite entry (the sparse LU's refusal)
        if (dc.Islands.Count != 1 || indexOf(dc.Islands[0].ReferenceBusId) != slack) return false;
        double va0 = spec.Va[slack];
        for (int k = 0; k < dc.BusIds.Count; k++)
        {
            int i = indexOf(dc.BusIds[k]);
            if (i != slack) spec.Va[i] = va0 + Math.IEEERemainder(dc.VaDeg[k], 360.0) * Math.PI / 180.0;
        }
        return true;
    }

    /// <summary>Bus id to solver index: model order, as both engines number buses.</summary>
    public static Func<int, int> ModelIndex(GridModel model)
    {
        var index = new Dictionary<int, int>(model.BusCount);
        for (int i = 0; i < model.BusCount; i++) index[model.Buses[i].Id] = i;
        return id => index[id];
    }

    /// <summary>Largest angle (degrees, wrapped to [-180, 180]) across the series element of any in-service branch,
    /// net of its phase shift (<c>theta_from - shift - theta_to</c>), with that branch's end bus ids.</summary>
    public static (double AngleDeg, int From, int To) MaxBranchAngleDeg(GridModel model, Func<int, int> indexOf, double[] vaDeg)
    {
        double worst = 0; int from = 0, to = 0;
        foreach (Branch br in model.Branches)
        {
            if (!br.InService) continue;
            double d = Math.Abs(Math.IEEERemainder(vaDeg[indexOf(br.From)] - br.PhaseShiftDeg - vaDeg[indexOf(br.To)], 360.0));
            if (d > worst) { worst = d; from = br.From; to = br.To; }
        }
        return (worst, from, to);
    }

    /// <summary>Equation/unknown positions for one Q-limit pass: the P equation (angle unknown) of every
    /// non-slack bus in ascending bus order, then the Q equation (magnitude unknown) of every PQ bus in
    /// ascending bus order. Returns the system size m. Both engines number the system this way, which is
    /// what lets them share one Jacobian sparsity pattern and one linear solve.</summary>
    public static int EquationPositions(BusType[] type, int[] pPos, int[] qPos)
    {
        int n = type.Length;
        Array.Fill(pPos, -1);
        Array.Fill(qPos, -1);
        int m = 0;
        for (int i = 0; i < n; i++) if (type[i] != BusType.Slack) pPos[i] = m++;
        for (int i = 0; i < n; i++) if (type[i] == BusType.Pq) qPos[i] = m++;
        return m;
    }

    /// <summary>The Q-limit outer-loop pass cap, validated: at least one pass is needed to solve anything (a cap
    /// of 0 used to skip the solve entirely and assemble the start point as the result).</summary>
    public static int QLimitPasses(PowerFlowOptions opt)
    {
        if (opt.MaxQLimitPasses < 1)
            throw new ArgumentOutOfRangeException(nameof(opt), opt.MaxQLimitPasses,
                "PowerFlowOptions.MaxQLimitPasses must be at least 1 when EnforceQLimits is on.");
        return opt.MaxQLimitPasses;
    }

    /// <summary>Per-bus aggregates and start values needed to drive a Newton solve.</summary>
    public sealed class BusSpec
    {
        public BusSpec(int n)
        {
            Type0 = new BusType[n];
            Vm = new double[n];
            Va = new double[n];
            Pspec = new double[n];
            Qspec = new double[n];
            Qd = new double[n];
            Pd = new double[n];
            Zip = new ZipLoad?[n];
            QMinBus = new double[n];
            QMaxBus = new double[n];
            Vg = new double[n];
        }

        /// <summary>Original (pre-outer-loop) bus types.</summary>
        public BusType[] Type0 { get; }
        /// <summary>Voltage magnitudes (pu), seeded from generator setpoints / flat / warm start.</summary>
        public double[] Vm { get; }
        /// <summary>Voltage angles (radians).</summary>
        public double[] Va { get; }
        /// <summary>Specified real-power injection (pu).</summary>
        public double[] Pspec { get; }
        /// <summary>Specified reactive-power injection (pu).</summary>
        public double[] Qspec { get; }
        /// <summary>Reactive load per bus (MVAr), retained for Q-limit recovery.</summary>
        public double[] Qd { get; }
        /// <summary>Real load per bus (MW), retained for the voltage-dependent (ZIP) load correction.</summary>
        public double[] Pd { get; }
        /// <summary>Per-bus voltage-dependent load model (null = constant power).</summary>
        public ZipLoad?[] Zip { get; }
        /// <summary>True when at least one bus carries a voltage-varying ZIP load - the gate that keeps the
        /// constant-power path (every existing case) on exactly the historical code.</summary>
        public bool HasZip { get; set; }
        /// <summary>Aggregate generator Qmin per bus (MVAr).</summary>
        public double[] QMinBus { get; }
        /// <summary>Aggregate generator Qmax per bus (MVAr).</summary>
        public double[] QMaxBus { get; }
        /// <summary>Generator voltage setpoint per bus (pu); used to restore Vm on a PQ-&gt;PV revert.</summary>
        public double[] Vg { get; }
    }

    /// <summary>The voltage-dependent (ZIP) load DEVIATION from nominal at bus <paramref name="i"/>, in p.u.
    /// on the system base: <c>(Pload(V) - Pd)/base</c>, <c>(Qload(V) - Qd)/base</c>. These are subtracted from
    /// the P/Q mismatch. Zero at V = 1 and for any constant-power bus (Zip == null).</summary>
    public static (double DP, double DQ) ZipDeviationPu(BusSpec spec, int i, double vm, double baseMva)
    {
        ZipLoad? zip = spec.Zip[i];
        if (zip is null) return (0.0, 0.0);
        return (spec.Pd[i] * (zip.PMultiplier(vm) - 1.0) / baseMva,
                spec.Qd[i] * (zip.QMultiplier(vm) - 1.0) / baseMva);
    }

    /// <summary>The ZIP load's contribution to the Jacobian diagonal at bus <paramref name="i"/>:
    /// <c>d(Pload/base)/dV</c> adds to N_ii (dP/dV), <c>d(Qload/base)/dV</c> adds to L_ii (dQ/dV). Zero for a
    /// constant-power bus, so the Jacobian is unchanged unless a bus genuinely varies with voltage.</summary>
    public static (double DPdV, double DQdV) ZipJacobianDiagPu(BusSpec spec, int i, double vm, double baseMva)
    {
        ZipLoad? zip = spec.Zip[i];
        if (zip is null) return (0.0, 0.0);
        return (spec.Pd[i] * zip.DPMultiplier(vm) / baseMva,
                spec.Qd[i] * zip.DQMultiplier(vm) / baseMva);
    }

    /// <summary>Which Q-limit a bus was pinned at when it was switched PV-&gt;PQ (for revert bookkeeping).</summary>
    public enum QPin
    {
        /// <summary>Not pinned by the outer loop (never converted, or reverted).</summary>
        None = 0,
        /// <summary>Pinned at aggregate Qmax (over-excited limit).</summary>
        Max = 1,
        /// <summary>Pinned at aggregate Qmin (under-excited limit).</summary>
        Min = -1,
        /// <summary>Pinned at a fixed Q set point, with no reactive range for voltage control.</summary>
        Fixed = 2,
    }

    /// <summary>
    /// Aggregates generators and loads onto buses and seeds the start point. The
    /// <paramref name="indexOf"/> map resolves a bus id to its 0-based solver index
    /// (dense passes <c>YBus.IndexOf</c>, sparse passes its own dictionary lookup).
    /// </summary>
    public static BusSpec BuildBusSpec(GridModel model, int n, Func<int, int> indexOf, PowerFlowOptions opt)
    {
        var spec = new BusSpec(n);

        var pgByBus = new double[n];
        var qgByBus = new double[n];
        var vgByBus = new double[n];
        var hasGen = new bool[n];
        foreach (Generator g in model.Generators)
        {
            int i = indexOf(g.Bus);
            pgByBus[i] += g.Pg;
            qgByBus[i] += g.Qg;
            spec.QMinBus[i] += g.Qmin;
            spec.QMaxBus[i] += g.Qmax;
            vgByBus[i] = g.Vg;   // the shared setpoint rule (VoltageSetpoint): the last generator at the bus wins
            hasGen[i] = true;
        }

        double @base = model.BaseMva;
        for (int i = 0; i < n; i++)
        {
            Bus bus = model.Buses[i];
            // A bus typed PV with no generator on it has nothing to hold its voltage: solve it as PQ (R283, October
            // 2026), as MATPOWER's bustypes() and the backward/forward sweep already do. Left as PV it was held at
            // its stored Vm with unlimited reactive power (a phantom generator) when Q limits were off, and with
            // them on it was pinned at Qmin = Qmax = 0 and could then be "reverted" to PV with Vm = Vg = 0, a
            // zero-voltage bus that made the next solve non-finite.
            spec.Type0[i] = bus.Type == BusType.Pv && !hasGen[i] ? BusType.Pq : bus.Type;
            bool vc = spec.Type0[i] is BusType.Slack or BusType.Pv;
            spec.Vg[i] = vgByBus[i];
            // GR-046: a slack bus's voltage magnitude is a specification, like its angle two lines down, so a slack
            // with no generator holds its stored Vm whatever FlatStart says (as the backward/forward sweep always did).
            // It used to take 1.0 under FlatStart, so the same model solved to two different states by start option.
            spec.Vm[i] = vc && hasGen[i] ? vgByBus[i]
                       : spec.Type0[i] == BusType.Slack ? bus.Vm
                       : opt.FlatStart ? 1.0 : bus.Vm;
            if (spec.Type0[i] == BusType.Slack && !hasGen[i] && !(bus.Vm > 0))
                throw new InvalidOperationException(
                    $"Bus {bus.Id} is a slack bus with no generator and a stored Vm of {bus.Vm} pu: its stored Vm is its voltage set point and must be above 0 (GR-046).");
            spec.Va[i] = bus.Type == BusType.Slack ? bus.VaDeg * Math.PI / 180.0
                       : opt.FlatStart ? 0.0 : bus.VaDeg * Math.PI / 180.0;
            spec.Qd[i] = bus.Qd;
            spec.Pd[i] = bus.Pd;
            // Pspec/Qspec hold the NOMINAL net injection (generation minus 1.0-pu load), exactly as before.
            // A voltage-varying ZIP load is applied as a deviation from nominal in the solver (zero at V=1
            // and identically zero for constant-power buses), so this stays bit-for-bit unchanged.
            spec.Pspec[i] = (pgByBus[i] - bus.Pd) / @base;
            spec.Qspec[i] = (qgByBus[i] - bus.Qd) / @base;
            if (bus.Zip is { VariesWithVoltage: true } zip) { spec.Zip[i] = zip; spec.HasZip = true; }
        }

        return spec;
    }

    /// <summary>
    /// One pass of the reactive-power outer loop.
    ///
    /// <para><b>Forward (always, unchanged):</b> for each bus that started as PV and is still PV,
    /// if the generators' reactive output has crossed a Q-limit, pin the output at the limit and
    /// release the bus to PQ (its <paramref name="qspec"/> is fixed at the limit). The limit it was
    /// pinned at is recorded in <paramref name="pinned"/>.</para>
    ///
    /// <para><b>Revert (opt-in, <paramref name="revert"/> = true):</b> a bus already switched to PQ
    /// is put back to PV when the pinned reactive output is no longer the binding constraint  -
    /// detected from the solved voltage overshooting the setpoint. A gen pinned at <b>Qmax</b> is
    /// injecting the maximum reactive it can; if that is <em>more</em> than needed to hold the
    /// setpoint the extra VARs push the bus voltage <em>above</em> <paramref name="vg"/>, so
    /// <c>Vm &gt; Vg</c> means the max limit is not actually binding and the bus should hold its
    /// setpoint again (revert to PV, restore Vm = Vg). Symmetrically a gen pinned at <b>Qmin</b>
    /// that leaves <c>Vm &lt; Vg</c> is absorbing more than needed and reverts.</para>
    ///
    /// <para>Note: this is the physically-consistent direction for the standard polar NR equations
    /// used here (more injected Q raises local voltage). It is the inverse of the wording in some
    /// informal descriptions that phrase the trigger as "the bus still wants more VARs" - a bus
    /// that wants more VARs while pinned at Qmax is correctly limited and must stay PQ, otherwise
    /// reverting it would let Q run past the enforced limit.</para>
    ///
    /// <para><b>Anti-oscillation:</b> a bus may be reverted at most once per solve
    /// (<paramref name="revertCount"/> capped at 1). If a reverted bus re-violates its limit the
    /// forward rule simply re-pins it and it then stays pinned  -  so the outer loop is guaranteed
    /// to terminate (bounded also by <see cref="PowerFlowOptions.MaxQLimitPasses"/>), and the final
    /// state always respects the enforced limits.</para>
    ///
    /// Returns whether any bus switched, so the caller knows to re-solve.
    /// </summary>
    public static bool ApplyQLimits(
        int n, BusType[] type0, BusType[] effType,
        double[] q, double[] qd, double[] qMinBus, double[] qMaxBus, double[] qspec, double @base,
        double[] vm, double[] vg, QPin[] pinned, int[] revertCount, bool revert, ZipLoad?[]? zip = null)
    {
        bool changed = false;
        for (int i = 0; i < n; i++)
        {
            if (type0[i] != BusType.Pv) continue;

            if (effType[i] == BusType.Pv)
            {
                // Reactive the generators are producing: the net injection plus the load ACTUALLY drawn at the
                // solved voltage (R065). For a constant-power bus that is exactly qd[i], as it always was; a
                // voltage-dependent ZIP load draws Qd*QMultiplier(V), and measuring against the nominal Qd
                // mis-read the generators' output by Qd*(QMultiplier(V)-1).
                double qGen = q[i] * @base + LoadAtVoltage.QMvar(qd[i], zip?[i], vm[i]);
                if (qGen > qMaxBus[i] + QLimitTolMva)
                {
                    effType[i] = BusType.Pq;
                    qspec[i] = (qMaxBus[i] - qd[i]) / @base;
                    pinned[i] = qMinBus[i] == qMaxBus[i] ? QPin.Fixed : QPin.Max;
                    changed = true;
                }
                else if (qGen < qMinBus[i] - QLimitTolMva)
                {
                    effType[i] = BusType.Pq;
                    qspec[i] = (qMinBus[i] - qd[i]) / @base;
                    pinned[i] = qMinBus[i] == qMaxBus[i] ? QPin.Fixed : QPin.Min;
                    changed = true;
                }
            }
            else if (revert)
            {
                // Pinned-PQ bus: revert to PV if its solved voltage shows the limit isn't binding.
                if (TryRevertPin(i, effType, vm, vg, pinned, revertCount)) changed = true;
            }
        }
        return changed;
    }

    /// <summary>The revert rule of <see cref="ApplyQLimits"/> for one bus, shared with <see cref="RevertBrokenPins"/>:
    /// a bus pinned at Qmax whose solved voltage is above its set point (or at Qmin and below it), by more than
    /// <see cref="RevertVoltTolPu"/>, goes back to PV at its set point, at most once per solve.</summary>
    private static bool TryRevertPin(int i, BusType[] effType, double[] vm, double[] vg, QPin[] pinned, int[] revertCount)
    {
        // Equal bounds prescribe Q regardless of voltage. Switching such a bus back to PV
        // would impose a voltage set point without a reactive degree of freedom.
        if (pinned[i] is QPin.None or QPin.Fixed || revertCount[i] >= 1) return false;
        bool revertMax = pinned[i] == QPin.Max && vm[i] > vg[i] + RevertVoltTolPu;
        bool revertMin = pinned[i] == QPin.Min && vm[i] < vg[i] - RevertVoltTolPu;
        if (!(revertMax || revertMin)) return false;
        effType[i] = BusType.Pv;
        vm[i] = vg[i];      // re-impose the voltage setpoint as the start point
        pinned[i] = QPin.None;
        revertCount[i]++;
        return true;
    }

    /// <summary>
    /// Bug store #159 (found on GDA japan-east-spine-500-154-r1 with the 2.1.000 binary): the PV/PQ complementarity
    /// check that runs even with <see cref="PowerFlowOptions.RevertQLimits"/> off, once the forward rule of
    /// <see cref="ApplyQLimits"/> has nothing left to pin. A PV bus pinned at a reactive limit must have its voltage on
    /// the side of the set point that limit implies: pinned at Qmin (absorbing all it can) the voltage is at or ABOVE the
    /// set point, pinned at Qmax at or BELOW it. A pinned bus on the wrong side is absorbing (or producing) more than its
    /// set point needs, so the limit is not binding and the state is not a solution of the PV/PQ problem: the AVR would
    /// back off and hold the set point. A flat start could end there with no way back, because the one-way switching
    /// never reconsidered a pinned bus (on that case: 28 unit buses held at Qmin with V 0.93 to 0.96 pu against a 1.02 pu
    /// set point, losses 2579.184 MW, where the consistent solution has no violation and losses 2507.282 MW). Each such
    /// bus is put back to PV at its set point (the same rule and the same once-per-solve guard as the opt-in revert, so
    /// the outer loop still terminates within <see cref="PowerFlowOptions.MaxQLimitPasses"/>), and the caller solves
    /// again. A solve whose final state already respects complementarity never reaches a revert, so its numbers are
    /// bit for bit as before; only states that broke it change, towards the consistent solution.
    /// </summary>
    public static bool RevertBrokenPins(int n, BusType[] type0, BusType[] effType, double[] vm, double[] vg,
        QPin[] pinned, int[] revertCount)
    {
        bool changed = false;
        for (int i = 0; i < n; i++)
        {
            if (type0[i] != BusType.Pv || effType[i] != BusType.Pq) continue;
            if (TryRevertPin(i, effType, vm, vg, pinned, revertCount)) changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Slack-generator reactive diagnostic. The slack bus's reactive injection is whatever the
    /// network needs and is never limited during the solve, so it can silently exceed the
    /// aggregate Qmin/Qmax of the machines nominally sitting on it. This reports that condition
    /// without touching the solution. Both engines call it after EVERY solve, converged or not, so on a
    /// non-converged solve the note describes the last iterate, not a solution; read it alongside the status  -  <b>reassigning the slack /
    /// distributed-slack is deliberately out of scope</b>. Returns a human-readable note when the
    /// aggregate limit is breached, else <c>null</c>.
    /// </summary>
    public static string? DiagnoseSlackQ(
        int n, BusType[] type0, double[] q, double[] qd, double[] qMinBus, double[] qMaxBus, double @base,
        double[]? vm = null, ZipLoad?[]? zip = null, IReadOnlyList<Bus>? buses = null)
    {
        if (zip is not null && vm is null)
            throw new ArgumentException("DiagnoseSlackQ needs the solved voltages to evaluate a ZIP load.", nameof(vm));
        // NUM-07: the note names the bus id (the 0-based position was printed as the bus number) when the buses are given,
        // and lists every slack that breaches its limits, not only the first (one slack per island).
        List<string>? notes = null;
        for (int i = 0; i < n; i++)
        {
            if (type0[i] != BusType.Slack) continue;
            // Only meaningful if machines with real limits sit on the slack bus.
            double qMin = qMinBus[i], qMax = qMaxBus[i];
            if (qMin == 0 && qMax == 0) continue;
            // Reactive the slack machines are producing (load at the solved voltage, R065; exactly qd[i] for a
            // constant-power bus).
            double qGen = q[i] * @base + (zip is null ? qd[i] : LoadAtVoltage.QMvar(qd[i], zip[i], vm![i]));
            int shown = buses is not null && i < buses.Count ? buses[i].Id : i;
            if (qGen > qMax + QLimitTolMva)
                (notes ??= []).Add(FormattableString.Invariant($"Slack bus {shown}: reactive output {qGen:F2} MVAr exceeds aggregate Qmax {qMax:F2} MVAr."));
            else if (qGen < qMin - QLimitTolMva)
                (notes ??= []).Add(FormattableString.Invariant($"Slack bus {shown}: reactive output {qGen:F2} MVAr below aggregate Qmin {qMin:F2} MVAr."));
        }
        return notes is null ? null : string.Join(" ", notes);
    }

    /// <summary>
    /// Assembles the final result from a solved point. The per-unit injections
    /// <paramref name="p"/>/<paramref name="q"/> must already have been recomputed by the
    /// caller's backend at the converged voltages. <paramref name="indexOf"/> resolves bus
    /// ids for the line-flow calculation. <paramref name="solvedTypes"/> (N071) is the bus types the Newton solve ended
    /// with, indexed like <paramref name="vm"/> (model order); copied into <see cref="PowerFlowResult.SolvedBusTypes"/>.
    /// Null (the estimation projection) leaves that property null. It changes no number.
    /// </summary>
    public static PowerFlowResult AssembleResult(
        GridModel model, int n, double[] vm, double[] va, double[] p, double[] q, double @base,
        bool converged, int totalIters, double maxMis, Func<int, int> indexOf, BusType[]? solvedTypes = null,
        bool diverged = false)
    {
        var vaDeg = new double[n];
        var pInj = new double[n];
        var qInj = new double[n];
        double lossP = 0, lossQ = 0;
        bool finite = double.IsFinite(maxMis);
        for (int i = 0; i < n; i++)
        {
            vaDeg[i] = va[i] * 180.0 / Math.PI;
            pInj[i] = p[i] * @base;
            qInj[i] = q[i] * @base;
            lossP += pInj[i];
            lossQ += qInj[i];
            finite &= double.IsFinite(vm[i]) & double.IsFinite(va[i]) & double.IsFinite(pInj[i]) & double.IsFinite(qInj[i]);
        }
        // #1166: the loss totals and the branch flows are published with the status too, so they must be finite for it to
        // read Converged (finite bus values can overflow in the sums, and a tiny rating makes an infinite loading). The flows
        // are the same computation as before, only made earlier; a finite result keeps every number and its status. Only a
        // result that would read Converged is affected (a stopped solve keeps its MaxIterations / Diverged status).
        IReadOnlyList<LineFlow> lineFlows = ComputeLineFlows(model, indexOf, vm, va);
        bool aggregatesFinite = double.IsFinite(lossP) & double.IsFinite(lossQ);
        foreach (LineFlow lf in lineFlows)
            aggregatesFinite &= double.IsFinite(lf.PFromMw) & double.IsFinite(lf.QFromMvar) & double.IsFinite(lf.PToMw) & double.IsFinite(lf.QToMvar)
                & double.IsFinite(lf.PLossMw) & double.IsFinite(lf.QLossMvar) & double.IsFinite(lf.LoadingPercent);

        // A non-finite state can never be "converged": a NaN mismatch fails the `< tol` test in the loop, but
        // guard here too so a stale/underflowed mismatch can't smuggle a NaN solution out as a good answer.
        PowerFlowStatus status = !finite || (converged && !aggregatesFinite) ? PowerFlowStatus.NonFinite
                               : converged ? PowerFlowStatus.Converged
                               : diverged ? PowerFlowStatus.Diverged
                               : PowerFlowStatus.MaxIterations;
        bool trustworthy = status == PowerFlowStatus.Converged;

        return new PowerFlowResult
        {
            Converged = trustworthy,
            Status = status,
            Iterations = totalIters,
            MaxMismatch = maxMis,
            BusIds = model.Buses.Select(b => b.Id).ToArray(),
            Vm = vm,
            VaDeg = vaDeg,
            PInjMw = pInj,
            QInjMvar = qInj,
            TotalLossMw = lossP,
            TotalLossMvar = lossQ,
            LineFlows = lineFlows,
            SolvedBusTypes = solvedTypes is null ? null : (BusType[])solvedTypes.Clone(),
        };
    }

    /// <summary>
    /// Per-branch complex power flows and loading, computed from the pi-model admittances.
    /// Identical for both backends; only the bus-id resolution differs, via <paramref name="indexOf"/>.
    /// </summary>
    public static IReadOnlyList<LineFlow> ComputeLineFlows(GridModel model, Func<int, int> indexOf, double[] vm, double[] va)
    {
        var flows = new List<LineFlow>(model.Branches.Count);
        foreach (Branch br in model.Branches)
        {
            if (!br.InService)
            {
                // Out of service: carries no flow, but keep the entry so LineFlows stays index-aligned with Branches.
                flows.Add(new LineFlow(br.From, br.To, 0, 0, 0, 0, 0, 0, br.Name ?? "", br.RateAMva, 0));
                continue;
            }
            int f = indexOf(br.From);
            int t = indexOf(br.To);

            Complex vf = DetMath.FromPolar(vm[f], va[f]);
            Complex vt = DetMath.FromPolar(vm[t], va[t]);

            BranchStamp s = AdmittanceStamp.Branch(br.R, br.X, br.B, br.TapRatio, br.PhaseShiftDeg);

            Complex iF = s.Yff * vf + s.Yft * vt;
            Complex iT = s.Ytf * vf + s.Ytt * vt;
            Complex sF = vf * Complex.Conjugate(iF) * model.BaseMva;
            Complex sT = vt * Complex.Conjugate(iT) * model.BaseMva;

            double mva = Math.Max(sF.Magnitude, sT.Magnitude);
            double loading = br.RateAMva > 0 ? mva / br.RateAMva * 100.0 : 0.0;

            flows.Add(new LineFlow(
                br.From, br.To,
                sF.Real, sF.Imaginary,
                sT.Real, sT.Imaginary,
                sF.Real + sT.Real, sF.Imaginary + sT.Imaginary,
                br.Name ?? "", br.RateAMva, loading));
        }
        return flows;
    }
}
