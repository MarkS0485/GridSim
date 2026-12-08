using GridSim.Core.Diagnostics;

namespace GridSim.Core.Passport;

/// <summary>What one passport entry did to the model.</summary>
public enum PassportEntryKind
{
    /// <summary>Entry 0: the model as GridSim first read it.</summary>
    Origin,
    /// <summary>One change made through a GridSim tool, with its replayable operations.</summary>
    Edit,
    /// <summary>A statement about the model that changes nothing (both digests stay the same).</summary>
    Note,
    /// <summary>The model was changed outside GridSim; the entry states the change by hand. Not replayable.</summary>
    Rebase,
    /// <summary>The model was made from one other model (a network equivalent, a case-lab shrink). Lists its parent.</summary>
    Derive,
    /// <summary>The model was made from several models (a merge). Lists its parents.</summary>
    Merge,
}

/// <summary>A model state: its model digest (<see cref="ModelDigest"/>, lower-case hex) and, when the model is the bytes
/// of files on disk, the SHA-256 of those files (lower-case hex), else null.</summary>
public sealed record PassportState(string Model, string? Files);

/// <summary>The GridSim tool and build that wrote an entry.</summary>
public sealed record PassportTool(string Name, string Version, string Commit, string BuildStatus)
{
    /// <summary>The tool <paramref name="name"/> on this build: its release, full commit (or <c>unknown</c>) and build status.</summary>
    public static PassportTool Current(string name)
    {
        string info = BuildInfo.InformationalVersion;
        int plus = info.IndexOf('+', StringComparison.Ordinal);
        string commit = plus >= 0 && plus + 1 < info.Length ? info[(plus + 1)..] : "unknown";
        return new PassportTool(name, BuildInfo.Version, commit, Diagnostics.SupplyChain.BuildStatus.Current);
    }
}

/// <summary>The provenance of an entry's change: a <see cref="ProvenanceTag"/> (an input tag only) and a note. A
/// <see cref="ProvenanceTag.CuratedPlaceholder"/> note must carry the literal <c>[VERIFY]</c> (technical ch. 8).</summary>
public sealed record PassportProvenance(ProvenanceTag Tag, string Note);

/// <summary>A parent model of a derive or merge entry: the head hash of its passport and its model digest.</summary>
public sealed record PassportParent(string Head, string Model);

/// <summary>Links, by hash only, to the run or session that made a change: an audit-log head, a journal entry, an MCP
/// study-record head. Each may be null.</summary>
public sealed record PassportLinks(string? Audit, string? Journal, string? Record)
{
    /// <summary>No links.</summary>
    public static PassportLinks None { get; } = new(null, null, null);
}

/// <summary>One attribute value given to an operation: the attribute and the exact 64 bits of the double, as 16
/// lower-case hexadecimal digits.</summary>
public sealed record PassportValue(string Attr, string Bits);

/// <summary>A value as the object model read it before a change: a type (<c>f64</c>, <c>str</c> or <c>null</c>) and its
/// text (the 16 hex digits of a double's bits, the string itself, or null).</summary>
public sealed record PassportScalar(string Type, string? Value);

/// <summary>One attribute change an operation made, as the object model logged it (<c>CaseEdit</c>): the revision, the
/// element, the attribute, the value before and the exact bits after. Cascades and automatic bus-type changes appear here
/// as their own effects.</summary>
public sealed record PassportEffect(int Revision, string Element, string Key, string Attr, PassportScalar Before, string After);

/// <summary>
/// One replayable operation. <c>op</c> is <c>load</c> (origin: <see cref="Format"/> and <see cref="Source"/>), <c>set</c>,
/// <c>add</c> or <c>delete</c> (the object model's writes: <see cref="Element"/>, <see cref="Key"/>, <see cref="Values"/>,
/// and for a delete <see cref="Cascade"/>). <see cref="Effects"/> lists what the operation changed.
/// </summary>
public sealed record PassportOp(
    string Op,
    string? Element,
    string? Key,
    IReadOnlyList<PassportValue> Values,
    bool? Cascade,
    string? Format,
    string? Source,
    IReadOnlyList<PassportEffect> Effects);

/// <summary>
/// One line of a model passport (<c>gridsim-passport/1</c>). Every field but <see cref="Hash"/> is hashed; nothing in an
/// entry depends on a clock, a user, a machine or a path, so the same changes on the same build give the same bytes.
/// </summary>
public sealed record PassportEntry(
    int Sequence,
    PassportEntryKind Kind,
    string Scheme,
    PassportState? Before,
    PassportState After,
    PassportTool Tool,
    IReadOnlyList<PassportOp> Ops,
    PassportProvenance Provenance,
    IReadOnlyList<PassportParent> Parents,
    PassportLinks Links,
    string PrevHash,
    string Hash);

/// <summary>A passport that does not verify, or does not belong to the model it is presented with. Nothing was written.</summary>
public sealed class PassportException(string message) : IOException(message);
