using Xunit;

namespace GridSim.Tests;

/// <summary>
/// #158 dynamics-017 (2026-11-30, settled under the owner's determinism rule): the emt verb wrote the integration wall time
/// and steps per second into summary.md, a result file, so two identical runs never gave equal files. They are on the
/// console line only; summary.md is byte-identical from run to run.
/// </summary>
public sealed class Regression1130EmtSummaryTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-emt-summary-" + Guid.NewGuid().ToString("N"));

    public Regression1130EmtSummaryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void Dynamics017_two_identical_emt_runs_write_the_same_summary()
    {
        byte[] Run(string name)
        {
            string outDir = Path.Combine(_dir, name);
            CliProcess.Result r = CliProcess.RunBuilt("emt", "case14", "--duration", "0.01", "--out", outDir);
            Assert.True(r.ExitCode == 0, r.ToString());
            Assert.Contains("steps/s", r.StdOut, StringComparison.Ordinal);   // the timing stays on the console
            return File.ReadAllBytes(Path.Combine(outDir, "summary.md"));
        }
        byte[] a = Run("a"), b = Run("b");
        Assert.Equal(a, b);
        Assert.DoesNotContain("wall:", System.Text.Encoding.UTF8.GetString(a), StringComparison.Ordinal);
    }
}
