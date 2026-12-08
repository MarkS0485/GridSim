using System.Text;
using System.Text.Json;
using GridSim.Core.Dynamics.Models;
using GridSim.Core.Dynamics.Models.Wecc;
using GridSim.Core.Interpose;
using GridSim.Core.Interpose.Protocols;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim;
using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.IO.Comtrade;
using GridSim.Core.IO.Json;
using GridSim.Core.IO.Json.CaseEditing;
using GridSim.Core.IO.Json.Overlay;
using GridSim.Core.IO.Matpower;
using GridSim.Core.IO.Provenance;
using GridSim.Core.IO.Psse;
using GridSim.Core.IO.PyPsa;
using GridSim.Core.IO.Scl;
using GridSim.Core.Model;
using GridSim.Tests.Editor;
using GridSim.Tests.Ui;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// GPT bug hunt, IO batch 6b (2026-12-05): the guards and read-only results of GridSim.Core.IO, second half (v2 case
/// folder links, COMTRADE, machine dynamics, the case editor, provenance manifests, CGMES DY and GL, JSON writers, Modbus,
/// PyPSA boundaries, harmonic sources, RAWX, MATPOWER, SCL, IEC 104). Each test names its tracker id. Every valid input
/// is read exactly as before; these cases are malformed inputs that used to be accepted, or results a caller could change
/// by casting them back to their mutable collections.
/// </summary>
public sealed class IoBatch6bGuardTests
{
    // ------------------------------------------------------------------------------------------------ v2 case folder

