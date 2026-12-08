using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using GridSim.Core.Api;
using GridSim.Core.Diagnostics;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.Passport;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// The model passport, phase 1 (docs/technical/design/model-passport.md): the model digest
/// (<c>gridsim-model-digest/1</c>) and its drift guard, the passport file format and its strict verifier, the recorder over
/// the object model, the single writer, and replay. Every comparison of a number is of its exact 64 bits.
/// </summary>
public sealed class ModelPassportTests : IDisposable
{
    private readonly string _dir = TestTemp.Under($"gridsim-passport-{Guid.NewGuid():N}");

    public ModelPassportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private static readonly PassportTool Tool = new("gridsim-test", "0.0.0", "0000000000000000000000000000000000000000", "UNSUPPORTED BUILD");
    private static readonly PassportProvenance Recorded = new(ProvenanceTag.Recorded, "IEEE test case as published");
    private static readonly PassportProvenance Hand = new(ProvenanceTag.Synthetic, "hand edit for a study");

    private static KeyValuePair<string, double> V(string name, double value) => new(name, value);

    private static (CaseEditor Editor, ModelPassport Passport, PassportRecorder Recorder) Start(GridModel model)
    {
        var ed = new CaseEditor(model);
        ModelPassport p = ModelPassport.Begin(model, "builtin", null, Recorded, Tool);
        return (ed, p, new PassportRecorder(ed, p, Tool));
    }

