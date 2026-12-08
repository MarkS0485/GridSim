using System.Globalization;
using GridSim.Core.Api;

namespace GridSim.Core.Passport;

/// <summary>The verdict of a passport replay.</summary>
public enum PassportReplayStatus
{
    /// <summary>Every operation re-ran and every recorded effect and model digest came out bit for bit.</summary>
    Reproduced,
    /// <summary>An operation re-ran but an effect or a digest differs from the record. Fails loud.</summary>
    NotReproduced,
    /// <summary>An entry cannot be re-run on this build (another digest scheme, a hand-stated rebase, a derive or merge).</summary>
    CannotReplay,
}

/// <summary>The outcome of <see cref="PassportReplay.Replay"/>: the verdict, the first entry it concerns, why, and how many
/// entries reproduced before it.</summary>
public sealed record PassportReplayResult(PassportReplayStatus Status, int? Index, string? Reason, int ReproducedCount);

/// <summary>
/// Re-execution of a passport: every operation is re-run, from the origin, through the same function that recorded it
/// (<see cref="PassportOps.Apply"/>), and each recorded effect and each model digest must come out bit for bit. This is the
/// standard <c>breaking-change validate</c> and <c>record_replay</c> already hold a run to, applied to a model's history.
/// </summary>
public static class PassportReplay
{
    /// <summary>
    /// Replay <paramref name="entries"/> (a verified passport) onto <paramref name="origin"/>: an object model over the model
    /// the origin entry names, freshly loaded (revision 0), with the same element keys the recording used.
    /// </summary>
    public static PassportReplayResult Replay(IReadOnlyList<PassportEntry> entries, CaseEditor origin)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(origin);
        if (entries.Count == 0) return new(PassportReplayStatus.CannotReplay, 0, "the passport has no origin", 0);
        if (origin.Revision != 0)
            return new(PassportReplayStatus.CannotReplay, 0, "the object model given as the origin has already been edited", 0);
        for (int i = 0; i < entries.Count; i++)
        {
            PassportEntry e = entries[i];
            if (!string.Equals(e.Scheme, ModelDigest.Scheme, StringComparison.Ordinal))
                return new(PassportReplayStatus.CannotReplay, i, $"digest scheme '{e.Scheme}' is not one this build computes", i);
            switch (e.Kind)
            {
                case PassportEntryKind.Origin:
                    if (!DigestIs(origin, e, out string got))
                        return Not(i, $"the origin model's digest is {got[..16]}, the passport records {e.After.Model[..16]}");
                    break;
                case PassportEntryKind.Note:
                    break;
                case PassportEntryKind.Edit:
                    foreach (PassportOp op in e.Ops)
                    {
                        PassportOp again;
                        try { again = PassportOps.Apply(origin, op with { Effects = [] }); }
                        catch (CaseEditException ex) { return Not(i, "the operation is refused on this build: " + ex.Message); }
                        catch (PassportException ex) { return new(PassportReplayStatus.CannotReplay, i, ex.Message, i); }
                        if (!PassportOps.Same(again, op))
                            return Not(i, FirstEffectDifference(op, again));
                    }
                    if (!DigestIs(origin, e, out string after))
                        return Not(i, $"the model digest after it is {after[..16]}, the passport records {e.After.Model[..16]}");
                    break;
                default:
                    return new(PassportReplayStatus.CannotReplay, i,
                        $"a {PassportFile.KindName(e.Kind)} entry is not replayed by the object model", i);
            }
        }
        return new(PassportReplayStatus.Reproduced, null, null, entries.Count);
    }

    private static PassportReplayResult Not(int i, string reason) => new(PassportReplayStatus.NotReproduced, i, reason, i);

    private static bool DigestIs(CaseEditor ed, PassportEntry e, out string digest)
    {
        digest = ModelDigest.Of(ed.Model);
        return string.Equals(digest, e.After.Model, StringComparison.Ordinal);
    }

    private static string FirstEffectDifference(PassportOp recorded, PassportOp again)
    {
        int n = Math.Max(recorded.Effects.Count, again.Effects.Count);
        for (int k = 0; k < n; k++)
        {
            PassportEffect? a = k < recorded.Effects.Count ? recorded.Effects[k] : null;
            PassportEffect? b = k < again.Effects.Count ? again.Effects[k] : null;
            if (a != b)
                return string.Create(CultureInfo.InvariantCulture,
                    $"effect {k} differs: recorded {Describe(a)}, replayed {Describe(b)}");
        }
        return "the operation differs from the one recorded";
    }

    private static string Describe(PassportEffect? f) => f is null ? "none"
        : $"{f.Element} '{f.Key}' {f.Attr} {f.Before.Type}:{f.Before.Value ?? "null"} -> {f.After}";
}
