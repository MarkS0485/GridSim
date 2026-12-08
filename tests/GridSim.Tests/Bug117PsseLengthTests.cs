using GridSim.Core.IO;
using GridSim.Core.IO.Psse;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #117: the PSS/E branch record has a LEN field (after ST in revision 30, after MET from 33), but the RAW writer
/// wrote 0 and the reader ignored it, so a branch length was lost both ways. LEN is now written from LengthKm (km; PSS/E
/// leaves the unit to the user) and read back into LengthKm; LEN 0 (the PSS/E default) is no length, as before.
/// </summary>
public sealed class Bug117PsseLengthTests
{
    private static string Fixture(string name) => Path.Combine(CliProcess.Root(), "tests", "GridSim.Tests", "fixtures", "psse", name);

    // case9 with a length on every line: 10.5 km plus a quarter km per branch index (exact binary fractions).
    private static GridModel WithLengths()
    {
        GridModel m = IeeeCases.Case9();
        return m.CopyWith(branches: m.Branches.Select((b, k) => b.IsTransformer ? b : b with { LengthKm = 10.5 + 0.25 * k }).ToList());
    }

    [Theory]
    [InlineData(33)]
    [InlineData(34)]
    [InlineData(35)]
    public void A_line_length_round_trips_through_raw(int revision)
    {
        GridModel m = WithLengths();
        PsseWriteResult w = PsseRawWriter.Write(m, revision);
        GridModel back = PsseRawParser.ParseWithDiagnostics(w.Text, "len").Model;
        Assert.Equal(m.Branches.Count, back.Branches.Count);
        foreach (Branch b in m.Branches)
            Assert.Equal(b.IsTransformer ? 0.0 : b.LengthKm, back.Branches.Single(x => x.From == b.From && x.To == b.To).LengthKm);
        // Every length sits on a line record, so nothing is reported as not written.
        Assert.DoesNotContain(w.Notes, n => n.Contains("branch(es) carry", StringComparison.Ordinal));
    }

    [Fact]
    public void A_line_length_round_trips_through_rawx()
    {
        GridModel m = WithLengths();
        GridModel back = PsseRawParser.ParseWithDiagnostics(PsseRawxWriter.Write(m).Text, "len.rawx").Model;
        foreach (Branch b in m.Branches.Where(b => !b.IsTransformer))
            Assert.Equal(b.LengthKm, back.Branches.Single(x => x.From == b.From && x.To == b.To).LengthKm);
    }

    [Fact]
    public void A_model_with_no_length_writes_len_0_as_before_and_reads_back_with_none()
    {
        GridModel m = IeeeCases.Case9();
        PsseWriteResult w = PsseRawWriter.Write(m);
        // The records the writer puts in the branch section (lines, and plain charged transformers written as lines).
        int lines = m.Branches.Count(b => !b.IsTransformer || (b.B != 0 && (b.TapRatio == 0 || b.TapRatio == 1) && b.PhaseShiftDeg == 0));
        Assert.Equal(lines, w.Text.Split('\n').Count(l => l.EndsWith(", 1, 1, 0, 1, 1", StringComparison.Ordinal)));   // ST, MET 1, LEN 0, O1 1, F1 1
        Assert.All(PsseRawParser.ParseWithDiagnostics(w.Text, "nolen").Model.Branches, b => Assert.Equal(0.0, b.LengthKm));
    }

    [Fact]
    public void The_ukgds_fixtures_read_their_len_in_both_layouts()
    {
        // Lines 3-4 LEN 2.5 and 4-5 LEN 1.2 (3-5 is out of service and not read), in revision 33 (LEN after MET) and 30
        // (LEN after ST).
        GridModel v33 = PsseRawParser.ParseFile(Fixture("ukgds-style-v33.raw"), new PsseReadOptions { FrequencyHz = 50 }).Model;
        GridModel v30 = PsseRawParser.ParseFile(Fixture("ukgds-style-v30.raw"), new PsseReadOptions { Revision = 30, FrequencyHz = 50 }).Model;
        foreach (GridModel m in new[] { v33, v30 })
        {
            Assert.Equal(2.5, m.Branches.Single(b => b.From == 3 && b.To == 4).LengthKm);
            Assert.Equal(1.2, m.Branches.Single(b => b.From == 4 && b.To == 5).LengthKm);
            Assert.All(m.Branches.Where(b => b.IsTransformer), b => Assert.Equal(0.0, b.LengthKm));
        }
    }

    [Fact]
    public void A_negative_len_is_refused_naming_it()
    {
        string text = File.ReadAllText(Fixture("ukgds-style-v33.raw"))
            .Replace("0, 0, 0, 0, 1, 1, 2.5, 1, 1", "0, 0, 0, 0, 1, 1, -2.5, 1, 1", StringComparison.Ordinal);
        var ex = Assert.Throws<InvalidDataException>(() => PsseRawParser.ParseWithDiagnostics(text, "neg", new PsseReadOptions { FrequencyHz = 50 }));
        Assert.Contains("LEN is -2.5; a line length cannot be negative", ex.Message, StringComparison.Ordinal);
    }
}
