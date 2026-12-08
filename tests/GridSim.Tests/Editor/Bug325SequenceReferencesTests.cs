using GridSim.Core.IO.Json.CaseEditing;
using Xunit;

namespace GridSim.Tests.Editor;

/// <summary>
/// Bug #325: the case editor knew nothing of the v2 network arrays motors, lineWindings, machineZeroSequence and
/// zeroSequenceMutuals, so deleting or renaming a bus, line or generator they name was allowed and not cascaded, and
/// the v2 save checks did not look at them. They stay text (not editor sections; MotorStartV2RowsTests pins that), but
/// their references are now indexed: a bus or line they name cannot be deleted, a rename carries them along, a
/// generator they name keeps its name, and V2CaseChecks resolves them as the v2 loader does.
/// </summary>
public sealed class Bug325SequenceReferencesTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug325-" + Guid.NewGuid().ToString("N"));

    public Bug325SequenceReferencesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private const string Network = """
{
  "schema": "gridsim-network/2",
  "description": "Bug 325 fixture: a motor and the three fault-sequence arrays. Hand-written, not a real network.",
  "buses": [
    { "id": 1, "name": "A", "baseKv": 33, "type": "slack", "vm": 1.0 },
    { "id": 2, "name": "B", "baseKv": 33, "type": "pv", "vm": 1.0 },
    { "id": 3, "name": "C", "baseKv": 33, "type": "pq" }
  ],
  "generators": [
    { "name": "G1", "bus": 1, "type": "ccgt", "role": "slack", "capacityMva": 100, "outputMw": 10, "voltageSetpoint": 1.0 },
    { "name": "G2", "bus": 2, "type": "ocgt", "role": "pv", "capacityMva": 50, "outputMw": 20, "voltageSetpoint": 1.0 }
  ],
  "demands": [
    { "name": "Load C", "bus": 3, "pMw": 25, "powerFactor": 0.95 }
  ],
  "lines": [
    { "name": "L12", "from": 1, "to": 2, "rPu": 0.01, "xPu": 0.05, "ratingMva": 60 },
    { "name": "L23", "from": 2, "to": 3, "rPu": 0.01, "xPu": 0.05, "ratingMva": 60 },
    { "name": "L13", "from": 1, "to": 3, "rPu": 0.02, "xPu": 0.08, "ratingMva": 60 }
  ],
  "motors": [
    { "name": "M1", "bus": BUS, "ratedMva": 5, "ratedKv": 33, "raPu": 0.01, "xaPu": 0.1, "xmPu": 3.0, "r1Pu": 0.012, "x1Pu": 0.08,
      "inertiaH": 0.6, "loadTorque": { "quadraticPu": 0.7 } }
  ],
  "lineWindings": [
    { "line": "WOUND", "windings": { "from": "WyeGrounded", "to": "Delta" } }
  ],
  "machineZeroSequence": [
    { "generator": "EARTHED", "rPu": 0.0, "xPu": 0.05 }
  ],
  "zeroSequenceMutuals": [
    { "lineA": "L23", "lineB": "MUTUAL", "rPu": 0.0, "xPu": 0.02 }
  ]
}
""";

    private CaseSession Open(int bus = 3, string wound = "L12", string earthed = "G2", string mutual = "L13")
    {
        string text = Network.Replace("BUS", bus.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("WOUND", wound, StringComparison.Ordinal).Replace("EARTHED", earthed, StringComparison.Ordinal)
            .Replace("MUTUAL", mutual, StringComparison.Ordinal);
        string path = Path.Combine(_dir, "seq.network.json");
        File.WriteAllText(path, text);
        return CaseSession.OpenV2(path, CaseSessionTests.Unlimited());
    }

    private static RecordRef Rec(CaseSession s, string arrayPointer, int index) => new(s.Doc("seq.network.json").Id, arrayPointer, index);

    [Fact]
    public void A_case_whose_sequence_references_resolve_passes_the_checks_and_its_arrays_stay_text()
    {
        CaseSession s = Open();
        (List<SaveProblem> errors, _) = V2CaseChecks.Run(s);
        Assert.Empty(errors);
        Assert.DoesNotContain(s.Collections, c => c.Role is "motors" or "lineWindings" or "machineZeroSequence" or "zeroSequenceMutuals");

        ReferenceIndex ix = ReferenceIndex.Build(s);
        Assert.Contains(ix.BusReferrers(3), r => r.Record.ArrayPointer == "/motors" && r.Field == "bus");
        Assert.Contains(ix.BranchReferrers("L12"), r => r.Record.ArrayPointer == "/lineWindings" && r.Field == "line");
        Assert.Contains(ix.BranchReferrers("L23"), r => r.Record.ArrayPointer == "/zeroSequenceMutuals" && r.Field == "lineA");
        Assert.Contains(ix.BranchReferrers("L13"), r => r.Record.ArrayPointer == "/zeroSequenceMutuals" && r.Field == "lineB");
        Assert.Single(ix.GeneratorReferrers("G2"));
        Assert.Empty(ix.GeneratorReferrers("G1"));
    }

    [Fact]
    public void A_bus_or_line_they_name_cannot_be_deleted()
    {
        CaseSession s = Open();
        OpResult bus = CaseOps.DeleteRecord(s, Rec(s, "/buses", 2));
        Assert.False(bus.Ok, bus.Message);
        Assert.Contains("Delete refused", bus.Message, StringComparison.Ordinal);
        OpResult line = CaseOps.DeleteRecord(s, Rec(s, "/lines", 0));
        Assert.False(line.Ok, line.Message);
    }

    [Fact]
    public void A_rename_carries_the_sequence_references_along()
    {
        CaseSession s = Open();
        OpResult line = CaseOps.RenameKey(s, Rec(s, "/lines", 0), "L12-new");
        Assert.True(line.Changed, line.Message);
        OpResult bus = CaseOps.RenameKey(s, Rec(s, "/buses", 2), "30");
        Assert.True(bus.Changed, bus.Message);
        string text = s.Doc("seq.network.json").Text.RawText(s.Doc("seq.network.json").Text.Root);
        Assert.Contains("\"line\": \"L12-new\"", text, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"M1\", \"bus\": 30,", text, StringComparison.Ordinal);
        (List<SaveProblem> errors, _) = V2CaseChecks.Run(s);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_generator_named_by_machine_zero_sequence_keeps_its_name_and_cannot_be_deleted()
    {
        CaseSession s = Open();
        int doc = s.Doc("seq.network.json").Id;
        OpResult rename = CaseOps.SetField(s, doc, "/generators/1", "name", "G2b");
        Assert.False(rename.Ok, rename.Message);
        Assert.Contains("1 machineZeroSequence entr(ies) refer to this generator by its name, so it cannot change", rename.Message, StringComparison.Ordinal);
        Assert.False(CaseOps.DeleteRecord(s, Rec(s, "/generators", 1)).Ok);
        // A generator no entry names is edited as before.
        Assert.True(CaseOps.SetField(s, doc, "/generators/0", "name", "G1b").Changed);
    }

    [Fact]
    public void Unresolved_sequence_references_are_save_errors_in_the_loader_words()
    {
        CaseSession s = Open(bus: 9, wound: "nope", earthed: "ghost", mutual: "L12");
        (List<SaveProblem> errors, _) = V2CaseChecks.Run(s);
        Assert.Contains(errors, e => e.Pointer == "/motors/0/bus" && e.Message == "bus 9 does not exist in any network file of the case.");
        Assert.Contains(errors, e => e.Pointer == "/lineWindings/0/line" && e.Message == "there is no line named 'nope' in the case's lines.");
        Assert.Contains(errors, e => e.Pointer == "/machineZeroSequence/0/generator" && e.Message == "there is no generator named 'ghost' in the case's generators.");
        Assert.DoesNotContain(errors, e => e.Pointer.StartsWith("/zeroSequenceMutuals", StringComparison.Ordinal));
    }
}
