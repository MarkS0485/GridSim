using GridSim.Core.IO;
using GridSim.Core.IO.Json;
using GridSim.Core.Licensing;
using GridSim.Core.Model;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #65 (second part): the folder, v2, web, desktop and scripting loaders read a case once and judge the bytes they
/// read. <see cref="BundledNetworks.LoadRecorded{T}"/> records every data-root file the case readers read (through
/// <see cref="InputFileLimits"/>), and <see cref="BundledNetworks.CaseReads.Judge"/> runs the bundled rule on those bytes.
/// The model and the verdict on unchanged shipped content are exactly those of a plain load and a fresh check.
/// </summary>
public sealed class Bug65JudgedLoadTests : IDisposable
{
    private readonly string _dir = TestTemp.Under("gridsim-bug65b-" + Guid.NewGuid().ToString("N"));

    public Bug65JudgedLoadTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static string Repo(params string[] parts) => Path.Combine(new[] { CliProcess.Root() }.Concat(parts).ToArray());

    [Fact]
    public void A_recorded_load_of_a_shipped_folder_gives_the_same_model_and_verdict()
    {
        string uk = Repo("data", "uk");
        GridModel plain = JsonGridLoader.LoadDirectory(uk);
        GridModel judged = BundledNetworks.LoadJudged(() => JsonGridLoader.LoadDirectory(uk), () => BundledNetworks.IsBundledPath(uk), out bool bundled);
        Assert.True(bundled);
        Assert.Equal(BundledNetworks.IsBundledPath(uk), bundled);
        Assert.Equal(plain.Buses, judged.Buses);
        Assert.Equal(plain.Branches, judged.Branches);
        // Generator compared without its cost curve (a record holding a list, equal by reference only), then the curve.
        Assert.Equal(plain.Generators.Select(g => g with { Cost = null }), judged.Generators.Select(g => g with { Cost = null }));
        Assert.Equal(plain.Generators.Select(g => g.Cost?.Coefficients.ToArray()), judged.Generators.Select(g => g.Cost?.Coefficients.ToArray()));

        BundledNetworks.LoadRecorded(() => JsonGridLoader.LoadDirectory(uk), out BundledNetworks.CaseReads reads);
        Assert.True(reads.FileCount > 0, "the folder loader reads its files through the shared input path");
    }

    [Fact]
    public void A_recorded_load_of_a_shipped_matpower_file_is_judged_as_the_path_rule_judges_it()
    {
        string m = Repo("data", "matpower", "dist", "case33bw.m");
        string text = BundledNetworks.LoadJudged(() => InputFile.ReadAllText(m), () => BundledNetworks.IsBundledPath(m), out bool bundled);
        Assert.Equal(File.ReadAllText(m), text);
        Assert.True(bundled);
    }

    [Fact]
    public void A_file_outside_every_data_root_is_not_recorded_and_not_bundled()
    {
        string copy = Path.Combine(_dir, "case33bw.m");
        File.Copy(Repo("data", "matpower", "dist", "case33bw.m"), copy);
        BundledNetworks.LoadRecorded(() => InputFile.ReadAllText(copy), out BundledNetworks.CaseReads reads);
        Assert.Equal(0, reads.FileCount);
        Assert.False(reads.Judge(() => BundledNetworks.IsBundledPath(copy)));
    }

    [Fact]
    public void The_recorder_keeps_the_bytes_read_not_the_file_as_it_is_later()
    {
        string f = Path.Combine(_dir, "a.json");
        File.WriteAllText(f, "{\"a\":1}");
        string full = Path.GetFullPath(f);
        using (InputFileLimits.ReadRecorder rec = InputFileLimits.Record(_ => true))
        {
            Assert.Equal("{\"a\":1}", InputFileLimits.ReadAllText(f));
            File.WriteAllText(f, "{\"a\":2}");   // swapped after the read
            Assert.True(rec.Lookup(full, out byte[]? bytes, out bool conflict));
            Assert.False(conflict);
            Assert.Equal("{\"a\":1}"u8.ToArray(), bytes);

            // Read again with other content: the file cannot be judged (a conflict), so the rule reads it as not shipped.
            Assert.Equal("{\"a\":2}", InputFileLimits.ReadAllText(f));
            Assert.True(rec.Lookup(full, out _, out bool twice));
            Assert.True(twice);
        }
        // Disposed: reads are no longer recorded.
        using InputFileLimits.ReadRecorder after = InputFileLimits.Record(_ => false);
        InputFileLimits.ReadAllBytes(f);
        Assert.Equal(0, after.Count);
    }

    [Fact]
    public void Nested_recorders_both_see_a_read()
    {
        string f = Path.Combine(_dir, "b.txt");
        File.WriteAllText(f, "x");
        using InputFileLimits.ReadRecorder outer = InputFileLimits.Record(_ => true);
        using (InputFileLimits.ReadRecorder inner = InputFileLimits.Record(_ => true))
        {
            InputFileLimits.ReadAllBytes(f);
            Assert.Equal(1, inner.Count);
        }
        Assert.Equal(1, outer.Count);
    }

    [Fact]
    public void The_loaders_go_through_the_judged_load()
    {
        string Src(params string[] p) => File.ReadAllText(Repo(new[] { "src" }.Concat(p).ToArray()));
        Assert.Contains("BundledNetworks.LoadRecorded(load, out reads)", Src("GridSim.Cli", "Gated.cs"), StringComparison.Ordinal);
        Assert.Contains("reads.Judge(() => IsBundledPath(path))", Src("GridSim.Cli", "Gated.cs"), StringComparison.Ordinal);
        Assert.Contains("BundledNetworks.LoadJudged(() => Load(), () => IsBundled(e), out bundled)", Src("GridSim.Web", "Model", "CaseCatalog.cs"), StringComparison.Ordinal);
        Assert.Contains("reads.Judge(() => IsBundledSource(s))", Src("GridSim.Ui", "Hosting", "SimHost.cs"), StringComparison.Ordinal);
        string session = Src("GridSim.Scripting", "Session.cs");
        Assert.Contains("BundledNetworks.LoadJudged(() => JsonGridLoader.LoadDirectory(full)", session, StringComparison.Ordinal);
        Assert.Contains("BundledNetworks.ReadOnceBundled(full, out bundled)", session, StringComparison.Ordinal);
        Assert.DoesNotContain("bundledBefore", session, StringComparison.Ordinal);
    }
}
