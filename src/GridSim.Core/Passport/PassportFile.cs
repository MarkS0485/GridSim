using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GridSim.Core.Diagnostics;

namespace GridSim.Core.Passport;

/// <summary>
/// The outcome of verifying a passport. A valid result means every line is in canonical form, every entry sits at its own
/// sequence number, links to the hash of the one before it, carries the hash recomputed from its fields, follows the chain
/// rules (an origin first, each change starting from the state the previous entry left) and, when an anchor was given,
/// covers the anchored entries unchanged. An invalid result names the first broken entry; nothing after it is trusted.
/// </summary>
public sealed record PassportVerification(
    bool IsValid,
    int VerifiedCount,
    int? FirstBrokenIndex,
    string? Reason,
    string HeadHash,
    IReadOnlyList<PassportEntry> Entries)
{
    /// <summary>An anchor for the verified part (the same record and file form as the audit log's).</summary>
    public AuditAnchor Anchor => new(VerifiedCount, HeadHash);

    /// <summary>The hash of entry 0 (the passport's identity), or <see cref="PassportFile.Genesis"/> when none verified.</summary>
    public string FirstHash => Entries.Count > 0 ? Entries[0].Hash : PassportFile.Genesis;

    /// <summary>The model state the passport ends in, or null when no entry verified.</summary>
    public PassportState? HeadState => Entries.Count > 0 ? Entries[^1].After : null;

    /// <summary>Throw <see cref="PassportException"/> naming the first broken entry unless valid.</summary>
    public void ThrowIfInvalid(string what)
    {
        if (IsValid) return;
        throw new PassportException(string.Create(CultureInfo.InvariantCulture,
            $"Passport '{what}' does not verify: entry {FirstBrokenIndex ?? 0}: {Reason ?? "verification failed"} ({VerifiedCount} entries verified before it)."));
    }
}

/// <summary>
/// The passport file format, <c>gridsim-passport/1</c>: UTF-8 with no byte-order mark, one canonical compact JSON object
/// per line, each ended by one LF. The canonical form is what <see cref="Encode"/> writes (fixed member order, every member
/// present, the default encoder, so a line is plain ASCII); a line in any other form is refused, so a change the hash does
/// not cover is still caught. The hash of an entry is the upper-case hex SHA-256 of its canonical line without the
/// <c>hash</c> member (the line up to its last <c>,"hash":</c>, closed with <c>}</c>). Hashes are upper-case as in the audit
/// log, so the audit log's anchor file and signed anchor (<see cref="AuditAnchorFile"/>, <see cref="SignedAuditAnchor"/>)
/// serve a passport unchanged. Model and file digests are lower-case, as <see cref="GridSim.Core.Model.ModelFingerprint"/> is.
/// </summary>
public static class PassportFile
{
    /// <summary>The format tag written into every entry.</summary>
    public const string FormatTag = "gridsim-passport/1";

    /// <summary>The previous hash of entry 0.</summary>
    public const string Genesis = "GENESIS";

    /// <summary>The longest line (without its LF) a passport may hold: 16 MiB.</summary>
    public const int MaxEntryBytes = 16 * 1024 * 1024;

    // ---- encoding ----

    /// <summary>The canonical line of <paramref name="entry"/> including its trailing LF.</summary>
    public static byte[] Encode(PassportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        byte[] body = EncodeBody(entry);
        byte[] tail = Encoding.ASCII.GetBytes(",\"hash\":\"" + entry.Hash + "\"}\n");
        var line = new byte[body.Length - 1 + tail.Length];
        body.AsSpan(0, body.Length - 1).CopyTo(line);
        tail.CopyTo(line, body.Length - 1);
        return line;
    }

    /// <summary>The hash <paramref name="entry"/> must carry: the upper-case hex SHA-256 of its canonical body.</summary>
    public static string ComputeHash(PassportEntry entry) =>
        Convert.ToHexString(SHA256.HashData(EncodeBody(entry)));

