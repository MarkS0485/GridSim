using System;

namespace GridSim.Core.Dynamics.Models.Adaptive;

/// <summary>A located event: the bracket <c>[Low, High]</c> that contains the crossing, and the bisections used.</summary>
public readonly record struct LocatedEvent(double LowSeconds, double HighSeconds, int Bisections)
{
    /// <summary>The time the event is applied at: the high end of the bracket, so the crossing has certainly happened and the
    /// error is at most the bracket width (never early).</summary>
    public double AppliedSeconds => HighSeconds;
}

/// <summary>
/// RC4 R4-14: locates the time at which a condition first holds inside one accepted step, by bisection to a stated
/// time tolerance. The caller supplies <c>holdsAt(t)</c>, which must be a pure function of <c>t</c> within the step
/// (the relay-in-loop engine evaluates it by re-integrating from the step start with the step's frozen modes). The
/// number of bisections depends only on the bracket and the tolerance (and the condition's own answers), so the
/// location is deterministic.
/// </summary>
public static class EventLocator
{
    /// <summary>Bisect <c>[t0, t1]</c> (the condition is false at <paramref name="t0"/> and true at <paramref name="t1"/>)
    /// until the bracket is no wider than <paramref name="toleranceSeconds"/>.
    /// <para>#647 (deferred decision D2, 2026-12-06): the bisection used to stop after 200 halvings and return whatever
    /// bracket it had, so a tolerance finer than 2^-200 of the bracket came back unmet and was published as located. There
    /// is no count cap now: it halves until the bracket meets the tolerance (each halving shrinks the bracket, so it ends
    /// within about 2,100 halvings of any finite double bracket). A tolerance finer than the spacing of doubles at the event
    /// time cannot be met; when the bracket can no longer be halved and is still too wide, the call throws
    /// <see cref="ArgumentOutOfRangeException"/> naming the tolerance, rather than return a wider bracket than asked.
    /// Every bracket that met its tolerance within 200 halvings is located exactly as before.</para></summary>
    public static LocatedEvent Locate(double t0, double t1, double toleranceSeconds, Func<double, bool> holdsAt)
    {
        ArgumentNullException.ThrowIfNull(holdsAt);
        if (!(toleranceSeconds > 0.0) || !double.IsFinite(toleranceSeconds))
            throw new ArgumentOutOfRangeException(nameof(toleranceSeconds), toleranceSeconds, "The event time tolerance must be positive and finite.");
        if (!(t1 > t0) || !double.IsFinite(t0) || !double.IsFinite(t1))
            throw new ArgumentException("The bracket must be finite with t1 > t0.");
        double lo = t0, hi = t1;
        int n = 0;
        while (hi - lo > toleranceSeconds)
        {
            double mid = lo + 0.5 * (hi - lo);
            if (!(mid > lo) || !(mid < hi))   // the bracket cannot be halved in double precision
                throw new ArgumentOutOfRangeException(nameof(toleranceSeconds), toleranceSeconds,
                    FormattableString.Invariant($"The event time tolerance {toleranceSeconds:R} s is finer than double precision can resolve at t = {lo:R} s (the bracket [{lo:R}, {hi:R}] cannot be halved); give a tolerance of at least {hi - lo:R} s."));
            if (holdsAt(mid)) hi = mid; else lo = mid;
            n++;
        }
        return new LocatedEvent(lo, hi, n);
    }
}
