using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GridSim.Core.IO;
using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.IO.Cim.Shacl;
using GridSim.Core.IO.Cim.Study;
using GridSim.Core.IO.Cim.Zip;
using GridSim.Core.IO.Comtrade;
using GridSim.Core.IO.Dgs;
using GridSim.Core.IO.Json;
using GridSim.Core.IO.Matpower;
using GridSim.Core.IO.Psse;
using GridSim.Core.IO.PyPsa;
using GridSim.Core.IO.Scl;
using GridSim.Core.IO.Ucte;
using GridSim.Core.Model;
using GridSim.Tests.Substations;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, IO batch 6a (2026-12-05): the guards and defensive copies of GridSim.Core.IO, first half (PSS/E, CGMES,
/// SHACL / RDF, DGS, MATPOWER, UCTE, SCL, JSON, solve import, COMTRADE, PyPSA, harmonic measurements). Each test names its
/// tracker id. Every valid input is read exactly as before; these cases are malformed inputs that used to be accepted, or
/// registries a caller could change by casting them back to their mutable collections.
/// </summary>
public sealed class IoBatch6aGuardTests
{
    // ------------------------------------------------------------------------------------------------ registries

    [Fact]
    public void Bug644_661_the_psse_revision_lists_cannot_be_changed_through_a_cast()
    {
        Assert.Equal(new[] { 30, 33, 34, 35 }, PsseRawParser.SupportedRevisions);
        Assert.Equal(new[] { 33, 34, 35, 36 }, PsseRawWriter.WritableRevisions);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)PsseRawParser.SupportedRevisions)[0] = 32);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)PsseRawWriter.WritableRevisions)[0] = 32);
    }

    [Fact]
    public void Bug662_the_dyr_registries_cannot_be_changed_through_a_cast()
    {
        Assert.Equal("machine", PsseDyrReader.MappedModels["GENROU"]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)PsseDyrReader.MappedModels)["GENROU"] = "exciter");
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)PsseDyrReader.ExtendedModels).Remove("GGOV1"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)PsseDyrReader.RefusedLibraryModels).Remove("PSS2C"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)PsseDyrRenewables.Names)["X"] = "REGC_A");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)PsseDyrRenewables.AllRoles)[0] = "x");
    }

    [Fact]
    public void Bug664_the_cgmes_profile_registries_cannot_be_changed_through_a_cast()
    {
        Assert.Contains("EQ", CgmesBundleInspector.ImportedTypes);
        Assert.DoesNotContain("DL", CgmesBundleInspector.ImportedTypes);
        Assert.Throws<NotSupportedException>(() => ((ISet<string>)CgmesBundleInspector.ImportedTypes).Add("DL"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)CgmesDynamicsProfile.MappedModels)["IEEET1"] = "ExcIEEEDC1A");
        Assert.Equal(new[] { "GENCLS", "GENROU", "GENSAL", "SCRX", "SEXS", "TGOV1" }, CgmesDynamicsProfile.MappedModels.Keys);
    }

    [Fact]
    public void Bug665_the_dgs_class_map_cannot_be_changed_through_a_cast()
    {
        Assert.Throws<NotSupportedException>(() => ((IList<DgsClassMapEntry>)DgsClassMap.Entries)[0] = DgsClassMap.Entries[1]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)DgsClassMap.RefusedClasses)[0] = "ElmLne");
        DgsClassMapEntry term = DgsClassMap.Find("ElmTerm")!;
        Assert.Throws<NotSupportedException>(() => ((IList<DgsAttributeMap>)term.Attributes)[0] = term.Attributes[1]);
        // A caller's own array is copied, so changing it later does not change the entry.
        var mine = new[] { new DgsAttributeMap("a", DgsDisposition.Mapped, DgsConfidence.Confirmed, "", "x", "") };
        var e = new DgsClassMapEntry("C", DgsDisposition.Mapped, "", "", mine);
        mine[0] = new DgsAttributeMap("b", DgsDisposition.Mapped, DgsConfidence.Confirmed, "", "x", "");
        Assert.Equal("a", e.Attributes[0].Name);
    }

    [Fact]
    public void Bug667_676_696_the_json_and_ucte_schema_lists_cannot_be_changed_through_a_cast()
    {
        Assert.Throws<NotSupportedException>(() => ((IList<string>)MachineDynamicsLoader.MachineRequired)[0] = "x");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)MachineDynamicsLoader.ExciterModels)[0] = "x");
        // RequiredFor("EXST1") is a shared array inside the loader (St1Common): not reachable for writing any more.
        Assert.Throws<NotSupportedException>(() => ((IList<string>)MachineDynamicsLoader.RequiredFor("EXST1"))[0] = "x");
        Assert.Equal("st1ViMaxPu", MachineDynamicsLoader.RequiredFor("EXST1")[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)JsonCaseWriter.CaseFiles)[0] = "x.json");
        Assert.Equal("system.json", JsonCaseWriter.CaseFiles[0]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<char, double>)UcteParser.NominalKv)['1'] = 400);
        Assert.Equal(380, UcteParser.NominalKv['1']);
    }

    [Fact]
    public void Bug645_rdf_graph_views_cannot_be_changed_through_a_cast()
    {
        var g = new RdfGraph();
        RdfTerm s = RdfTerm.Iri("http://e/s"), p = RdfTerm.Iri("http://e/p");
        g.Add(s, p, RdfTerm.Iri("http://e/o"));
        var extra = new RdfTriple(s, p, RdfTerm.Iri("http://e/x"));
        Assert.Throws<NotSupportedException>(() => ((IList<RdfTriple>)g.Triples).Add(extra));
        Assert.Throws<NotSupportedException>(() => ((IList<RdfTriple>)g.About(s)).Add(extra));
        Assert.Single(g.Triples);
        Assert.Single(g.About(s));
    }

    // ------------------------------------------------------------------------------------------------ JSON

    [Theory]
    [InlineData("1", 1)]
    [InlineData("1.0", 1)]
    [InlineData("3e0", 3)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("2147483647.0", int.MaxValue)]
    [InlineData("-2147483648.0", int.MinValue)]
    public void Bug693_a_whole_json_number_is_read(string json, int expected)
    {
        using JsonDocument d = JsonDocument.Parse(json);
        Assert.Equal(expected, JsonWhole.Int(d.RootElement, "id"));
    }

    [Theory]
    [InlineData("2147483647.0000001")]   // the double of int.MaxValue
    [InlineData("-2147483648.0000001")]  // the double of int.MinValue
    [InlineData("1.00000000000000001")]  // the double 1.0
    [InlineData("2147483648")]
    [InlineData("1.5")]
    public void Bug693_a_fraction_or_out_of_range_number_that_rounds_onto_a_whole_double_is_refused(string json)
    {
        using JsonDocument d = JsonDocument.Parse(json);
        var ex = Assert.Throws<InvalidDataException>(() => JsonWhole.Int(d.RootElement, "id"));
        Assert.Contains("'id' is", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug743_harmonic_candidates_keep_their_order_and_a_repeat_is_refused()
    {
        static string Doc(string candidates) =>
            "{\"schema\":\"gridsim-harmonic-meas/1\",\"takenUtc\":\"2020-01-01T00:00:00Z\",\"baseMva\":100,\"orders\":[{\"order\":5,"
            + "\"candidates\":[" + candidates + "],\"voltages\":[{\"bus\":1,\"re\":0.01,\"im\":0,\"sigma\":0.001}]}]}";
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (JsonDocument ok = JsonDocument.Parse(Doc("3,1,2")))
            Assert.Equal(new[] { 3, 1, 2 }, HarmonicMeasurementSet.Parse(ok.RootElement, "m", now).Orders[0].CandidateBuses);
        using JsonDocument dup = JsonDocument.Parse(Doc("3,1,3"));
        var ex = Assert.Throws<InvalidDataException>(() => HarmonicMeasurementSet.Parse(dup.RootElement, "m", now));
        Assert.Contains("candidate bus 3 is given twice", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug595_a_converged_solve_export_with_a_non_finite_flow_injection_or_loss_is_refused()
    {
        const string doc = """
        { "schema": "gridsim-solve-export/1",
          "model": { "buses": [ { "id": 1, "type": "Slack" } ], "generators": [ { "bus": 1, "pg": 10 } ], "branches": [] },
          "solve": { "converged": true, "iterations": 3, "maxMismatch": 1e-10 },
          "result": { "totalLossMw": 0, "buses": [ { "id": 1, "vm": 1.0, "vaDeg": 0, "pInjMw": 10, "qInjMvar": 0 } ], "lineFlows": [] } }
        """;
        _ = SolveImport.Read(doc);
        var inj = Assert.Throws<InvalidDataException>(() => SolveImport.Read(doc.Replace("\"pInjMw\": 10", "\"pInjMw\": \"NaN\"", StringComparison.Ordinal)));
        Assert.Contains("non-finite injection", inj.Message, StringComparison.Ordinal);
        var loss = Assert.Throws<InvalidDataException>(() => SolveImport.Read(doc.Replace("\"totalLossMw\": 0", "\"totalLossMw\": \"Infinity\"", StringComparison.Ordinal)));
        Assert.Contains("total losses are not finite", loss.Message, StringComparison.Ordinal);
        // Not converged: the values are carried as written (nothing claims they are a solved state).
        _ = SolveImport.Read(doc.Replace("\"converged\": true", "\"converged\": false", StringComparison.Ordinal)
            .Replace("\"pInjMw\": 10", "\"pInjMw\": \"NaN\"", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------ CGMES / RDF / SHACL

    private static MemoryStream Zip(params (string Name, byte[] Bytes)[] entries)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach ((string name, byte[] bytes) in entries)
            {
                ZipArchiveEntry e = z.CreateEntry(name, CompressionLevel.Fastest);
                using Stream s = e.Open();
                s.Write(bytes);
            }
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void Bug580_the_entry_limit_holds_for_the_whole_bundle_nested_zips_counted()
    {
        int half = CgmesArchiveReader.MaxEntries / 2 + 1;   // each nested zip is under the limit; the two together are not
        byte[] Inner(string tag)
        {
            using MemoryStream m = Zip(Enumerable.Range(0, half).Select(i => ($"{tag}{i}.txt", new byte[] { 1 })).ToArray());
            return m.ToArray();
        }
        using MemoryStream outer = Zip(("a.zip", Inner("a")), ("b.zip", Inner("b")));
        var ex = Assert.Throws<InvalidDataException>(() => CgmesArchiveReader.Read(outer));
        Assert.Contains("nested zips counted", ex.Message, StringComparison.Ordinal);
        // One nested zip under the limit is read (its entries are skipped as not .xml).
        using MemoryStream one = Zip(("a.zip", Inner("a")));
        Assert.Equal(half, CgmesArchiveReader.Read(one).Skipped.Count);
    }

    [Fact]
    public void Bug581_a_document_that_is_not_utf8_is_refused_not_read_with_replacement_characters()
    {
        const string xml = "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><x>Caf\u00e9</x></rdf:RDF>";
        using MemoryStream latin = Zip(("EQ.xml", Encoding.Latin1.GetBytes(xml)));
        var ex = Assert.Throws<InvalidDataException>(() => CgmesArchiveReader.Read(latin));
        Assert.Contains("is not valid UTF-8", ex.Message, StringComparison.Ordinal);
        // The same text as UTF-8 is read, the name intact.
        using MemoryStream utf8 = Zip(("EQ.xml", Encoding.UTF8.GetBytes(xml)));
        Assert.Contains("Caf\u00e9", CgmesArchiveReader.Read(utf8).Entries.Single().Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug582_a_property_shape_with_two_paths_is_not_run_rather_than_checked_on_the_first()
    {
        var data = new RdfGraph();
        TurtleReader.Read(data, "@prefix ex: <http://e/> .\nex:a ex:v 1 .\n", "d.ttl");
        var shapes = new RdfGraph();
        TurtleReader.Read(shapes, "@prefix sh: <http://www.w3.org/ns/shacl#> .\n@prefix ex: <http://e/> .\n"
            + "[] a sh:NodeShape ; sh:targetNode ex:a ; sh:property [ sh:path ex:v ; sh:path ex:w ; sh:minCount 1 ] .\n", "s.ttl");
        ShaclReport r = ShaclValidator.Validate(data, shapes);
        Assert.False(r.Conforms);   // it passed on ex:v alone, though ex:w has no value
        Assert.Contains(r.NotRun, n => n.What == "sh:path");
        // One path: checked as before.
        var one = new RdfGraph();
        TurtleReader.Read(one, "@prefix sh: <http://www.w3.org/ns/shacl#> .\n@prefix ex: <http://e/> .\n"
            + "[] a sh:NodeShape ; sh:targetNode ex:a ; sh:property [ sh:path ex:v ; sh:minCount 1 ] .\n", "s1.ttl");
        Assert.True(ShaclValidator.Validate(data, one).Conforms);
    }

    [Fact]
    public void Bug679_a_nested_xml_base_resolves_its_own_subtree()
    {
        const string xml = """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:ex="http://e/" xml:base="http://a/doc">
              <ex:Thing rdf:about="#x"><ex:ref rdf:resource="#y"/></ex:Thing>
              <ex:Thing rdf:about="#z" xml:base="http://b/doc"><ex:ref rdf:resource="#w"/><ex:ref xml:base="http://c/doc" rdf:resource="#v"/></ex:Thing>
            </rdf:RDF>
            """;
        var g = new RdfGraph();
        RdfXmlReader.Read(g, xml, "nested.xml");
        var subjects = g.Triples.Select(t => t.S.Value).Distinct().ToList();
        Assert.Contains("http://a/doc#x", subjects);
        Assert.Contains("http://b/doc#z", subjects);
        Assert.DoesNotContain("http://a/doc#z", subjects);
        var objects = g.Triples.Where(t => t.P.Value == "http://e/ref").Select(t => t.O.Value).ToList();
        Assert.Contains("http://a/doc#y", objects);
        Assert.Contains("http://b/doc#w", objects);
        Assert.Contains("http://c/doc#v", objects);
    }

    // ------------------------------------------------------------------------------------------------ DGS

    private static DgsImportResult Dgs(string text) => DgsImporter.Import(DgsTableReader.Read(text), new DgsImportOptions(true));

    [Fact]
    public void Bug558_a_switch_chain_node_with_the_id_of_another_object_is_refused()
    {
        _ = Dgs(DgsFixtures.TwoFeed());
        string clash = DgsFixtures.TwoFeed().Replace("T_R;Remote;132;", "T_R;Remote;132;\nC_X1.n1;Clash;132;", StringComparison.Ordinal);
        var ex = Assert.Throws<DgsFormatException>(() => Dgs(clash));
        Assert.Contains("'C_X1.n1'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug749_a_second_version_row_is_refused_in_either_order()
    {
        string first = DgsFixtures.TwoBus().Replace("g1;Version;5.0", "g1;Version;5.0\ng0;Version;4.0", StringComparison.Ordinal);
        string last = DgsFixtures.TwoBus().Replace("g1;Version;5.0", "g0;Version;4.0\ng1;Version;5.0", StringComparison.Ordinal);
        foreach (string text in new[] { first, last })
        {
            var ex = Assert.Throws<DgsFormatException>(() => DgsTableReader.Read(text));
            Assert.Contains("second row with Descr = Version", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Bug751_a_carried_qgini_keeps_its_value_in_the_report()
    {
        DgsImportResult r = Dgs(DgsFixtures.TwoFeed());
        Assert.Contains("qgini = 0 MVAr (not applied)", r.Objects.Single(o => o.Id == "G2").Note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    public void Bug752_an_outserv_other_than_0_or_1_is_refused(int outserv)
    {
        string text = DgsFixtures.TwoBus().Replace("L1;Line one;TL;50;0", $"L1;Line one;TL;50;{outserv}", StringComparison.Ordinal);
        DgsObjectRecord l1 = Dgs(text).Objects.Single(o => o.Id == "L1");
        Assert.Equal(DgsObjectOutcome.Refused, l1.Outcome);
        Assert.Contains($"outserv = {outserv} is not 0 or 1", l1.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug754_757_a_zero_impedance_or_negative_resistance_line_type_is_refused()
    {
        DgsObjectRecord zero = Dgs(DgsFixtures.TwoBus(rline: "0", xline: "0")).Objects.Single(o => o.Id == "L1");
        Assert.Equal(DgsObjectOutcome.Refused, zero.Outcome);
        Assert.Contains("rline and xline are both 0", zero.Note, StringComparison.Ordinal);
        DgsObjectRecord negative = Dgs(DgsFixtures.TwoBus(rline: "-0.1")).Objects.Single(o => o.Id == "L1");
        Assert.Equal(DgsObjectOutcome.Refused, negative.Outcome);
        Assert.Contains("rline (ohm/km) must not be negative", negative.Note, StringComparison.Ordinal);
        // R = 0 with X > 0 is a lossless line, read as before.
        Assert.Equal(DgsObjectOutcome.Mapped, Dgs(DgsFixtures.TwoBus(rline: "0", xline: "0.4", bline: "0")).Objects.Single(o => o.Id == "L1").Outcome);
    }

    [Fact]
    public void Bug757_negative_transformer_copper_losses_are_refused()
    {
        static string Tr(string pcu) => DgsFixtures.Header + string.Join("\n",
            "$$ElmTerm;ID(a:40);uknom(r:20)", "H;110", "L;33",
            "$$TypTr2;ID(a:40);strn(r:20);utrn_h(r:20);utrn_l(r:20);uktr(r:20);pcutr(r:20)", "TT;40;110;33;10;" + pcu,
            "$$ElmTr2;ID(a:40);typ_id(p:40)", "TR1;TT",
            "$$StaCubic;ID(a:40);fold_id(p:40);obj_id(p:40);obj_bus(i:2)", "C2;H;TR1;0", "C3;L;TR1;1") + "\n";
        DgsObjectRecord tr = Dgs(Tr("-200")).Objects.Single(o => o.Id == "TR1");
        Assert.Equal(DgsObjectOutcome.Refused, tr.Outcome);
        Assert.Contains("pcutr (copper losses, kW) must not be negative", tr.Note, StringComparison.Ordinal);
        Assert.NotEqual(DgsObjectOutcome.Refused, Dgs(Tr("200")).Objects.Single(o => o.Id == "TR1").Outcome);
    }

    // ------------------------------------------------------------------------------------------------ MATPOWER

    [Fact]
    public void Bug576_a_raw_feeder_whose_one_generator_is_not_on_the_slack_bus_is_refused()
    {
        // 11 kV on a 10 MVA base: 3,000 "kW" of load (300 x base) and a 1 "ohm" branch (0.083 pu after / 12.1 ohm): raw.
        const string text = @"function mpc = rawpv
mpc.baseMVA = 10;
mpc.bus = [ 1 3 0 0 0 0 1 1 0 11 1 1.1 0.9; 2 2 3000 0 0 0 1 1 0 11 1 1.1 0.9; ];
mpc.gen = [ 2 500 0 100 -100 1 100 1 1000 0; ];
mpc.branch = [ 1 2 0.6 0.8 0 0 0 0 0 0 1 -360 360; ];";
        GridModel raw = MatpowerParser.Parse(text, units: MatpowerUnitHandling.AsWritten);
        Assert.True(MatpowerUnitNormalizer.LooksRawUnits(raw));
        var ex = Assert.Throws<InvalidDataException>(() => MatpowerUnitNormalizer.Normalize(raw));
        Assert.Contains("is not on a slack bus", ex.Message, StringComparison.Ordinal);
        // The same unit on the slack bus is left unconverted, as before.
        GridModel slackUnit = MatpowerParser.Parse(text.Replace("mpc.gen = [ 2 500", "mpc.gen = [ 1 500", StringComparison.Ordinal), units: MatpowerUnitHandling.AsWritten);
        Assert.Equal(500, MatpowerUnitNormalizer.Normalize(slackUnit).AllGenerators[0].Pg);
    }

    [Fact]
    public void Bug773_a_dc_line_to_a_bus_mpc_bus_does_not_define_is_refused()
    {
        const string text = @"function mpc = dc
mpc.baseMVA = 100;
mpc.bus = [ 1 3 0 0 0 0 1 1 0 230 1 1.1 0.9; 2 1 50 10 0 0 1 1 0 230 1 1.1 0.9; ];
mpc.gen = [ 1 0 0 100 -100 1 100 1 200 0; ];
mpc.branch = [ 1 2 0.01 0.1 0 0 0 0 0 0 1 -360 360; ];
mpc.dcline = [ 1 2 1 10 8.9 0 0 1.01 1 1 100 -10 10 -10 10 0.1 0.01; ];";
        Assert.Single(MatpowerParser.ParseWithDiagnostics(text, frequencyHz: 50).DcLines);
        var ex = Assert.Throws<InvalidDataException>(() => MatpowerParser.ParseWithDiagnostics(text.Replace("[ 1 2 1 10", "[ 1 9 1 10", StringComparison.Ordinal), frequencyHz: 50));
        Assert.Contains("mpc.dcline row 1 joins bus 9", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ UCTE

    private static string SmallUcte() =>
        File.ReadAllText(Path.Combine(CliProcess.Root(), "tests", "GridSim.Tests", "fixtures", "ucte", "small.uct"));

    [Fact]
    public void Bug594_a_negative_ucte_current_limit_is_refused()
    {
        string text = SmallUcte();
        Assert.Contains("120.00   2000 LINE-AB", text, StringComparison.Ordinal);
        var ex = Assert.Throws<InvalidDataException>(() => UcteParser.Parse(text.Replace("120.00   2000 LINE-AB", "120.00  -2000 LINE-AB", StringComparison.Ordinal), "small"));
        Assert.Contains("the current limit must not be negative", ex.Message, StringComparison.Ordinal);
        Assert.Contains("   900 TR-BC", text, StringComparison.Ordinal);
        var tx = Assert.Throws<InvalidDataException>(() => UcteParser.Parse(text.Replace("   900 TR-BC", "  -900 TR-BC", StringComparison.Ordinal), "small"));
        Assert.Contains("the current limit must not be negative", tx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bug599_the_ucte_writer_refuses_a_source_whose_branches_were_reordered()
    {
        UcteParseResult r = UcteParser.ParseWithDiagnostics(SmallUcte(), "small");
        _ = UcteWriter.Write(r.Model, new UcteWriteOptions { Source = r });
        var swapped = r.Model.Branches.ToList();
        (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
        Assert.False(swapped[0].From == swapped[1].From && swapped[0].To == swapped[1].To);
        var ex = Assert.Throws<InvalidDataException>(() => UcteWriter.Write(r.Model.CopyWith(branches: swapped), new UcteWriteOptions { Source = r }));
        Assert.Contains("the branch order has changed since the read", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ SCL

    [Fact]
    public void Bug745_a_voltage_level_with_two_voltage_elements_is_refused()
    {
        static string Scl(string voltages) =>
            "<SCL xmlns=\"http://www.iec.ch/61850/2003/SCL\"><Substation name=\"S1\"><VoltageLevel name=\"V1\">" + voltages
            + "</VoltageLevel></Substation></SCL>";
        _ = SclReader.ParseText(Scl("<Voltage unit=\"V\" multiplier=\"k\">132</Voltage>"), "one.scd");
        var ex = Assert.Throws<SclFormatException>(() => SclReader.ParseText(
            Scl("<Voltage unit=\"V\" multiplier=\"k\">132</Voltage><Voltage unit=\"V\" multiplier=\"k\">33</Voltage>"), "two.scd"));
        Assert.Contains("has more than one Voltage element", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ COMTRADE

    [Fact]
    public void Bug575_a_finite_value_the_file_type_cannot_hold_is_refused()
    {
        static ComtradeSeries One(params double[] v) => new("S", "D", Enumerable.Range(0, v.Length).Select(i => i * 0.001).ToArray(),
            new[] { new ComtradeSeriesChannel("IA", "A", "A", v) }, Array.Empty<ComtradeSeriesStatus>());
        var f32 = new ComtradeWriteOptions { RevisionYear = 2013, FileType = ComtradeFileType.Float32 };
        var big = Assert.Throws<ArgumentException>(() => ComtradeWriter.Write(One(1e300, 0), f32));
        Assert.Contains("cannot hold", big.Message, StringComparison.Ordinal);
        var bin = new ComtradeWriteOptions { FileType = ComtradeFileType.Binary };
        var tiny = Assert.Throws<ArgumentException>(() => ComtradeWriter.Write(One(1e-320, 0), bin));
        Assert.Contains("cannot hold", tiny.Message, StringComparison.Ordinal);
        // Ordinary values are written as before.
        _ = ComtradeWriter.Write(One(1.5, -2.0), f32);
        _ = ComtradeWriter.Write(One(1.5, -2.0), bin);
    }

    // ------------------------------------------------------------------------------------------------ PyPSA

    [Fact]
    public void Bug598_pypsa_rows_are_read_line_by_line_with_the_same_line_numbers()
    {
        Assert.Equal(1_000_000, PypsaCsv.MaxRows);
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-io6a-");
        string ok = dir.File("buses.csv");
        File.WriteAllText(ok, "\uFEFF\n\nname,v_nom\r\nb1,400\r\n\r\n\"b,2\",275\rb3,132\n");
        IReadOnlyList<PypsaCsv.Row> rows = PypsaCsv.Read(ok, new[] { "name", "v_nom" });
        Assert.Equal(new[] { "b1", "b,2", "b3" }, rows.Select(r => r.Fields[0]));
        Assert.Equal(new[] { 4, 6, 7 }, rows.Select(r => r.Line));
        string bad = dir.File("lines.csv");
        File.WriteAllText(bad, "name,v_nom\nb1,400\nb2,400,9\n");
        var ex = Assert.Throws<InvalidDataException>(() => PypsaCsv.Read(bad, new[] { "name", "v_nom" }));
        Assert.Contains("lines.csv line 3: 3 field(s)", ex.Message, StringComparison.Ordinal);
    }
}