    [Fact]
    public void Bug895_a_link_inside_the_folder_to_a_link_leading_out_is_not_inside()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6b-");
        string caseDir = dir.File("case");
        string outside = dir.File("outside");
        Directory.CreateDirectory(caseDir);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "net.json"), "{}");
        string second = Path.Combine(caseDir, "b");   // inside, leading out
        string first = Path.Combine(caseDir, "a");    // inside, leading to the second link
        try
        {
            Directory.CreateSymbolicLink(second, outside);
            Directory.CreateSymbolicLink(first, second);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }   // no link rights here
        Assert.False(V2CaseLoader.IsInside(caseDir, Path.Combine(first, "net.json")));
        Assert.False(V2CaseLoader.IsInside(caseDir, Path.Combine(second, "net.json")));
        Assert.True(V2CaseLoader.IsInside(caseDir, Path.Combine(caseDir, "plain.json")));
    }

    // ------------------------------------------------------------------------------------------------ COMTRADE

    private static string Cfg(string freq, string rates) =>
        $"STN,DEV,1999\n1,1A,0D\n1,IA,A,,A,1,0,0,-32768,32767,1,1,P\n{freq}\n{rates}\n01/01/2020,00:00:00.000000\n01/01/2020,00:00:00.000000\nASCII\n1\n";

    [Fact]
    public void Bug938_a_comtrade_sample_number_below_1_is_refused()
    {
        byte[] ok = Encoding.ASCII.GetBytes("1,0,5\n2,1000,6\n");
        Assert.Equal(new[] { 1, 2 }, ComtradeReader.Parse(Cfg("50", "1\n1000,2"), ok).SampleNumbers);
        var zero = Assert.Throws<InvalidDataException>(() => ComtradeReader.Parse(Cfg("50", "1\n1000,2"), Encoding.ASCII.GetBytes("0,,5\n1,,6\n")));
        Assert.Contains("sample number 0 is below 1", zero.Message, StringComparison.Ordinal);
        var negative = Assert.Throws<InvalidDataException>(() => ComtradeReader.Parse(Cfg("50", "1\n1000,2"), Encoding.ASCII.GetBytes("-3,,5\n")));
        Assert.Contains("sample number -3 is below 1", negative.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1024_a_comtrade_line_frequency_not_above_0_and_a_negative_rate_are_refused()
    {
        byte[] data = Encoding.ASCII.GetBytes("1,0,5\n2,1000,6\n");
        var freq = Assert.Throws<InvalidDataException>(() => ComtradeReader.Parse(Cfg("0", "1\n1000,2"), data));
        Assert.Contains("the line frequency is 0; it must be above 0", freq.Message, StringComparison.Ordinal);
        var rate = Assert.Throws<InvalidDataException>(() => ComtradeReader.Parse(Cfg("50", "1\n-1000,2"), data));
        Assert.Contains("the sampling rate is -1000", rate.Message, StringComparison.Ordinal);
        // A rate of 0 (time-stamped samples) is read as before.
        Assert.Equal(2, ComtradeReader.Parse(Cfg("50", "0\n0,2"), data).SampleNumbers.Count);
    }

    // ------------------------------------------------------------------------------------------------ read-only results

    [Fact]
    public void Bug945_a_machine_dynamics_set_publishes_read_only_collections()
    {
        var entries = new List<MachineDynamicsEntry>();
        var set = new MachineDynamicsSet("n", "p", entries);
        Assert.True(((ICollection<MachineDynamicsEntry>)set.Entries).IsReadOnly);
        MachineDynamicsSet withAll = set
            .WithRenewables(new Dictionary<int, WeccPlant>())
            .WithDynamicLoads(new List<DynamicLoadData>())
            .WithDevices(new Dictionary<int, RmsFactsData>(), new List<RmsNetworkDeviceData>());
        Assert.True(((ICollection<KeyValuePair<int, WeccPlant>>)withAll.Renewables).IsReadOnly);
        Assert.True(((ICollection<KeyValuePair<int, RmsFactsData>>)withAll.Facts).IsReadOnly);
        Assert.True(((ICollection<DynamicLoadData>)withAll.DynamicLoads).IsReadOnly);
        Assert.True(((ICollection<RmsNetworkDeviceData>)withAll.NetworkDevices).IsReadOnly);
        Assert.True(((ICollection<MachineDynamicsEntry>)withAll.Entries).IsReadOnly);
    }

    [Fact]
    public void Bug960_a_parsed_provenance_manifest_cannot_be_changed_through_a_cast()
    {
        const string json = """
            { "schema": "gridsim-provenance/1", "case": "c",
              "sources": [ { "id": "s", "title": "t", "publisher": "p", "url": "u", "licence": "l", "published": false } ],
              "buses": { "1": [ "s" ] }, "branches": { "L1": [ "s" ] }, "generators": {} }
            """;
        ProvenanceManifest m = ProvenanceManifest.Parse(json);
        Assert.False(m.IsPublic(m.Buses[1]));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, ProvenanceSource>)m.Sources)["s"] = m.Sources["s"] with { Published = true });
        Assert.Throws<NotSupportedException>(() => ((IList<string>)m.Buses[1]).Add("s"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, IReadOnlyList<string>>)m.Branches).Remove("L1"));
        Assert.False(m.IsPublic(m.Buses[1]));
    }

    [Fact]
    public void Bug976_the_overlay_kind_policy_is_read_only()
    {
        // Checked without changing anything: the specs are the bundled set every other test shares.
        OverlayKindSpec spec = BundledSchemas.OverlayKinds().Find("switchingDevice")!;
        Assert.True(((ICollection<KeyValuePair<string, OverlayRefSpec>>)spec.Refs).IsReadOnly);
        Assert.True(((ICollection<string>)spec.ParentKinds).IsReadOnly);
        foreach (OverlayRefSpec role in spec.Refs.Values)
            Assert.True(((ICollection<string>)role.RecordKinds).IsReadOnly);
    }

    [Fact]
    public void Bug977_a_checked_asset_overlay_publishes_read_only_records()
    {
        using JsonDocument doc = JsonDocument.Parse("""
            { "records": [ { "id": "a", "kind": "substation", "refs": { "bus": { "bus": 1 } }, "params": {} } ] }
            """);
        CaseAssetOverlay overlay = CaseAssetOverlay.FromCheckedDocuments(new[] { ("a.assets.json", doc.RootElement) });
        Assert.True(((ICollection<AssetOverlayRecord>)overlay.Records).IsReadOnly);
        Assert.True(((ICollection<string>)overlay.Documents).IsReadOnly);
        Assert.True(((ICollection<AssetOverlayRef>)overlay.Records[0].Refs).IsReadOnly);
        Assert.Same(overlay.Records[0], overlay.Find("a"));
    }

    // ------------------------------------------------------------------------------------------------ case editor

    [Fact]
    public void Bug955_renaming_a_line_to_a_blank_name_is_refused()
    {
        using var f = new UiOverlayFixture(withOverlay: false);
        CaseSession s = CaseSession.OpenV2(f.ManifestPath, CaseSessionTests.Unlimited());
        RecordCollection lines = s.CollectionsOf(CaseRoles.Lines).First();
        var line = new RecordRef(lines.Document, lines.ArrayPointer, 0);
        int depth = s.UndoDepth;
        OpResult blank = CaseOps.RenameKey(s, line, "   ");
        Assert.False(blank.Ok);
        Assert.Contains("would not be valid", blank.Message, StringComparison.Ordinal);
        Assert.Equal(depth, s.UndoDepth);
        Assert.True(CaseOps.RenameKey(s, line, "L renamed").Ok);
    }

    // ------------------------------------------------------------------------------------------------ CGMES DY and GL

    private static string Dy(string body) =>
        $"<rdf:RDF xmlns:rdf=\"{CgmesVocabulary.Rdf}\" xmlns:cim=\"http://iec.ch/TC57/2013/CIM-schema-cim16#\">{body}</rdf:RDF>";

    [Fact]
    public void Bug967_a_mapped_dy_block_no_machine_reaches_is_refused()
    {
        var none = new Dictionary<string, CgmesMachineKey>(StringComparer.Ordinal);
        string orphan = Dy("""<cim:ExcSEXS rdf:ID="_ex1"><cim:DynamicsFunctionBlock.enabled>true</cim:DynamicsFunctionBlock.enabled></cim:ExcSEXS>""");
        var e1 = Assert.Throws<InvalidDataException>(() => CgmesDynamicsProfile.Read(new[] { orphan }, none));
        Assert.Contains("ExcSEXS 'ex1': it is linked to no machine dynamics model", e1.Message, StringComparison.Ordinal);
        string dangling = Dy("""<cim:GovSteam0 rdf:ID="_gov"><cim:TurbineGovernorDynamics.SynchronousMachineDynamics rdf:resource="#_nowhere" /></cim:GovSteam0>""");
        var e2 = Assert.Throws<InvalidDataException>(() => CgmesDynamicsProfile.Read(new[] { dangling }, none));
        Assert.Contains("GovSteam0 'gov': it is linked to no machine dynamics model", e2.Message, StringComparison.Ordinal);
        string noMachine = Dy("""<cim:SynchronousMachineSimplified rdf:ID="_smd"><cim:DynamicsFunctionBlock.enabled>true</cim:DynamicsFunctionBlock.enabled></cim:SynchronousMachineSimplified>""");
        var e3 = Assert.Throws<InvalidDataException>(() => CgmesDynamicsProfile.Read(new[] { noMachine }, none));
        Assert.Contains("SynchronousMachineSimplified 'smd': it is linked to no SynchronousMachine", e3.Message, StringComparison.Ordinal);
        // An empty DY document still reads (no records).
        Assert.Empty(CgmesDynamicsProfile.Read(new[] { Dy("") }, none).Records);
    }

    private static (string Eq, string Gl, CimBridgeResult Bridge) GlCase()
    {
        GridModel m = Rc5Wp10CgmesProfilesTests.Wp10Case();
        CgmesWriteResult w = CgmesWriter.Write(m);
        var sites = Enumerable.Range(1, 9).Select(b => new GeoBusSite(b, 51.5 + 0.01 * b, -0.1 - 0.01 * b)).ToList();
        var geo = new GeoSidecar(sites, new[] { new GeoRoute(2, new[] { (51.51, -0.12), (51.52, -0.125) }) });
        string gl = Assert.Single(CgmesExtraProfiles.Write(m, w, new CgmesExtraOptions(new[] { CgmesProfileKind.GL }, Geo: geo)).Files).Text;
        return (w.Text, gl, CimGridModelBridge.Bridge(CimImporter.Parse(w.Text, CgmesWriter.ReadBackOptions), m.BaseMva, "back"));
    }

    [Fact]
    public void Bug968_972_a_gl_point_outside_wgs84_or_with_a_bad_sequence_number_is_refused()
    {
        (string eq, string gl, CimBridgeResult bridge) = GlCase();
        Assert.NotEmpty(CgmesGeographicalLocation.Read(new[] { eq, gl }, bridge).Geo.Sites);

        string lat = gl.Replace("<cim:PositionPoint.yPosition>51.51</cim:PositionPoint.yPosition>", "<cim:PositionPoint.yPosition>120</cim:PositionPoint.yPosition>", StringComparison.Ordinal);
        Assert.NotEqual(gl, lat);
        var e1 = Assert.Throws<InvalidDataException>(() => CgmesGeographicalLocation.Read(new[] { eq, lat }, bridge));
        Assert.Contains("yPosition (the latitude) 120 is outside -90..90 degrees", e1.Message, StringComparison.Ordinal);

        string seq = gl.Replace(">1</cim:PositionPoint.sequenceNumber>", ">first</cim:PositionPoint.sequenceNumber>", StringComparison.Ordinal);
        Assert.NotEqual(gl, seq);
        var e2 = Assert.Throws<InvalidDataException>(() => CgmesGeographicalLocation.Read(new[] { eq, seq }, bridge));
        Assert.Contains("sequenceNumber 'first' is not an integer", e2.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ JSON writers

    [Fact]
    public void Bug978_the_v1_writer_refuses_a_frequency_its_loader_refuses()
    {
        GridModel m = IeeeCases.Case9().CopyWith(frequencyHz: 0);
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6b-");
        var ex = Assert.Throws<InvalidDataException>(() => JsonCaseWriter.WriteDirectory(m, dir.File("v1")));
        Assert.Contains("system frequencyHz is 0; it must be above 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug978_1385_the_v2_writer_refuses_a_zero_voltage_limit_and_an_equipment_the_schema_has_not()
    {
        GridModel m = IeeeCases.Case9();
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6b-");
        GridModel vmin = m.CopyWith(buses: m.Buses.Select((b, i) => i == 0 ? b with { VminPu = 0.0, VmaxPu = 1.1 } : b).ToList());
        var e1 = Assert.Throws<InvalidDataException>(() => V2CaseWriter.Write(vmin, dir.File("a.case.json")));
        Assert.Contains("vminPu is 0", e1.Message, StringComparison.Ordinal);
        GridModel eq = m.CopyWith(branches: m.Branches.Select((b, i) => i == 0 ? b with { Equipment = "overhead" } : b).ToList());
        var e2 = Assert.Throws<InvalidDataException>(() => V2CaseWriter.Write(eq, dir.File("b.case.json")));
        Assert.Contains("equipment 'overhead'", e2.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.File("b.case.json")));
    }

    // ------------------------------------------------------------------------------------------------ Modbus

    private static byte[] MbRequest(int txn, int unit, byte fc, int start, int qty) => new byte[]
    {
        (byte)(txn >> 8), (byte)txn, 0, 0, 0, 6, (byte)unit, fc,
        (byte)(start >> 8), (byte)start, (byte)(qty >> 8), (byte)qty,
    };

    private static byte[] MbResponse(int txn, int unit, byte fc, params ushort[] regs)
    {
        var pdu = new List<byte> { fc, (byte)(regs.Length * 2) };
        foreach (ushort r in regs) { pdu.Add((byte)(r >> 8)); pdu.Add((byte)(r & 0xFF)); }
        int length = 1 + pdu.Count;
        var f = new List<byte> { (byte)(txn >> 8), (byte)txn, 0, 0, (byte)(length >> 8), (byte)length, (byte)unit };
        f.AddRange(pdu);
        return f.ToArray();
    }

    [Fact]
    public void Bug1011_a_zero_register_read_response_is_refused_and_ends_its_transaction()
    {
        var proto = new ModbusProtocol();
        Assert.Empty(proto.Decode(MbRequest(7, 1, 3, 100, 2), QualityFold.Default));
        var ex = Assert.Throws<InvalidDataException>(() => proto.Decode(MbResponse(7, 1, 3), QualityFold.Default));
        Assert.Contains("a function-3 response with no registers", ex.Message, StringComparison.Ordinal);
        // The id is free again: a new request under it is not ambiguous, and its response gets its addresses.
        Assert.Empty(proto.Decode(MbRequest(7, 1, 3, 200, 1), QualityFold.Default));
        IReadOnlyList<RtuPoint> points = proto.Decode(MbResponse(7, 1, 3, 42), QualityFold.Default);
        Assert.Equal(new[] { "MB:U1:3:@200" }, points.Select(p => p.Address).ToArray());
    }

    // ------------------------------------------------------------------------------------------------ PyPSA

    [Fact]
    public void Bug1337_a_boundary_naming_a_branch_twice_is_refused()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6b-");
        string path = dir.File("boundaries.json");
        var known = new HashSet<string>(StringComparer.Ordinal) { "L1", "L2" };
        File.WriteAllText(path, """[ { "name": "B1", "limitMw": 100, "branches": [ { "branch": "L1", "direction": 1 }, { "branch": "L2", "direction": -1 } ] } ]""");
        Assert.Equal(2, Assert.Single(PypsaGbReduced.ReadBoundaries(path, known)).Branches.Count);
        File.WriteAllText(path, """[ { "name": "B1", "limitMw": 100, "branches": [ { "branch": "L1", "direction": 1 }, { "branch": "L1", "direction": 1 } ] } ]""");
        var ex = Assert.Throws<InvalidDataException>(() => PypsaGbReduced.ReadBoundaries(path, known));
        Assert.Contains("boundary 'B1' names branch 'L1' more than once", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ harmonic sources

    [Fact]
    public void Bug1351_an_undefined_harmonic_provenance_is_refused()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6b-");
        string file = dir.File("h.json");
        File.WriteAllText(file, """{ "schema": "gridsim-harmonics/1", "case": "case9", "baseMva": 100, "sources": [ { "bus": 5, "sourceType": "x", "fundamentalCurrentPu": 0.5, "spectrum": [], "provenance": 99 } ] }""");
        var ex = Assert.Throws<InvalidDataException>(() => HarmonicSourceSet.Load(file));
        Assert.Contains("source #0 (bus 5) carries provenance 99, which is not a defined tag", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ RAWX

    private const string CaseId = "\"caseid\":{\"fields\":[\"ic\",\"sbase\",\"rev\",\"basfrq\",\"title1\",\"title2\"],\"data\":[0,100.0,35,50.0,\"T1\",\"T2\"]}";

    [Fact]
    public void Bug1386_1388_rawx_extra_case_values_and_a_section_that_is_not_an_object_are_refused()
    {
        string extra = "{\"network\":{\"caseid\":{\"fields\":[\"ic\",\"sbase\"],\"data\":[0,100.0,35]}}}";
        var e1 = Assert.Throws<InvalidDataException>(() => PsseRawParser.ParseWithDiagnostics(extra, "case"));
        Assert.Contains("section 'caseid' has 3 values for 2 fields", e1.Message, StringComparison.Ordinal);
        string nullLoad = "{\"network\":{\"load\":null," + CaseId + "}}";
        var e2 = Assert.Throws<InvalidDataException>(() => PsseRawParser.ParseWithDiagnostics(nullLoad, "case"));
        Assert.Contains("section 'load' is not an object", e2.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ MATPOWER

    [Fact]
    public void Bug1387_an_expression_on_a_matpower_matrix_literal_is_refused()
    {
        const string text = @"function mpc = expr
mpc.baseMVA = 100;
mpc.bus = [ 1 3 0 0 0 0 1 1 0 230 1 1.1 0.9; 2 1 50 10 0 0 1 1 0 230 1 1.1 0.9; ];
mpc.gen = [ 1 0 0 100 -100 1 100 1 200 0; ];
mpc.branch = [ 1 2 0.01 0.1 0 0 0 0 0 0 1 -360 360; ];";
        Assert.Equal(2, MatpowerParser.ParseWithDiagnostics(text, frequencyHz: 50).Model.Buses.Count);
        string scaled = text.Replace("0.9; ];\nmpc.gen", "0.9; ] * 2;\nmpc.gen", StringComparison.Ordinal).Replace("0.9; ];\r\nmpc.gen", "0.9; ] * 2;\r\nmpc.gen", StringComparison.Ordinal);
        Assert.NotEqual(text, scaled);
        var ex = Assert.Throws<InvalidDataException>(() => MatpowerParser.ParseWithDiagnostics(scaled, frequencyHz: 50));
        Assert.Contains("mpc.bus = [ ... ] is followed by '* 2'", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ SCL

    [Fact]
    public void Bug1398_an_scl_file_with_more_elements_than_the_limit_is_refused()
    {
        Assert.Equal(10_000_000, SclReader.MaxElements);
        byte[] xml = Encoding.UTF8.GetBytes($"<SCL xmlns=\"{SclReader.Namespace}\"><Header id=\"x\"/><Private/><Private/></SCL>");
        var ex = Assert.Throws<SclFormatException>(() => SclReader.Parse(xml, "big.scd", maxElements: 3));
        Assert.Contains("big.scd: more than 3 elements", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug1449_an_scl_params_sidecar_with_more_records_than_the_limit_is_refused()
    {
        var sb = new StringBuilder("{ \"format\": \"").Append(SclParams.Format).Append("\", \"loads\": [");
        for (int i = 0; i <= SclParams.MaxItems; i++) sb.Append(i == 0 ? "{}" : ",{}");
        sb.Append("] }");
        var ex = Assert.Throws<InvalidDataException>(() => SclParams.Read(sb.ToString()));
        Assert.Contains("hold 1000001 records; at most 1000000 are read", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ IEC 104

    private static byte[] Apdu(byte[] asdu)
        => new byte[] { 0x68, (byte)(4 + asdu.Length), 0x00, 0x00, 0x00, 0x00 }.Concat(asdu).ToArray();

    private static byte[] StepAsdu(byte cot) => new byte[] { 5, 0x01, cot, 0x00, 0x01, 0x00, 0x0A, 0x00, 0x00, 0x05, 0x00 };

    [Theory]
    [InlineData(0)]    // not used
    [InlineData(14)]   // reserved
    [InlineData(19)]
    [InlineData(42)]
    [InlineData(43)]
    public void Bug1438_an_undefined_iec104_cause_gives_invalid_points(int cot)
    {
        var proto = new Iec104Protocol();
        RtuPoint p = Assert.Single(proto.Decode(Apdu(StepAsdu((byte)cot)), new QualityFold()));
        Assert.True(p.Quality.HasFlag(RtuQuality.Invalid));
        Assert.Equal(1, proto.RefusedCausePoints);
    }

    [Theory]
    [InlineData(1)]    // periodic
    [InlineData(13)]
    [InlineData(41)]
    [InlineData(48)]   // the private range stays live
    public void Bug1438_a_defined_or_private_iec104_cause_still_gives_a_good_point(int cot)
    {
        var proto = new Iec104Protocol();
        RtuPoint p = Assert.Single(proto.Decode(Apdu(StepAsdu((byte)cot)), new QualityFold()));
        Assert.Equal(RtuQuality.Good, p.Quality);
        Assert.Equal(0, proto.RefusedCausePoints);
    }
}
