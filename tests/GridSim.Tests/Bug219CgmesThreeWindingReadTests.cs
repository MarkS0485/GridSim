using GridSim.Core.IO.Cim.Profiles;
using GridSim.Core.Model.Substations;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #219: CgmesSubstationExporter writes a three-winding transformer as one PowerTransformer with three ends (WP24), and
/// CgmesSubstationReader now reads it back: each end's star impedance on its node's voltage, the pairwise impedances as
/// sums of two star impedances, the magnetising susceptance, and a ratio / linear phase changer per end. The values here
/// are chosen so every step is exact in binary (multiples of 1/512 per unit, node bases 400 / 160 / 40 kV on 100 MVA, so
/// Zbase is 1600, 256 and 16 ohm), so the round trip is checked bit for bit by hand.
/// </summary>
public sealed class Bug219CgmesThreeWindingReadTests
{
    // Z12 = 4/512 + j64/512, Z13 = 8/512 + j128/512, Z23 = 6/512 + j96/512 per unit; star:
    // R1 = (4 + 8 - 6) / 1024 = 3/512, R2 = (4 + 6 - 8) / 1024 = 1/512, R3 = (8 + 6 - 4) / 1024 = 5/512 and
    // X1 = 48/512, X2 = 16/512, X3 = 80/512: each sum of two is the pairwise value again, exactly.
    // B = -25 x 2^-14 pu, so B / 1600 = -2^-20 exactly. Ratio 1.0625 = 1 + 6.25 / 100; shift 30 degrees on winding 3.
    private const double R12 = 4.0 / 512, X12 = 64.0 / 512, R13 = 8.0 / 512, X13 = 128.0 / 512, R23 = 6.0 / 512, X23 = 96.0 / 512;
    private const double B = -25.0 / 16384;

    private static SubstationModel Model() => new()
    {
        Name = "t3exact", BaseMva = 100,
        Substations = new[]
        {
            new Substation("S", null, new[] { new VoltageLevel("H", 400), new VoltageLevel("M", 160), new VoltageLevel("L", 40) },
                Array.Empty<SubstationBay>(), new[] { new ConnectivityNode("h", "H"), new ConnectivityNode("m", "M"), new ConnectivityNode("l", "L") },
                Array.Empty<NbSwitch>()),
        },
        Transformers3W = new[]
        {
            new NbTransformer3W("T", "h", "m", "l", R12, X12, R13, X13, R23, X23, B,
                Ratio: new[] { 1.0625, 1.0, 1.0 }, ShiftDeg: new[] { 0.0, 0.0, 30.0 }, RatedMva: new[] { 100.0, 60.0, 40.0 }),
        },
        Generators = new[] { new NbGenerator("G", "h", 0, Slack: true) },
        Loads = new[] { new NbLoad("D", "l", 10, 2), new NbLoad("D2", "m", 4, 1) },
    };

    private static CgmesReadResult RoundTrip(CgmesVersion v, Func<string, string>? editEq = null)
    {
        CgmesExportResult e = CgmesSubstationExporter.Export(Model(), new Dictionary<string, bool>(), new CgmesExportOptions(v));
        return CgmesSubstationReader.Read(e.Files.Select(f =>
            (f.Kind, f.FileName, f.Kind == CgmesProfileKind.EQ && editEq is not null ? editEq(f.Text) : f.Text)));
    }

    [Theory]
    [InlineData(CgmesVersion.V2_4_15)]
    [InlineData(CgmesVersion.V3_0)]
    public void A_three_winding_unit_round_trips_bit_for_bit(CgmesVersion v)
    {
        NbTransformer3W t = Assert.Single(RoundTrip(v).Model.Transformers3W);
        Assert.Equal(("T", "h", "m", "l"), (t.Id, t.NodeHv, t.NodeMv, t.NodeLv));
        Assert.Equal(new[] { R12, X12, R13, X13, R23, X23, B }, new[] { t.R12, t.X12, t.R13, t.X13, t.R23, t.X23, t.B });
        Assert.Equal(new[] { 1.0625, 1.0, 1.0 }, t.Ratio);
        Assert.Equal(new[] { 0.0, 0.0, 30.0 }, t.ShiftDeg);
        Assert.Equal(new[] { 100.0, 60.0, 40.0 }, t.RatedMva);
        Assert.Equal(Model().Transformers3W[0].Star(), t.Star());
        Assert.Equal((3.0 / 512, 1.0 / 512, 5.0 / 512, 48.0 / 512, 16.0 / 512, 80.0 / 512), t.Star());
    }

    [Fact]
    public void The_read_unit_projects_to_the_same_star_branches_as_the_written_one()
    {
        SubstationModel back = RoundTrip(CgmesVersion.V2_4_15).Model;
        var written = SubstationProjection.Project(Model(), new Dictionary<string, bool>()).Model.Branches.Select(b => (b.From, b.To, b.R, b.X, b.B, b.TapRatio, b.PhaseShiftDeg));
        var read = SubstationProjection.Project(back, new Dictionary<string, bool>()).Model.Branches.Select(b => (b.From, b.To, b.R, b.X, b.B, b.TapRatio, b.PhaseShiftDeg));
        Assert.Equal(written, read);
    }

    [Fact]
    public void An_end_rated_off_its_node_voltage_is_refused_by_name()
    {
        var ex = Assert.Throws<InvalidDataException>(() => RoundTrip(CgmesVersion.V2_4_15,
            eq => eq.Replace("PowerTransformerEnd.ratedU>160<", "PowerTransformerEnd.ratedU>165<", StringComparison.Ordinal)));
        Assert.Contains("three-winding transformer 'T': end 2's rated voltage (165 kV) differs from its node's base voltage (160 kV)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_transformer_with_four_ends_is_still_refused_by_name()
    {
        // A fourth end on T (copied from end 3): the reader reads two and three ends only.
        var ex = Assert.Throws<InvalidDataException>(() => RoundTrip(CgmesVersion.V2_4_15, eq =>
        {
            System.Xml.Linq.XDocument d = System.Xml.Linq.XDocument.Parse(eq);
            System.Xml.Linq.XElement end3 = d.Root!.Elements().First(x => x.Name.LocalName == "PowerTransformerEnd"
                && x.Elements().Any(p => p.Name.LocalName == "TransformerEnd.endNumber" && p.Value == "3"));
            var end4 = new System.Xml.Linq.XElement(end3);
            System.Xml.Linq.XAttribute id = end4.Attributes().First(a => a.Name.LocalName is "ID" or "about");
            id.Value += "x4";
            end4.Elements().First(p => p.Name.LocalName == "TransformerEnd.endNumber").Value = "4";
            end3.AddAfterSelf(end4);
            return d.ToString();
        }));
        Assert.Contains("has 4 winding(s); only two- and three-winding transformers are read", ex.Message, StringComparison.Ordinal);
    }
}
