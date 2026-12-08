using System.Globalization;
using GridSim.Core.Api;
using GridSim.Core.Diagnostics;
using GridSim.Core.Model;

namespace GridSim.Core.Passport;

/// <summary>
/// A model passport held in memory: the verified chain of entries from the model's origin to its present state. It is the
/// one place entries are built (<see cref="Build"/>) and accepted (<see cref="Commit"/>), so every shell that records a
/// change goes through the same rules: the format's field rules, the chain rules, and the provenance rules (an input tag
/// only; a curated placeholder carries <c>[VERIFY]</c>).
/// </summary>
public sealed class ModelPassport
{
    private readonly List<PassportEntry> _entries = [];

    private ModelPassport() { }

    /// <summary>Every entry, in order.</summary>
    public IReadOnlyList<PassportEntry> Entries => _entries.AsReadOnly();

    /// <summary>The number of entries.</summary>
    public int Count => _entries.Count;

    /// <summary>The hash of the last entry (the passport's head).</summary>
    public string Head => _entries.Count == 0 ? PassportFile.Genesis : _entries[^1].Hash;

    /// <summary>The state the model is in after the last entry.</summary>
    public PassportState HeadState => _entries[^1].After;

    /// <summary>An anchor over every entry, in the audit log's form.</summary>
    public AuditAnchor Anchor => new(Count, Head);

    /// <summary>
    /// Start a passport for <paramref name="model"/> as GridSim first read it. <paramref name="format"/> names the reader
    /// (for example <c>matpower</c>, <c>v2-manifest</c>, <c>psse-raw/33</c>); <paramref name="sourceFiles"/> is the
    /// lower-case SHA-256 of the files read (null when the model was built in memory).
    /// </summary>
    public static ModelPassport Begin(GridModel model, string format, string? sourceFiles, PassportProvenance provenance,
        PassportTool tool, PassportLinks? links = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrEmpty(format);
        var passport = new ModelPassport();
        var load = new PassportOp("load", null, null, [], null, format, sourceFiles, []);
        passport.Commit(passport.Build(PassportEntryKind.Origin, new PassportState(ModelDigest.Of(model), sourceFiles), tool,
            [load], provenance, [], links ?? PassportLinks.None));
        return passport;
    }

    /// <summary>The passport a verification read; refused unless the verification is valid and holds an entry.</summary>
    public static ModelPassport From(PassportVerification verification, string what)
    {
        ArgumentNullException.ThrowIfNull(verification);
        verification.ThrowIfInvalid(what);
        if (verification.Entries.Count == 0) throw new PassportException($"Passport '{what}' is empty: it has no origin.");
        var passport = new ModelPassport();
        passport._entries.AddRange(verification.Entries);
        return passport;
    }

    /// <summary>Build (do not yet accept) the next entry: its sequence number, before state, scheme and hash follow from the
    /// passport as it stands. Refused, with nothing changed, when it breaks a rule.</summary>
    public PassportEntry Build(PassportEntryKind kind, PassportState after, PassportTool tool, IReadOnlyList<PassportOp> ops,
        PassportProvenance provenance, IReadOnlyList<PassportParent>? parents = null, PassportLinks? links = null)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(ops);
        ArgumentNullException.ThrowIfNull(provenance);
        var draft = new PassportEntry(_entries.Count, kind, ModelDigest.Scheme, _entries.Count == 0 ? null : HeadState, after,
            tool, ops.ToList().AsReadOnly(), provenance, (parents ?? []).ToList().AsReadOnly(), links ?? PassportLinks.None, Head,
            new string('0', 64));
        PassportEntry entry = draft with { Hash = PassportFile.ComputeHash(draft) };
        PassportFile.CheckEntry(entry);
        if (PassportFile.ChainProblem(_entries.Count == 0 ? null : _entries[^1], entry) is { } p)
            throw new PassportException(string.Create(CultureInfo.InvariantCulture, $"Passport entry {entry.Sequence}: {p}."));
        return entry;
    }

    /// <summary>Accept an entry built by <see cref="Build"/> on this passport as it stands (refused otherwise).</summary>
    public void Commit(PassportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Sequence != _entries.Count || !string.Equals(entry.PrevHash, Head, StringComparison.Ordinal))
            throw new PassportException("The entry was not built on this passport as it stands now.");
        if (!string.Equals(PassportFile.ComputeHash(entry), entry.Hash, StringComparison.Ordinal))
            throw new PassportException("The entry's hash does not match its fields.");
        if (PassportFile.ChainProblem(_entries.Count == 0 ? null : _entries[^1], entry) is { } p)
            throw new PassportException(string.Create(CultureInfo.InvariantCulture, $"Passport entry {entry.Sequence}: {p}."));
        _entries.Add(entry);
    }

    /// <summary>Refuse (<see cref="PassportException"/>) a model this passport does not end in: it was changed outside a
    /// passport-recording tool (detached), or it is another model.</summary>
    public void RequireBound(GridModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        string digest = ModelDigest.Of(model);
        if (!string.Equals(digest, HeadState.Model, StringComparison.Ordinal))
            throw new PassportException(
                $"The model (digest {digest[..16]}) is not the model this passport ends in ({HeadState.Model[..16]}): it was " +
                "changed outside GridSim's recording, or it is another model. Nothing is recorded onto a detached model; state " +
                "the change with a rebase entry first.");
    }

    /// <summary>
    /// The provenance the model may claim: the weakest tag of the origin and every change since (notes excluded, as they
    /// change nothing), by <see cref="ProvenanceTrust.Weakest"/>. It is an upper bound: a change later overwritten still
    /// counts, so the answer can be weaker than necessary and never stronger.
    /// </summary>
    public ProvenanceTag EffectiveProvenance =>
        ProvenanceTrust.Weakest(_entries.Where(e => e.Kind != PassportEntryKind.Note).Select(e => e.Provenance.Tag),
            "the model passport");

    /// <summary>The passport's bytes: every entry's canonical line.</summary>
    public byte[] ToBytes()
    {
        var ms = new MemoryStream();
        foreach (PassportEntry e in _entries) ms.Write(PassportFile.Encode(e));
        return ms.ToArray();
    }
}