    /// <summary>Three edits on case9: a set, an added bus and an added branch to it.</summary>
    private static (CaseEditor Editor, ModelPassport Passport) ThreeEdits()
    {
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case9());
        string gen = ed.Elements(ElementKind.Generator)[1].Key;
        r.Set(ElementKind.Generator, gen, [V("pg", 163.0000000000001), V("vg", 1.0250000000000001)], Hand);
        r.Add(ElementKind.Bus, "100", [V("base_kv", 345), V("type", 1)], Hand);
        r.Add(ElementKind.Branch, "9-100:1", [V("x", 0.0625), V("r", 0.01)], Hand);
        return (ed, p);
    }

    // ---------------------------------------------------------------- the model digest

    [Fact]
    public void Digest_is_64_lower_hex_and_the_same_for_two_loads_of_a_case()
    {
        string a = ModelDigest.Of(IeeeCases.Case14());
        string b = ModelDigest.Of(IeeeCases.Case14());
        Assert.Equal(64, a.Length);
        Assert.True(a.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        Assert.Equal(a, b);
        Assert.NotEqual(a, ModelDigest.Of(IeeeCases.Case9()));
    }

    [Fact]
    public void Digest_does_not_depend_on_the_thread_culture()
    {
        GridModel m = IeeeCases.Case30();
        string invariant = ModelDigest.Of(m);
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            foreach (string name in new[] { "de-DE", "tr-TR", "fr-FR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal(invariant, ModelDigest.Of(m));
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void One_ulp_in_any_double_and_the_sign_of_zero_change_the_digest()
    {
        GridModel m = IeeeCases.Case14();
        string d0 = ModelDigest.Of(m);
        Bus b = m.Buses[3];
        GridModel up = m.CopyWith(buses: m.Buses.Select((x, i) => i == 3 ? x with { Pd = Math.BitIncrement(b.Pd) } : x).ToList());
        Assert.NotEqual(d0, ModelDigest.Of(up));

        Branch br = m.Branches[0];
        Assert.Equal(0.0, br.PhaseShiftDeg);
        GridModel negZero = m.CopyWith(branches: m.Branches.Select((x, i) => i == 0 ? x with { PhaseShiftDeg = -0.0 } : x).ToList());
        Assert.NotEqual(d0, ModelDigest.Of(negZero));
    }

    [Fact]
    public void Digest_covers_what_the_fingerprint_leaves_out()
    {
        GridModel m = IeeeCases.Case9();
        GridModel renamed = m.CopyWith(name: "renamed");
        GridModel moved = m.CopyWith(buses: m.Buses.Select((x, i) => i == 0 ? x with { X = 0.25 } : x).ToList());
        // The fingerprint deliberately ignores the name and the layout (it identifies the electrical network) ...
        Assert.Equal(ModelFingerprint.Of(m), ModelFingerprint.Of(renamed));
        Assert.Equal(ModelFingerprint.Of(m), ModelFingerprint.Of(moved));
        // ... the passport records every change, so its digest does not.
        Assert.NotEqual(ModelDigest.Of(m), ModelDigest.Of(renamed));
        Assert.NotEqual(ModelDigest.Of(m), ModelDigest.Of(moved));
    }

    [Fact]
    public void A_map_is_digested_in_key_order_whatever_order_it_was_built_in()
    {
        var a = new Dictionary<string, double> { ["kp"] = 1.5, ["ki"] = 0.25, ["T"] = 0.02 };
        var b = new Dictionary<string, double> { ["T"] = 0.02, ["kp"] = 1.5, ["ki"] = 0.25 };
        var wa = new DigestWriter();
        wa.Map(a, static (x, v) => x.F64(v));
        var wb = new DigestWriter();
        wb.Map(b, static (x, v) => x.F64(v));
        Assert.Equal(wa.ToArray(), wb.ToArray());
    }

    [Fact]
    public void The_encoding_is_byte_for_byte_the_documented_one_for_a_bare_model()
    {
        // A model with one bus and nothing else, encoded by hand from the scheme's rules, must give the same bytes.
        var m = new GridModel { BaseMva = 100, Buses = [new Bus(1, BusType.Slack)], Generators = [], Branches = [], Name = "one" };
        var h = new List<byte>();
        void I32(int v) => h.AddRange(BitConverter.IsLittleEndian ? BitConverter.GetBytes(v) : BitConverter.GetBytes(v).Reverse());
        void F64(double v) { long bits = BitConverter.DoubleToInt64Bits(v); for (int i = 0; i < 8; i++) h.Add((byte)(bits >> (8 * i))); }
        void Raw(string s) { byte[] u = Encoding.UTF8.GetBytes(s); I32(u.Length); h.AddRange(u); }
        void Str(string? s) { if (s is null) h.Add(0); else { h.Add(1); Raw(s); } }
        void Begin(string s) { h.Add(0xFE); Raw(s); }
        void Field(string s) { h.Add(0xFD); Raw(s); }
        void EmptyList() { h.Add(1); I32(0); }
        Str("gridsim-model-digest/1");
        Begin("model");
        Field("Name"); Str("one");
        Field("FrequencyHz"); F64(m.FrequencyHz);
        Field("BaseMva"); F64(100);
        Field("DroppedGeneratorRows"); I32(0);
        Field("Buses"); h.Add(1); I32(1);
        Begin("bus");
        Field("Id"); I32(1);
        Field("Type"); Str("Slack");
        foreach (string f in new[] { "Pd", "Qd", "Gs", "Bs", "BaseKv" }) { Field(f); F64(0); }
        Field("Vm"); F64(1.0);
        Field("VaDeg"); F64(0);
        Field("Name"); Str(null);
        Field("X"); F64(0);
        Field("Y"); F64(0);
        Field("Zip"); h.Add(0);
        Field("VminPu"); h.Add(0);
        Field("VmaxPu"); h.Add(0);
        foreach (string f in new[] { "AllGenerators", "Branches", "Oltcs", "Boundaries", "LccLinks", "VscLinks", "MtdcLinks",
                     "FactsDevices", "StaticVarCompensators", "InductionMachines", "TransformerFlowControls", "ZeroSequenceMutuals" })
        { Field(f); EmptyList(); }
        foreach (string f in new[] { "AssetDynamics", "Protections", "UnitProtection" }) { Field(f); h.Add(0); }
        Assert.Equal(h.ToArray(), ModelDigest.Encode(m));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(h.ToArray())), ModelDigest.Of(m));
    }

    [Fact]
    public void Drift_guard_every_public_property_of_every_shape_is_written_or_named_as_derived()
    {
        var problems = new List<string>();
        foreach (ModelDigest.ShapeInfo s in ModelDigest.Shapes)
        {
            var declared = s.Fields.Concat(s.Derived).ToList();
            if (declared.Distinct(StringComparer.Ordinal).Count() != declared.Count)
                problems.Add($"{s.Type.Name}: a property is listed twice");
            var actual = s.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string p in actual.Except(declared, StringComparer.Ordinal))
                problems.Add($"{s.Type.Name}.{p} is neither written nor named as derived: add it to a new digest scheme");
            foreach (string p in declared.Except(actual, StringComparer.Ordinal))
                problems.Add($"{s.Type.Name}.{p} is listed but is not a public property");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Drift_guard_every_model_type_a_written_field_holds_has_a_shape()
    {
        var shaped = ModelDigest.Shapes.Select(s => s.Type).ToHashSet();
        var problems = new List<string>();
        foreach (ModelDigest.ShapeInfo s in ModelDigest.Shapes)
            foreach (string f in s.Fields)
            {
                Type t = s.Type.GetProperty(f, BindingFlags.Public | BindingFlags.Instance)!.PropertyType;
                foreach (Type inner in Unwrap(t))
                    if (inner.Namespace?.StartsWith("GridSim", StringComparison.Ordinal) == true && !inner.IsEnum && !shaped.Contains(inner))
                        problems.Add($"{s.Type.Name}.{f} holds {inner.Name}, which has no shape");
            }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        static IEnumerable<Type> Unwrap(Type t)
        {
            Type? n = Nullable.GetUnderlyingType(t);
            if (n is not null) { yield return n; yield break; }
            if (t.IsGenericType)
            {
                foreach (Type a in t.GetGenericArguments()) foreach (Type x in Unwrap(a)) yield return x;
                yield break;
            }
            yield return t;
        }
    }

    // ---------------------------------------------------------------- the passport

    [Fact]
    public void A_recorded_passport_verifies_and_reads_back_to_the_same_bytes()
    {
        (CaseEditor ed, ModelPassport p) = ThreeEdits();
        byte[] bytes = p.ToBytes();
        PassportVerification v = PassportFile.VerifyBytes(bytes);
        Assert.True(v.IsValid, v.Reason);
        Assert.Equal(4, v.VerifiedCount);
        Assert.Equal(p.Head, v.HeadHash);
        Assert.Equal(ModelDigest.Of(ed.Model), v.HeadState!.Model);
        Assert.Equal(bytes, ModelPassport.From(v, "test").ToBytes());
        Assert.True(bytes.All(b => b is >= 0x20 and < 0x7F or (byte)'\n'), "a passport line is plain ASCII");
    }

    [Fact]
    public void The_same_changes_give_the_same_passport_bytes()
    {
        Assert.Equal(ThreeEdits().Passport.ToBytes(), ThreeEdits().Passport.ToBytes());
    }

    [Fact]
    public void Recording_changes_no_bit_of_the_model()
    {
        (CaseEditor recorded, _) = ThreeEdits();
        var plain = new CaseEditor(IeeeCases.Case9());
        string gen = plain.Elements(ElementKind.Generator)[1].Key;
        plain.Set(ElementKind.Generator, gen, [V("pg", 163.0000000000001), V("vg", 1.0250000000000001)]);
        plain.Add(ElementKind.Bus, "100", [V("base_kv", 345), V("type", 1)]);
        plain.Add(ElementKind.Branch, "9-100:1", [V("x", 0.0625), V("r", 0.01)]);
        Assert.Equal(ModelDigest.Encode(plain.Model), ModelDigest.Encode(recorded.Model));
        Assert.Equal(ModelFingerprint.Of(plain.Model), ModelFingerprint.Of(recorded.Model));
    }

    [Fact]
    public void Every_value_survives_the_passport_to_the_bit()
    {
        var awkward = new List<double>
        {
            0.1, -0.0, 0.0, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, 2.2250738585072009e-308,
            1.0 / 3.0, Math.BitIncrement(1.0), Math.BitDecrement(1.0), 123456789.123456789, 1e-300, -7.5e-310,
        };
        var rng = new Random(20261207);
        for (int i = 0; i < 10_000; i++)
        {
            double d = BitConverter.Int64BitsToDouble(rng.NextInt64());
            if (double.IsFinite(d)) awkward.Add(d);
        }
        foreach (double d in awkward)
            Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits(PassportOps.FromBits(PassportOps.Bits(d))));

        // And through a recorded edit, the file, a read-back and a replay.
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case9());
        string gen = ed.Elements(ElementKind.Generator)[0].Key;
        foreach (double d in awkward.Take(14).Where(x => x >= 0 && x < 1e6))
        {
            r.Set(ElementKind.Generator, gen, [V("pg", d)], Hand);
            Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits((double)ed.Get(ElementKind.Generator, gen, "pg")!));
        }
        PassportVerification v = PassportFile.VerifyBytes(p.ToBytes());
        Assert.True(v.IsValid, v.Reason);
        PassportReplayResult replay = PassportReplay.Replay(v.Entries, new CaseEditor(IeeeCases.Case9()));
        Assert.Equal(PassportReplayStatus.Reproduced, replay.Status);
    }

    [Fact]
    public void A_refused_change_records_nothing_and_changes_nothing()
    {
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case9());
        string before = ModelDigest.Of(ed.Model);
        Assert.Throws<CaseEditException>(() => r.Set(ElementKind.Bus, "1", [V("no_such_attribute", 1)], Hand));
        Assert.Throws<PassportException>(() => r.Set(ElementKind.Bus, "5", [V("vm", 1.01)],
            new PassportProvenance(ProvenanceTag.Counterfactual, "a what-if")));
        Assert.Throws<PassportException>(() => r.Set(ElementKind.Bus, "5", [V("vm", 1.01)],
            new PassportProvenance(ProvenanceTag.CuratedPlaceholder, "a guess with no marker")));
        Assert.Equal(1, p.Count);
        Assert.Equal(0, ed.Revision);
        Assert.Equal(before, ModelDigest.Of(ed.Model));
    }

    [Fact]
    public void A_model_changed_behind_the_recorder_is_detached_and_refused()
    {
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case9());
        ed.Set(ElementKind.Bus, "5", [V("vm", 1.01)]);
        Assert.Throws<PassportException>(() => r.Set(ElementKind.Bus, "5", [V("vm", 1.02)], Hand));
        Assert.Throws<PassportException>(() => r.Note(Hand));
        Assert.Throws<PassportException>(() => new PassportRecorder(ed, p, Tool));
        Assert.Throws<PassportException>(() => p.RequireBound(ed.Model));
    }

    [Fact]
    public void Effective_provenance_is_the_weakest_change_and_never_rises()
    {
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case9());
        Assert.Equal(ProvenanceTag.Recorded, p.EffectiveProvenance);
        r.Note(new PassportProvenance(ProvenanceTag.CuratedPlaceholder, "reviewer query [VERIFY]"));
        Assert.Equal(ProvenanceTag.Recorded, p.EffectiveProvenance);   // a note changes nothing
        r.Set(ElementKind.Bus, "5", [V("vm", 1.01)], Hand);
        Assert.Equal(ProvenanceTag.Synthetic, p.EffectiveProvenance);
        r.Set(ElementKind.Bus, "5", [V("vm", 1.0)], new PassportProvenance(ProvenanceTag.Recorded, "back to the published value"));
        Assert.Equal(ProvenanceTag.Synthetic, p.EffectiveProvenance);   // trust only moves down
        r.Set(ElementKind.Bus, "6", [V("vm", 1.0)], new PassportProvenance(ProvenanceTag.CuratedPlaceholder, "[VERIFY] unsourced"));
        Assert.Equal(ProvenanceTag.CuratedPlaceholder, p.EffectiveProvenance);
    }

    [Fact]
    public void Cascades_and_automatic_changes_are_recorded_as_effects_and_replay()
    {
        (CaseEditor ed, ModelPassport p, PassportRecorder r) = Start(IeeeCases.Case14());
        // A unit on a PQ bus makes it PV: logged by the object model as its own change, so the passport holds two effects.
        PassportEntry add = r.Add(ElementKind.Generator, "14:1", [V("pg", 5), V("vg", 1.02)], Hand);
        Assert.Contains(add.Ops[0].Effects, f => f.Element == "bus" && f.Attr == "type");
        r.Delete(ElementKind.Bus, "14", cascade: true, Hand);
        Assert.True(p.Entries[^1].Ops[0].Effects.Count > 1);
        PassportReplayResult replay = PassportReplay.Replay(PassportFile.VerifyBytes(p.ToBytes()).Entries, new CaseEditor(IeeeCases.Case14()));
        Assert.Equal(PassportReplayStatus.Reproduced, replay.Status);
        Assert.Equal(p.Count, replay.ReproducedCount);
    }

    // ---------------------------------------------------------------- verification: every damage at its own entry

    private static List<string> Lines(ModelPassport p) =>
        Encoding.ASCII.GetString(p.ToBytes()).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static byte[] Join(IEnumerable<string> lines) => Encoding.ASCII.GetBytes(string.Concat(lines.Select(l => l + "\n")));

    private static PassportVerification Check(byte[] bytes, AuditAnchor? anchor = null) => PassportFile.VerifyBytes(bytes, anchor);

    [Fact]
    public void An_edited_entry_is_found_at_that_entry()
    {
        List<string> lines = Lines(ThreeEdits().Passport);
        lines[2] = lines[2].Replace("\"note\":\"hand edit for a study\"", "\"note\":\"hand edit for a stud!\"", StringComparison.Ordinal);
        PassportVerification v = Check(Join(lines));
        Assert.False(v.IsValid);
        Assert.Equal(2, v.FirstBrokenIndex);
        Assert.Contains("recomputed", v.Reason);
    }

    [Fact]
    public void An_edited_and_rehashed_entry_is_found_at_the_next_entry()
    {
        (_, ModelPassport p) = ThreeEdits();
        PassportEntry e = p.Entries[1];
        PassportEntry forged = e with { Provenance = new PassportProvenance(ProvenanceTag.Recorded, "now claimed recorded") };
        forged = forged with { Hash = PassportFile.ComputeHash(forged) };
        List<string> lines = Lines(p);
        lines[1] = Encoding.ASCII.GetString(PassportFile.Encode(forged)).TrimEnd('\n');
        PassportVerification v = Check(Join(lines));
        Assert.False(v.IsValid);
        Assert.Equal(2, v.FirstBrokenIndex);
        Assert.Contains("prevHash", v.Reason);
    }

    [Fact]
    public void Deletion_reordering_blank_lines_crlf_a_bom_a_torn_line_and_respacing_are_each_found()
    {
        List<string> lines = Lines(ThreeEdits().Passport);
        byte[] clean = Join(lines);

        var deleted = new List<string>(lines); deleted.RemoveAt(2);
        Assert.Equal(2, Check(Join(deleted)).FirstBrokenIndex);

        var reordered = new List<string> { lines[0], lines[2], lines[1], lines[3] };
        Assert.Equal(1, Check(Join(reordered)).FirstBrokenIndex);

        byte[] blank = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(clean).Replace(lines[1] + "\n", lines[1] + "\n\n", StringComparison.Ordinal));
        Assert.Equal(2, Check(blank).FirstBrokenIndex);

        byte[] crlf = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(clean).Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(0, Check(crlf).FirstBrokenIndex);

        byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(clean).ToArray();
        Assert.Equal(0, Check(bom).FirstBrokenIndex);

        Assert.Equal(3, Check(clean[..^1]).FirstBrokenIndex);

        var spaced = new List<string>(lines) { [1] = lines[1].Replace("\"seq\":1,", "\"seq\": 1,", StringComparison.Ordinal) };
        PassportVerification s = Check(Join(spaced));
        Assert.Equal(1, s.FirstBrokenIndex);
        Assert.Contains("canonical", s.Reason);

        Assert.True(Check(clean).IsValid);
    }

    [Fact]
    public void Tail_truncation_and_a_whole_rewrite_are_caught_by_the_anchor_only()
    {
        (_, ModelPassport p) = ThreeEdits();
        AuditAnchor anchor = p.Anchor;
        List<string> lines = Lines(p);
        byte[] cut = Join(lines.Take(3));
        Assert.True(Check(cut).IsValid);
        Assert.False(Check(cut, anchor).IsValid);

        // A rewrite from the origin with different edits verifies alone and fails the anchor.
        (CaseEditor _, ModelPassport other, PassportRecorder r) = Start(IeeeCases.Case9());
        r.Set(ElementKind.Bus, "5", [V("vm", 1.01)], Hand);
        r.Set(ElementKind.Bus, "6", [V("vm", 1.01)], Hand);
        r.Set(ElementKind.Bus, "7", [V("vm", 1.01)], Hand);
        Assert.True(Check(other.ToBytes()).IsValid);
        Assert.False(Check(other.ToBytes(), anchor).IsValid);
        Assert.True(Check(p.ToBytes(), anchor).IsValid);
    }

    [Fact]
    public void Chain_rules_hold_even_for_a_correctly_hashed_forgery()
    {
        (_, ModelPassport p) = ThreeEdits();
        // A note that claims to change the model, rehashed so that only the chain rule can catch it.
        PassportEntry last = p.Entries[^1];
        var note = new PassportEntry(p.Count, PassportEntryKind.Note, ModelDigest.Scheme, last.After,
            new PassportState(new string('a', 64), null), Tool, [], Hand, [], PassportLinks.None, p.Head, new string('0', 64));
        note = note with { Hash = PassportFile.ComputeHash(note) };
        PassportVerification v = Check(p.ToBytes().Concat(PassportFile.Encode(note)).ToArray());
        Assert.Equal(p.Count, v.FirstBrokenIndex);
        Assert.Contains("note changes the model", v.Reason);

        // A change whose before state is not where the previous entry left the model.
        var gap = new PassportEntry(p.Count, PassportEntryKind.Edit, ModelDigest.Scheme, new PassportState(new string('b', 64), null),
            last.After, Tool, [PassportOps.Set(ElementKind.Bus, "5", [V("vm", 1)])], Hand, [], PassportLinks.None, p.Head, new string('0', 64));
        gap = gap with { Hash = PassportFile.ComputeHash(gap) };
        Assert.Contains("before state", Check(p.ToBytes().Concat(PassportFile.Encode(gap)).ToArray()).Reason);
    }

    // ---------------------------------------------------------------- replay

    private static IReadOnlyList<PassportEntry> Rehash(IReadOnlyList<PassportEntry> entries)
    {
        var o = new List<PassportEntry>();
        string prev = PassportFile.Genesis;
        foreach (PassportEntry e in entries)
        {
            PassportEntry x = e with { PrevHash = prev };
            x = x with { Hash = PassportFile.ComputeHash(x) };
            o.Add(x);
            prev = x.Hash;
        }
        return o;
    }

    [Fact]
    public void Replay_reproduces_every_digest_and_names_the_first_entry_that_does_not()
    {
        (_, ModelPassport p) = ThreeEdits();
        Assert.Equal(PassportReplayStatus.Reproduced, PassportReplay.Replay(p.Entries, new CaseEditor(IeeeCases.Case9())).Status);

        // Another origin model.
        PassportReplayResult wrongOrigin = PassportReplay.Replay(p.Entries, new CaseEditor(IeeeCases.Case14()));
        Assert.Equal(PassportReplayStatus.NotReproduced, wrongOrigin.Status);
        Assert.Equal(0, wrongOrigin.Index);

        // An operation value moved by one ulp, with the chain made consistent again: only replay can see it.
        var entries = p.Entries.ToList();
        PassportOp op = entries[1].Ops[0];
        PassportValue first = op.Values[0];
        string ulp = PassportOps.Bits(Math.BitIncrement(PassportOps.FromBits(first.Bits)));
        entries[1] = entries[1] with { Ops = [op with { Values = [first with { Bits = ulp }, .. op.Values.Skip(1)] }] };
        IReadOnlyList<PassportEntry> forged = Rehash(entries);
        Assert.True(Check(forged.SelectMany(PassportFile.Encode).ToArray()).IsValid);
        PassportReplayResult r = PassportReplay.Replay(forged, new CaseEditor(IeeeCases.Case9()));
        Assert.Equal(PassportReplayStatus.NotReproduced, r.Status);
        Assert.Equal(1, r.Index);
        Assert.Equal(1, r.ReproducedCount);
    }

    [Fact]
    public void Replay_refuses_an_origin_that_was_already_edited_and_entries_it_cannot_run()
    {
        (_, ModelPassport p) = ThreeEdits();
        var used = new CaseEditor(IeeeCases.Case9());
        used.Set(ElementKind.Bus, "5", [V("vm", 1.01)]);
        Assert.Equal(PassportReplayStatus.CannotReplay, PassportReplay.Replay(p.Entries, used).Status);

        var other = p.Entries.Select(e => e with { Scheme = "gridsim-model-digest/999" }).ToList();
        Assert.Equal(PassportReplayStatus.CannotReplay, PassportReplay.Replay(Rehash(other), new CaseEditor(IeeeCases.Case9())).Status);
    }

    // ---------------------------------------------------------------- the file writer and the anchor tools

    [Fact]
    public void The_writer_appends_durably_holds_one_lock_and_refuses_a_damaged_file()
    {
        string path = Path.Combine(_dir, "case9.m.passport");
        GridModel model = IeeeCases.Case9();
        ModelPassport p = ModelPassport.Begin(model, "builtin", null, Recorded, Tool);
        using (PassportWriter w = PassportWriter.Open(path))
        {
            w.Append(p.Entries[0]);
            var ed = new CaseEditor(model);
            var r = new PassportRecorder(ed, p, Tool, w);
            r.Set(ElementKind.Bus, "5", [V("vm", 1.01)], Hand);
            Assert.Throws<InvalidOperationException>(() => PassportWriter.Open(path));
            Assert.Equal(p.Count, w.Count);
        }
        Assert.Equal(p.ToBytes(), File.ReadAllBytes(path));
        Assert.True(PassportFile.Verify(path, p.Anchor).IsValid);

        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^1]);
        Assert.Throws<PassportException>(() => PassportWriter.Open(path));
        Assert.Equal(p.ToBytes()[..^1], File.ReadAllBytes(path));   // a damaged passport is left untouched
    }

    [Fact]
    public void The_audit_logs_anchor_file_and_signed_anchor_serve_a_passport_unchanged()
    {
        (_, ModelPassport p) = ThreeEdits();
        PassportVerification v = Check(p.ToBytes());
        string anchorPath = Path.Combine(_dir, "p.anchor");
        AuditAnchorFile.Write(anchorPath, v.Anchor);
        Assert.Equal(v.Anchor, AuditAnchorFile.ReadIfExists(anchorPath));

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string line = SignedAuditAnchor.SignV2(v.Anchor, v.FirstHash, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), key);
        Assert.True(SignedAuditAnchor.VerifyStrict(v.Anchor, v.FirstHash, line, key, out string reason, out bool legacy, out _), reason);
        Assert.False(legacy);
    }
}
