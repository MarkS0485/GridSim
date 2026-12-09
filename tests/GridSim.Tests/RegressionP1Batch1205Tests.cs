using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Core.Protection.ShortCircuit;
using GridSim.Gda.Interpose;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// defect sweep P1 findings fixed on 2026-12-05: #475 (quarantine source id escaped the evidence-lake firewall), #891 (a
/// confinement base that is itself a link) and #1003 (an infinite base kV made fault duties read 0 kA). The CLI overwrite
/// guard findings (#520, #521) are in <see cref="CliFilesTests"/>, which owns the CLI's process-wide input list.
/// </summary>
public sealed class RegressionP1Batch1205Tests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-p1-1205-" + Guid.NewGuid().ToString("N"));

    public RegressionP1Batch1205Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void P1_475_a_source_id_must_be_one_folder_name()
    {
        string lake = Path.Combine(_dir, "lake");
        Directory.CreateDirectory(lake);
        File.WriteAllText(Path.Combine(lake, "DataSchema.json"), "{}");
        string root = Path.Combine(_dir, "quarantine");
        // An absolute id replaced the root in Path.Combine and put the store inside the lake; ".." climbed out of Parquet.
        foreach (string bad in new[] { lake, Path.Combine("..", "..", "lake"), "..", ".", "a/b", "a\\b", "", " " })
            Assert.Throws<ArgumentException>(() => new QuarantineLiveStore(root, bad));
        Assert.False(File.Exists(Path.Combine(lake, "_QUARANTINE.json")));
        Assert.Equal(new[] { Path.Combine(lake, "DataSchema.json") }, Directory.GetFileSystemEntries(lake));
        // A plain id still opens.
        _ = new QuarantineLiveStore(root, "rtu_live");
        Assert.True(File.Exists(Path.Combine(root, "Parquet", "rtu_live", "_QUARANTINE.json")));
    }

    [Fact]
    public void P1_891_a_base_folder_that_is_a_link_is_refused()
    {
        string real = Path.Combine(_dir, "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "f.txt"), "x");
        string link = Path.Combine(_dir, "base-link");
        try { Directory.CreateSymbolicLink(link, real); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;   // this machine does not allow symbolic links for this user; nothing to check
        }
        string inside = Path.Combine(link, "f.txt");
        Assert.Equal("the base folder is a symbolic link or junction",
            GridSim.Core.Security.PathConfinement.Refusal("f.txt", inside, link));
        // The same file under the real folder passes, as before.
        Assert.Null(GridSim.Core.Security.PathConfinement.Refusal("f.txt", Path.Combine(real, "f.txt"), real));
    }

    [Fact]
    public void P1_1003_an_infinite_base_kv_is_a_validation_error()
    {
        GridModel m = IeeeCases.Case9();
        GridModel bad = m.CopyWith(buses: m.Buses.Select((b, i) => i == 0 ? b with { BaseKv = double.PositiveInfinity } : b).ToList());
        Assert.Contains(bad.Validate(), d => d.Severity == ValidationSeverity.Error
            && d.Message.Contains($"Bus {m.Buses[0].Id} BaseKv", StringComparison.Ordinal));
        Assert.DoesNotContain(m.Validate(), d => d.Message.Contains("BaseKv", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    public void P1_1003_the_pure_iec_api_refuses_a_non_finite_nominal_voltage(double kv)
    {
        // Before: +Inf passed the "> 0" test and the base current baseMva / (sqrt3 kV) became 0, so every duty read 0 kA.
        Assert.Throws<ArgumentOutOfRangeException>(() => Iec60909.FromThevenin(1.1, kv, 0.01, 0.1, 100.0));
    }
}
