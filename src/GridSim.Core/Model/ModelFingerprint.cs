using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GridSim.Core.Model;

/// <summary>
/// P3 (deferred decisions D7, December 2026; #726, #738, #1267): the identity of the network a result was solved from. A
/// solved state, a set of distribution factors or a sensitivity engine records the model it came from, and a study that
/// combines it with a model refuses a different one (<see cref="ModelMismatchException"/>) instead of pairing one case's
/// voltages or factors with another case's ratings, impedances or loads.
///
/// <para>The fingerprint is a lowercase hex SHA-256 over the model's electrical content, in model order: the system base,
/// every bus (its layout coordinates X and Y left out), every generator (out-of-service units
/// included, with their cost coefficients), every branch, the tap changers (with their impedance correction points), the
/// DC links (with the multi-terminal converters, DC buses and DC lines), the FACTS devices, the static var compensators,
/// the induction machines, the transformer flow controls and the zero-sequence mutual couplings. Each element is written
/// as its record text under the invariant culture (every public property, doubles in their shortest round-trip form), so
/// a field added to a record is covered without a change here. The name, the boundaries, the authored asset dynamics and
/// the protection library are not part of the network the solve and these studies read, and are left out. So is the
/// nominal frequency: no power-flow engine reads it (impedances are per unit at nominal frequency), so a solved state is
/// the same state for a copy of the model at another nominal frequency, and a study reads the frequency from the model it
/// is given.</para>
///
/// <para>It is computed once per model, when first asked for, and kept: a <see cref="GridModel"/> is immutable once built
/// (#824: it holds its own copies of the collections it was given). It is held in memory only; no export or result file
/// carries it, so no written byte changes.</para>
/// </summary>
public static class ModelFingerprint
{
    /// <summary>The scheme tag that opens the hashed text.</summary>
    public const string Scheme = "gridsim-model-fingerprint/1";

    /// <summary>The fingerprint of <paramref name="model"/> (computed once per model, then kept).</summary>
    public static string Of(GridModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Fingerprint;
    }

    /// <summary>True when <paramref name="a"/> and <paramref name="b"/> are the same model or have the same fingerprint.</summary>
    public static bool Same(GridModel a, GridModel b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return ReferenceEquals(a, b) || string.Equals(a.Fingerprint, b.Fingerprint, StringComparison.Ordinal);
    }

    /// <summary>Throw <see cref="ModelMismatchException"/> naming <paramref name="study"/> unless <paramref name="given"/>
    /// is the model <paramref name="source"/> recorded (or one with the same fingerprint). A null source (an object made
    /// without a recorded model: a state read from disk or the bridge, or a solver that does not record one) is accepted,
    /// exactly as before.</summary>
    internal static void Require(GridModel? source, GridModel given, string study, string what)
    {
        ArgumentNullException.ThrowIfNull(given);
        if (source is null || ReferenceEquals(source, given)) return;
        string a = source.Fingerprint, b = given.Fingerprint;
        if (!string.Equals(a, b, StringComparison.Ordinal)) throw new ModelMismatchException(study, what, a, b);
    }

    internal static string Compute(GridModel m)
    {
        // Record text formats doubles with the current culture: hold it at the invariant culture on this thread while the
        // text is written, so the fingerprint is the same on every machine.
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(64 * (m.Buses.Count + m.Branches.Count + m.AllGenerators.Count + 8));
            sb.Append(Scheme).Append('\n');
            sb.Append("base\t").Append(m.BaseMva.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            Section(sb, "buses", m.Buses, b => (b with { X = 0, Y = 0 }).ToString());
            Section(sb, "generators", m.AllGenerators, g => g + Coefficients(g.Cost) + Coefficients(g.ReactiveCost));
            Section(sb, "branches", m.Branches, b => b.ToString());
            Section(sb, "oltcs", m.Oltcs, o => o + Points(o.ImpedanceCorrection));
            Section(sb, "lcc", m.LccLinks, l => l.ToString());
            Section(sb, "vsc", m.VscLinks, l => l.ToString());
            Section(sb, "mtdc", m.MtdcLinks, l => l + Items(l.Converters) + Items(l.DcBuses) + Items(l.Lines));
            Section(sb, "facts", m.FactsDevices, f => f.ToString());
            Section(sb, "svc", m.StaticVarCompensators, s => s.ToString());
            Section(sb, "induction", m.InductionMachines, i => i.ToString());
            Section(sb, "flow-controls", m.TransformerFlowControls, t => t + Points(t.ImpedanceCorrection));
            Section(sb, "zero-sequence-mutuals", m.ZeroSequenceMutuals, z => z.ToString());
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    private static void Section<T>(StringBuilder sb, string name, IReadOnlyList<T> items, Func<T, string> text)
    {
        sb.Append(name).Append('\t').Append(items.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for (int i = 0; i < items.Count; i++) sb.Append(text(items[i])).Append('\n');
    }

    private static string Coefficients(GeneratorCost? cost) =>
        cost is null ? "" : " coefficients[" + string.Join(",", cost.Coefficients.Select(c => c.ToString("R", CultureInfo.InvariantCulture))) + "]";

    private static string Points(TapImpedanceCorrection? table) =>
        table is null ? "" : " points[" + string.Join(",", table.Points.Select(p => p.ToString())) + "]";

    private static string Items<T>(IReadOnlyList<T> list) => " [" + string.Join(";", list.Select(x => x?.ToString())) + "]";
}

/// <summary>P3 (#726, #738, #1267): thrown when a study is handed a solved state, factors or a sensitivity engine together
/// with a model other than the one they were made from. Pairing them would report a state that never existed (one case's
/// voltages or factors with another case's ratings, impedances or loads), so it is refused rather than guessed.</summary>
public sealed class ModelMismatchException : ArgumentException
{
    public ModelMismatchException(string study, string what, string sourceFingerprint, string givenFingerprint)
        : base($"{study}: the {what} was made from a different model (model fingerprint {Short(sourceFingerprint)}) than the " +
               $"one given ({Short(givenFingerprint)}). A result is used only with the model it was solved from: solve this " +
               "model, or pass the model the result came from.")
    {
        Study = study;
        SourceFingerprint = sourceFingerprint;
        GivenFingerprint = givenFingerprint;
    }

    /// <summary>The study that refused the pairing.</summary>
    public string Study { get; }

    /// <summary>The fingerprint of the model the state, factors or engine was made from.</summary>
    public string SourceFingerprint { get; }

    /// <summary>The fingerprint of the model given with it.</summary>
    public string GivenFingerprint { get; }

    private static string Short(string fingerprint) => fingerprint.Length > 16 ? fingerprint[..16] : fingerprint;
}