/// <summary>
/// The operations the object model (<see cref="CaseEditor"/>) can replay: one function applies an operation, so recording
/// and replaying go through exactly the same code and the same doubles (each value is carried as its 64 bits).
/// </summary>
public static class PassportOps
{
    /// <summary>The 16 lower-case hex digits of <paramref name="v"/>'s bits.</summary>
    public static string Bits(double v) =>
        BitConverter.DoubleToInt64Bits(v).ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>The double whose bits <paramref name="bits"/> names (16 lower-case hex digits).</summary>
    public static double FromBits(string bits)
    {
        if (!PassportFile.IsLowerHex(bits, 16)) throw new PassportException($"'{bits}' is not 16 lower-case hexadecimal digits of a double's bits.");
        return BitConverter.Int64BitsToDouble(long.Parse(bits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
    }

    /// <summary>A set operation (attribute values in the order given).</summary>
    public static PassportOp Set(ElementKind kind, string key, IReadOnlyList<KeyValuePair<string, double>> values) =>
        new("set", ElementKinds.Name(kind), key, Values(values), null, null, null, []);

    /// <summary>An add operation.</summary>
    public static PassportOp Add(ElementKind kind, string key, IReadOnlyList<KeyValuePair<string, double>> values) =>
        new("add", ElementKinds.Name(kind), key, Values(values), null, null, null, []);

    /// <summary>A delete operation.</summary>
    public static PassportOp Delete(ElementKind kind, string key, bool cascade) =>
        new("delete", ElementKinds.Name(kind), key, [], cascade, null, null, []);

    private static IReadOnlyList<PassportValue> Values(IReadOnlyList<KeyValuePair<string, double>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Select(kv => new PassportValue(kv.Key, Bits(kv.Value))).ToList().AsReadOnly();
    }

    /// <summary>
    /// Apply <paramref name="op"/> (set, add or delete) to <paramref name="editor"/> and return it with its effects: the
    /// attribute changes the editor logged. A refused operation throws <see cref="CaseEditException"/> and changes nothing.
    /// </summary>
    public static PassportOp Apply(CaseEditor editor, PassportOp op)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(op);
        if (!ElementKinds.TryParse(op.Element, out ElementKind kind) || op.Key is null)
            throw new PassportException($"Operation '{op.Op}' names no element kind and key the object model knows.");
        List<KeyValuePair<string, double>> values = op.Values.Select(v => new KeyValuePair<string, double>(v.Attr, FromBits(v.Bits))).ToList();
        int logged = editor.Edits.Count;
        switch (op.Op)
        {
            case "set": editor.Set(kind, op.Key, values); break;
            case "add": editor.Add(kind, op.Key, values); break;
            case "delete":
                if (op.Values.Count != 0 || op.Cascade is null) throw new PassportException("A delete operation takes no values and states its cascade.");
                editor.Delete(kind, op.Key, op.Cascade.Value);
                break;
            default: throw new PassportException($"'{op.Op}' is not an operation the object model replays.");
        }
        return op with { Effects = editor.Edits.Skip(logged).Select(Effect).ToList().AsReadOnly() };
    }

    private static PassportEffect Effect(CaseEdit e) => new(e.Revision, ElementKinds.Name(e.Kind), e.Key, e.Attribute,
        e.Before switch
        {
            null => new PassportScalar("null", null),
            double d => new PassportScalar("f64", Bits(d)),
            string s => new PassportScalar("str", s),
            _ => throw new PassportException($"The object model logged a before value of type {e.Before.GetType().Name}, which a passport cannot record exactly."),
        },
        Bits(e.After));

    /// <summary>True when two operations, effects included, are the same to the bit.</summary>
    public static bool Same(PassportOp a, PassportOp b) =>
        a.Op == b.Op && a.Element == b.Element && a.Key == b.Key && a.Cascade == b.Cascade && a.Format == b.Format
        && a.Source == b.Source && a.Values.SequenceEqual(b.Values) && a.Effects.SequenceEqual(b.Effects);
}

/// <summary>
/// Records every change made through a <see cref="CaseEditor"/> into a <see cref="ModelPassport"/> (and, when given, its
/// file through a <see cref="PassportWriter"/>, written before the change is accepted in memory). A refused change records
/// nothing. A model changed behind the recorder's back is detached and every later change is refused.
/// </summary>
public sealed class PassportRecorder
{
    private readonly CaseEditor _editor;
    private readonly PassportWriter? _writer;
    private GridModel _bound;

