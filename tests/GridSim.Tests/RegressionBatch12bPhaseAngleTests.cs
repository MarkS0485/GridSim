using GridSim.Gda.Neso;
using Parquet;
using Parquet.Schema;
using Xunit;
using GridSim.Tests.Gda;

namespace GridSim.Tests;

/// <summary>
/// defect sweep, batch 12b (2026-12-05), #476: the typed phase-angle reader resolved a required column to the first field
/// that matched it (trimmed, ignoring case), so a partition naming f_hz twice ("f_hz" and "F_HZ") was read through the
/// first while the reference reader refuses it as ambiguous (GR-793). Such a partition now goes to the reference path and
/// is refused there. In the phase-angle reader's collection: it reads the process-wide LastReadPath and the week cache.
/// </summary>
[Collection(PhaseAngleReaderTestGroup.Name)]
public sealed class RegressionBatch12bPhaseAngleTests
{
    private static readonly DateTime T0 = new(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Bug476_a_required_column_named_twice_is_refused_by_both_readers()
    {
        using TrackedTempDir dir = TestTemp.NewDir("gridsim-b12b-pa-");
        var ts = new DataField<string>("timestamp_utc");
        var ph = new DataField<double>("phase_deg_off000");
        var rc = new DataField<double>("rocof_hz_per_s");
        var f1 = new DataField<double>("f_hz");
        var f2 = new DataField<double>("F_HZ");
        await using (Stream s = File.Create(dir.File("part-0.parquet")))
        {
            await using ParquetWriter w = await ParquetWriter.CreateAsync(new ParquetSchema(ts, ph, rc, f1, f2), s);
            using ParquetRowGroupWriter rg = w.CreateRowGroup();
            await rg.WriteAsync((DataField)ts, new string?[] { T0.ToString("o"), T0.AddSeconds(1).ToString("o") });
            await rg.WriteAsync((DataField)ph, new ReadOnlyMemory<double>(new[] { 0.0, 1.0 }));
            await rg.WriteAsync((DataField)rc, new ReadOnlyMemory<double>(new[] { 0.0, 0.0 }));
            await rg.WriteAsync((DataField)f1, new ReadOnlyMemory<double>(new[] { 50.0, 51.0 }));
            await rg.WriteAsync((DataField)f2, new ReadOnlyMemory<double>(new[] { 60.0, 61.0 }));
        }
        var reference = Assert.Throws<InvalidDataException>(() => PhaseAngleInferedReader.ReadPartitionReference(dir.Path));
        var fast = Assert.Throws<InvalidDataException>(() => PhaseAngleInferedReader.ReadPartition(dir.Path));
        Assert.Equal(reference.Message, fast.Message);
        Assert.Contains("more than once", fast.Message, StringComparison.Ordinal);
    }
}
