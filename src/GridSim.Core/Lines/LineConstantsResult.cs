using System.Numerics;

namespace GridSim.Core.Lines;

/// <summary>Sequence-domain constants of a three-phase line (per km).</summary>
public sealed record SequenceConstants(Complex Z1, Complex Z0, double C1FaradPerKm, double C0FaradPerKm);

/// <summary>
/// Every stage of the line-constants calculation is kept, in the order of the defined sequence: primitive Z and P over all
/// conductors, then the Kron-reduced phase Z and C, then the transposition average, then the sequence constants.
/// Units: impedance ohm/km, potential coefficient km/F (P), capacitance F/km.
/// </summary>
public sealed record LineConstantsResult(
    string Method,
    string Schema,
    double FrequencyHz,
    double EarthResistivityOhmM,
    IReadOnlyList<string> AllConductors,
    IReadOnlyList<string> PhaseConductors,
    Complex[,] PrimitiveZ,
    double[,] PrimitiveP,
    Complex[,] PhaseZ,
    double[,] PhaseC,
    Complex[,] TransposedZ,
    double[,] TransposedC,
    SequenceConstants? Sequence,
    string? SequenceNote,
    double IntegralTailBound)
{
    /// <summary>
    /// Positive-sequence R, X and B in per unit on a stated base for a line of <paramref name="lengthKm"/>:
    /// Zbase = kV^2 / MVA; B = w C1 length Zbase. Refuses if there is no sequence result.
    /// </summary>
    public (double R, double X, double B) PositiveSequencePerUnit(double lengthKm, double baseKv, double baseMva)
    {
        // dynamics2-018 (#311): no sequence result is a domain refusal (the geometry has no sequence reduction), marked so
        // the emt3 and line-constants verbs report it as an input error. Type and message unchanged.
        if (Sequence is null) throw GridSim.Core.Diagnostics.DomainRefusal.Mark(new InvalidOperationException(SequenceNote ?? "No sequence constants."));
        if (!(lengthKm > 0 && baseKv > 0 && baseMva > 0)) throw new ArgumentOutOfRangeException(nameof(lengthKm), "Length, base voltage and base power must be positive.");
        // #921: +infinity passed the sign test (an infinite length or base gave infinite or zero per-unit values).
        if (!(double.IsFinite(lengthKm) && double.IsFinite(baseKv) && double.IsFinite(baseMva)))
            throw new ArgumentOutOfRangeException(nameof(lengthKm), "Length, base voltage and base power must be finite.");
        double zb = baseKv * baseKv / baseMva;
        double w = 2.0 * Math.PI * FrequencyHz;
        (double R, double X, double B) pu = (Sequence.Z1.Real * lengthKm / zb, Sequence.Z1.Imaginary * lengthKm / zb, w * Sequence.C1FaradPerKm * lengthKm * zb);
        if (!(double.IsFinite(pu.R) && double.IsFinite(pu.X) && double.IsFinite(pu.B)))
            throw new ArgumentOutOfRangeException(nameof(lengthKm), "The per-unit values overflow or vanish to a non-finite number at this length and base.");
        return pu;
    }
}