    /// <summary>Record onto <paramref name="passport"/> the changes made to <paramref name="editor"/>'s model, as
    /// <paramref name="tool"/>. The editor's model must be the model the passport ends in.</summary>
    public PassportRecorder(CaseEditor editor, ModelPassport passport, PassportTool tool, PassportWriter? writer = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(passport);
        ArgumentNullException.ThrowIfNull(tool);
        passport.RequireBound(editor.Model);
        if (writer is not null && !string.Equals(writer.Head, passport.Head, StringComparison.Ordinal))
            throw new PassportException("The passport file's head is not the head of the passport in memory.");
        _editor = editor;
        _writer = writer;
        _bound = editor.Model;
        Passport = passport;
        Tool = tool;
    }

    /// <summary>The passport being recorded onto.</summary>
    public ModelPassport Passport { get; }

    /// <summary>The tool every entry names.</summary>
    public PassportTool Tool { get; }

    /// <summary><see cref="CaseEditor.Set"/>, recorded.</summary>
    public PassportEntry Set(ElementKind kind, string key, IReadOnlyList<KeyValuePair<string, double>> values,
        PassportProvenance provenance, PassportLinks? links = null) =>
        Record(PassportOps.Set(kind, key, values), provenance, links);

    /// <summary><see cref="CaseEditor.Add"/>, recorded.</summary>
    public PassportEntry Add(ElementKind kind, string key, IReadOnlyList<KeyValuePair<string, double>> values,
        PassportProvenance provenance, PassportLinks? links = null) =>
        Record(PassportOps.Add(kind, key, values), provenance, links);

    /// <summary><see cref="CaseEditor.Delete"/>, recorded.</summary>
    public PassportEntry Delete(ElementKind kind, string key, bool cascade, PassportProvenance provenance, PassportLinks? links = null) =>
        Record(PassportOps.Delete(kind, key, cascade), provenance, links);

    /// <summary>A note: a statement that changes nothing.</summary>
    public PassportEntry Note(PassportProvenance provenance, PassportLinks? links = null)
    {
        RequireStillBound();
        PassportEntry entry = Passport.Build(PassportEntryKind.Note, Passport.HeadState, Tool, [], provenance, null, links);
        _writer?.Append(entry);
        Passport.Commit(entry);
        return entry;
    }

    private PassportEntry Record(PassportOp op, PassportProvenance provenance, PassportLinks? links)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        RequireStillBound();
        // Check the provenance before the model changes, so a refused tag changes nothing.
        PassportFile.CheckEntry(new PassportEntry(0, PassportEntryKind.Edit, ModelDigest.Scheme, null, Passport.HeadState, Tool, [],
            provenance, [], PassportLinks.None, PassportFile.Genesis, new string('0', 64)));
        PassportOp done = PassportOps.Apply(_editor, op);
        var after = new PassportState(ModelDigest.Of(_editor.Model), Files: null);
        PassportEntry entry = Passport.Build(PassportEntryKind.Edit, after, Tool, [done], provenance, null, links);
        _writer?.Append(entry);
        Passport.Commit(entry);
        _bound = _editor.Model;
        return entry;
    }

    private void RequireStillBound()
    {
        if (ReferenceEquals(_editor.Model, _bound)) return;
        throw new PassportException("The model was changed through the editor without this recorder: the passport is detached " +
            "from it, and nothing more is recorded until the change is stated with a rebase entry.");
    }
}