    /// <summary>The canonical object without the hash member: what the hash covers.</summary>
    internal static byte[] EncodeBody(PassportEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        CheckEntry(e);
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("format", FormatTag);
            w.WriteNumber("seq", e.Sequence);
            w.WriteString("kind", KindName(e.Kind));
            w.WriteString("scheme", e.Scheme);
            w.WritePropertyName("before");
            WriteState(w, e.Before);
            w.WritePropertyName("after");
            WriteState(w, e.After);
            w.WriteStartObject("tool");
            w.WriteString("name", e.Tool.Name);
            w.WriteString("version", e.Tool.Version);
            w.WriteString("commit", e.Tool.Commit);
            w.WriteString("buildStatus", e.Tool.BuildStatus);
            w.WriteEndObject();
            w.WriteStartArray("ops");
            foreach (PassportOp op in e.Ops) WriteOp(w, op);
            w.WriteEndArray();
            w.WriteStartObject("provenance");
            w.WriteString("tag", e.Provenance.Tag.ToString());
            w.WriteString("note", e.Provenance.Note);
            w.WriteEndObject();
            w.WriteStartArray("parents");
            foreach (PassportParent p in e.Parents)
            {
                w.WriteStartObject();
                w.WriteString("head", p.Head);
                w.WriteString("model", p.Model);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("links");
            WriteNullable(w, "audit", e.Links.Audit);
            WriteNullable(w, "journal", e.Links.Journal);
            WriteNullable(w, "record", e.Links.Record);
            w.WriteEndObject();
            w.WriteString("prevHash", e.PrevHash);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteState(Utf8JsonWriter w, PassportState? s)
    {
        if (s is null) { w.WriteNullValue(); return; }
        w.WriteStartObject();
        w.WriteString("model", s.Model);
        WriteNullable(w, "files", s.Files);
        w.WriteEndObject();
    }

    private static void WriteOp(Utf8JsonWriter w, PassportOp op)
    {
        w.WriteStartObject();
        w.WriteString("op", op.Op);
        WriteNullable(w, "element", op.Element);
        WriteNullable(w, "key", op.Key);
        w.WriteStartArray("values");
        foreach (PassportValue v in op.Values)
        {
            w.WriteStartObject();
            w.WriteString("attr", v.Attr);
            w.WriteString("bits", v.Bits);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (op.Cascade is bool c) w.WriteBoolean("cascade", c); else w.WriteNull("cascade");
        WriteNullable(w, "format", op.Format);
        WriteNullable(w, "source", op.Source);
        w.WriteStartArray("effects");
        foreach (PassportEffect f in op.Effects)
        {
            w.WriteStartObject();
            w.WriteNumber("rev", f.Revision);
            w.WriteString("element", f.Element);
            w.WriteString("key", f.Key);
            w.WriteString("attr", f.Attr);
            w.WriteStartObject("before");
            w.WriteString("type", f.Before.Type);
            WriteNullable(w, "value", f.Before.Value);
            w.WriteEndObject();
            w.WriteString("after", f.After);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name); else w.WriteString(name, value);
    }

    // ---- field rules, shared by writing and reading ----

    internal static string KindName(PassportEntryKind k) => k switch
    {
        PassportEntryKind.Origin => "origin",
        PassportEntryKind.Edit => "edit",
        PassportEntryKind.Note => "note",
        PassportEntryKind.Rebase => "rebase",
        PassportEntryKind.Derive => "derive",
        PassportEntryKind.Merge => "merge",
        _ => throw new ArgumentOutOfRangeException(nameof(k), k, "not a passport entry kind"),
    };

    private static bool TryKind(string? s, out PassportEntryKind kind)
    {
        foreach (PassportEntryKind k in Enum.GetValues<PassportEntryKind>())
            if (string.Equals(KindName(k), s, StringComparison.Ordinal)) { kind = k; return true; }
        kind = default;
        return false;
    }

    internal static bool IsLowerHex(string? s, int length) =>
        s is not null && s.Length == length && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool IsChainHash(string? s) =>
        s is not null && s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    /// <summary>Refuse an entry whose fields break the format's rules, before it is written or once it is read.</summary>
    internal static void CheckEntry(PassportEntry e)
    {
        string? problem = Problem(e);
        if (problem is not null) throw new PassportException($"Passport entry {e.Sequence.ToString(CultureInfo.InvariantCulture)}: {problem}");
    }

    private static string? Problem(PassportEntry e)
    {
        if (e.Sequence < 0) return "the sequence number is negative";
        if (!Enum.IsDefined(e.Kind)) return "the kind is not defined";
        if (string.IsNullOrEmpty(e.Scheme)) return "the digest scheme is empty";
        if (e.After is null) return "it has no after state";
        if (StateProblem(e.Before, "before") is { } b) return b;
        if (StateProblem(e.After, "after") is { } a) return a;
        if (e.Tool is null || string.IsNullOrEmpty(e.Tool.Name) || string.IsNullOrEmpty(e.Tool.Version)
            || string.IsNullOrEmpty(e.Tool.Commit) || string.IsNullOrEmpty(e.Tool.BuildStatus))
            return "the tool name, version, commit and build status are all required";
        if (e.Ops is null || e.Parents is null || e.Links is null || e.Provenance is null) return "a required member is missing";
        if (!Enum.IsDefined(e.Provenance.Tag)) return "the provenance tag is not defined";
        if (ProvenanceTrust.IsOutputOnly(e.Provenance.Tag))
            return $"it is tagged {e.Provenance.Tag}, an output tag: a model change is an input to every later study, never a labelled conclusion (technical ch. 8)";
        if (e.Provenance.Note is null) return "the provenance note is missing";
        if (e.Provenance.Tag == ProvenanceTag.CuratedPlaceholder && !e.Provenance.Note.Contains("[VERIFY]", StringComparison.Ordinal))
            return "it is CuratedPlaceholder but its note lacks the literal [VERIFY] token";
        if (!(string.Equals(e.PrevHash, Genesis, StringComparison.Ordinal) || IsChainHash(e.PrevHash)))
            return "prevHash is neither GENESIS nor 64 upper-case hexadecimal digits";
        if (!IsChainHash(e.Hash)) return "hash is not 64 upper-case hexadecimal digits";
        foreach (PassportParent p in e.Parents)
            if (p is null || !IsChainHash(p.Head) || !IsLowerHex(p.Model, 64))
                return "a parent needs its passport head (64 upper-case hex digits) and its model digest (64 lower-case hex digits)";
        foreach (PassportOp op in e.Ops)
        {
            if (op is null || string.IsNullOrEmpty(op.Op) || op.Values is null || op.Effects is null) return "an operation is incomplete";
            foreach (PassportValue v in op.Values)
                if (v is null || string.IsNullOrEmpty(v.Attr) || !IsLowerHex(v.Bits, 16))
                    return "an operation value needs its attribute and 16 lower-case hexadecimal digits of bits";
            foreach (PassportEffect f in op.Effects)
            {
                if (f is null || f.Before is null || string.IsNullOrEmpty(f.Element) || f.Key is null || string.IsNullOrEmpty(f.Attr))
                    return "an effect is incomplete";
                if (!IsLowerHex(f.After, 16)) return "an effect's after value is not 16 lower-case hexadecimal digits of bits";
                bool okBefore = f.Before.Type switch
                {
                    "f64" => IsLowerHex(f.Before.Value, 16),
                    "str" => f.Before.Value is not null,
                    "null" => f.Before.Value is null,
                    _ => false,
                };
                if (!okBefore) return "an effect's before value is not a typed f64, str or null";
            }
        }
        return null;
    }

    private static string? StateProblem(PassportState? s, string what)
    {
        if (s is null) return null;
        if (!IsLowerHex(s.Model, 64)) return $"the {what} model digest is not 64 lower-case hexadecimal digits";
        if (s.Files is not null && !IsLowerHex(s.Files, 64)) return $"the {what} files digest is not 64 lower-case hexadecimal digits";
        return null;
    }

    // ---- chain rules ----

    /// <summary>The reason entry <paramref name="e"/> cannot follow <paramref name="previous"/> (null for entry 0), or null.</summary>
    internal static string? ChainProblem(PassportEntry? previous, PassportEntry e)
    {
        if (previous is null)
        {
            if (e.Kind != PassportEntryKind.Origin) return "the first entry is not an origin";
            if (e.Before is not null) return "the origin has a before state";
            if (!string.Equals(e.PrevHash, Genesis, StringComparison.Ordinal)) return "the first entry's prevHash is not GENESIS";
        }
        else
        {
            if (e.Kind == PassportEntryKind.Origin) return "an origin entry appears after the first entry";
            if (e.Before is null) return "a change has no before state";
            if (!string.Equals(e.Before.Model, previous.After.Model, StringComparison.Ordinal)
                || !string.Equals(e.Before.Files, previous.After.Files, StringComparison.Ordinal))
                return "its before state is not the state the previous entry left";
            if (!string.Equals(e.Scheme, previous.Scheme, StringComparison.Ordinal))
                return "its digest scheme differs from the previous entry's";
        }
        switch (e.Kind)
        {
            case PassportEntryKind.Note:
                if (e.Ops.Count != 0) return "a note carries operations";
                if (!string.Equals(e.Before!.Model, e.After.Model, StringComparison.Ordinal)
                    || !string.Equals(e.Before.Files, e.After.Files, StringComparison.Ordinal))
                    return "a note changes the model";
                break;
            case PassportEntryKind.Edit:
                if (e.Ops.Count == 0) return "an edit carries no operation";
                break;
            case PassportEntryKind.Derive:
                if (e.Parents.Count != 1) return "a derive entry names other than one parent";
                break;
            case PassportEntryKind.Merge:
                if (e.Parents.Count < 2) return "a merge entry names fewer than two parents";
                break;
        }
        if (e.Kind is not (PassportEntryKind.Derive or PassportEntryKind.Merge) && e.Parents.Count != 0)
            return "only a derive or merge entry names parents";
        return null;
    }

    // ---- verification ----

    /// <summary>Verify the passport file at <paramref name="path"/> (read while a writer may hold it). A missing file throws.</summary>
    public static PassportVerification Verify(string path, AuditAnchor? anchor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var ms = new MemoryStream();
        fs.CopyTo(ms);
        return VerifyBytes(ms.ToArray(), anchor);
    }

    /// <summary>Verify passport bytes. The checks, in order, stop at the first failure: no byte-order mark; per line a
    /// terminating LF, not empty, no CR, a canonical entry, its sequence number, its prevHash, its hash, the chain rules;
    /// then the anchor.</summary>
    public static PassportVerification VerifyBytes(ReadOnlySpan<byte> bytes, AuditAnchor? anchor = null)
    {
        var entries = new List<PassportEntry>();
        string head = Genesis;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Broken(entries, head, 0, "the file starts with a byte-order mark");
        int pos = 0, index = 0;
        while (pos < bytes.Length)
        {
            int nl = bytes[pos..].IndexOf((byte)'\n');
            if (nl < 0) return Broken(entries, head, index, "the last line has no terminating newline");
            ReadOnlySpan<byte> line = bytes.Slice(pos, nl);
            pos += nl + 1;
            if (line.Length == 0) return Broken(entries, head, index, "a blank line stands where an entry was expected");
            if (line[^1] == (byte)'\r') return Broken(entries, head, index, "the line ends with CR LF");
            if (line.Length > MaxEntryBytes) return Broken(entries, head, index, "the line is longer than an entry may be");
            if (!TryParse(line, out PassportEntry? e, out string? why)) return Broken(entries, head, index, why!);
            if (e!.Sequence != index)
                return Broken(entries, head, index, string.Create(CultureInfo.InvariantCulture,
                    $"the sequence number is {e.Sequence} but it is at position {index}"));
            if (!string.Equals(e.PrevHash, head, StringComparison.Ordinal))
                return Broken(entries, head, index, index == 0
                    ? "the first entry's prevHash is not GENESIS"
                    : string.Create(CultureInfo.InvariantCulture, $"prevHash does not equal the hash of entry {index - 1}"));
            if (!string.Equals(ComputeHash(e), e.Hash, StringComparison.Ordinal))
                return Broken(entries, head, index, "the stored hash does not match the hash recomputed from the entry's fields");
            if (ChainProblem(index == 0 ? null : entries[^1], e) is { } chain) return Broken(entries, head, index, chain);
            entries.Add(e);
            head = e.Hash;
            index++;
        }
        if (anchor is not null)
        {
            if (entries.Count < anchor.Count) return Broken(entries, head, entries.Count, "the passport holds fewer entries than the anchor records");
            string anchored = anchor.Count == 0 ? Genesis : entries[anchor.Count - 1].Hash;
            if (!string.Equals(anchored, anchor.HeadHash, StringComparison.Ordinal))
                return Broken(entries, head, Math.Max(anchor.Count - 1, 0), "the anchored entry's hash differs from the anchor's head");
        }
        return new PassportVerification(true, entries.Count, null, null, head, entries);
    }

    private static PassportVerification Broken(List<PassportEntry> entries, string head, int index, string reason) =>
        new(false, entries.Count, index, reason, head, entries);

    /// <summary>Parse one line into an entry and require it to be canonical (it equals <see cref="Encode"/> of the entry).</summary>
    internal static bool TryParse(ReadOnlySpan<byte> line, out PassportEntry? entry, out string? reason)
    {
        entry = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(line.ToArray());
            JsonElement r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { reason = "the line is not a JSON object"; return false; }
            if (Str(r, "format") != FormatTag) { reason = $"the format is not {FormatTag}"; return false; }
            if (!TryKind(Str(r, "kind"), out PassportEntryKind kind)) { reason = "the kind is not a passport entry kind"; return false; }
            if (!Enum.TryParse(Str(Obj(r, "provenance"), "tag"), ignoreCase: false, out ProvenanceTag tag)
                || !Enum.IsDefined(tag) || int.TryParse(Str(Obj(r, "provenance"), "tag"), out _))
            { reason = "the provenance tag is not a ProvenanceTag name"; return false; }
            JsonElement tool = Obj(r, "tool");
            var e = new PassportEntry(
                Int(r, "seq"),
                kind,
                Str(r, "scheme")!,
                State(r, "before", allowNull: true),
                State(r, "after", allowNull: false)!,
                new PassportTool(Str(tool, "name")!, Str(tool, "version")!, Str(tool, "commit")!, Str(tool, "buildStatus")!),
                Arr(r, "ops").Select(Op).ToList(),
                new PassportProvenance(tag, Str(Obj(r, "provenance"), "note")!),
                Arr(r, "parents").Select(p => new PassportParent(Str(p, "head")!, Str(p, "model")!)).ToList(),
                new PassportLinks(NStr(Obj(r, "links"), "audit"), NStr(Obj(r, "links"), "journal"), NStr(Obj(r, "links"), "record")),
                Str(r, "prevHash")!,
                Str(r, "hash")!);
            if (Problem(e) is { } p) { reason = p; return false; }
            if (!line.SequenceEqual(Encode(e).AsSpan(0, Encode(e).Length - 1)))
            { reason = "the line is not in the canonical form"; return false; }
            entry = e;
            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            reason = "the line is not a well-formed passport entry (" + ex.GetType().Name + ")";
            return false;
        }
    }

    private static PassportOp Op(JsonElement o) => new(
        Str(o, "op")!,
        NStr(o, "element"),
        NStr(o, "key"),
        Arr(o, "values").Select(v => new PassportValue(Str(v, "attr")!, Str(v, "bits")!)).ToList(),
        o.GetProperty("cascade").ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException("cascade"),
        },
        NStr(o, "format"),
        NStr(o, "source"),
        Arr(o, "effects").Select(f => new PassportEffect(Int(f, "rev"), Str(f, "element")!, Str(f, "key")!, Str(f, "attr")!,
            new PassportScalar(Str(Obj(f, "before"), "type")!, NStr(Obj(f, "before"), "value")), Str(f, "after")!)).ToList());

    private static PassportState? State(JsonElement r, string name, bool allowNull)
    {
        JsonElement s = r.GetProperty(name);
        if (s.ValueKind == JsonValueKind.Null)
            return allowNull ? null : throw new FormatException(name);
        return new PassportState(Str(s, "model")!, NStr(s, "files"));
    }

    private static JsonElement Obj(JsonElement e, string name)
    {
        JsonElement v = e.GetProperty(name);
        return v.ValueKind == JsonValueKind.Object ? v : throw new FormatException(name);
    }

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name)
    {
        JsonElement v = e.GetProperty(name);
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : throw new FormatException(name);
    }

    private static string? Str(JsonElement e, string name)
    {
        JsonElement v = e.GetProperty(name);
        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw new FormatException(name);
    }

    private static string? NStr(JsonElement e, string name)
    {
        JsonElement v = e.GetProperty(name);
        return v.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => v.GetString(),
            _ => throw new FormatException(name),
        };
    }

    private static int Int(JsonElement e, string name)
    {
        JsonElement v = e.GetProperty(name);
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : throw new FormatException(name);
    }
}
