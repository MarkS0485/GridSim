namespace GridSim.Core.Abstractions;

/// <summary>
/// The arithmetic-precision tier of a solver or backend: what its numbers may be used for, and how far they can be
/// trusted. GridSim's identity is bit-for-bit determinism, so the tiers state exactly where that guarantee holds and
/// what replaces it where it does not. Tiers are ordered by how much of the guarantee is given up, not by speed.
/// <para>See technical chapter 48 (precision tiers) for the workload-to-tier table.</para>
/// </summary>
public enum PrecisionTier
{
    /// <summary>
    /// <b>Tier A - canonical.</b> FP64 with no fused multiply-add and the CPU's own operation order (and, on a device,
    /// the CPU's own plan). The result is bit-identical to the CPU reference, so it may enter evidence (result hashes,
    /// records, exports). Every existing GridSim CPU solver is Tier A.
    /// </summary>
    A = 0,

    /// <summary>
    /// <b>Tier B - bounded FP64.</b> FP64 arithmetic, but with a different order or fusing (FMA, tree or atomic
    /// reductions, vendor libraries) or an iterative refinement that converges to a stated tolerance. The bits can
    /// differ from Tier A; the difference is bounded by a stated machine-epsilon (or stated-tolerance) bound. A Tier B
    /// number is a screen or an intermediate state: anything reported is re-derived on the CPU.
    /// </summary>
    B = 1,

    /// <summary>
    /// <b>Tier C - screening in FP32 or TF32.</b> Used only to decide, never to report. A Tier C computation must sit
    /// behind a provable guard band (a forward error bound for the lower precision) and every item inside the band, and
    /// everything reported, is confirmed in FP64. The final verdicts must equal those of the FP64 screen.
    /// </summary>
    C = 2,

    /// <summary>
    /// <b>Tier D - ML inference.</b> FP8 or INT8 matrix cores, for ML surrogate and GDA inference only. The output is
    /// recorded as exact input bytes, never as physics: GridSim solves the physics itself. Never used for a network
    /// factorisation. (FP16/BF16 factorisation of network matrices is ruled out at every tier.)
    /// </summary>
    D = 3,
}

/// <summary>
/// Optional declaration of a solver's or backend's <see cref="PrecisionTier"/>. A type that does not implement it is
/// read by <see cref="PrecisionTiers.Of"/>: Tier A for types inside GridSim.Core (the CPU canonical set), Tier B for
/// any other type (an undeclared external backend is not provably canonical). Implementing it never changes behaviour.
/// </summary>
public interface IPrecisionTiered
{
    /// <summary>The tier this implementation guarantees.</summary>
    PrecisionTier Tier { get; }
}

/// <summary>Reading and reporting <see cref="PrecisionTier"/> declarations.</summary>
public static class PrecisionTiers
{
    /// <summary>The declared tier of <paramref name="implementation"/>; see <see cref="IPrecisionTiered"/> for the default.</summary>
    public static PrecisionTier Of(object implementation)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        if (implementation is IPrecisionTiered t) return t.Tier;
        return ReferenceEquals(implementation.GetType().Assembly, typeof(PrecisionTiers).Assembly) ? PrecisionTier.A : PrecisionTier.B;
    }

    /// <summary>True when results from this tier may enter evidence as bit-identical numbers (Tier A only).</summary>
    public static bool MayEnterEvidence(PrecisionTier tier) => tier == PrecisionTier.A;

    /// <summary>A short label for evidence text, for example <c>"tier A (bit-identical to the CPU)"</c>.</summary>
    public static string Describe(PrecisionTier tier) => tier switch
    {
        PrecisionTier.A => "tier A (bit-identical to the CPU)",
        PrecisionTier.B => "tier B (FP64 within a stated bound; reported values confirmed on the CPU)",
        PrecisionTier.C => "tier C (low-precision screen behind a guard band; FP64-confirmed)",
        PrecisionTier.D => "tier D (ML inference; output recorded as input bytes)",
        _ => "tier unknown",
    };
}
