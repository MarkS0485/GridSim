using GridSim.Core.Licensing;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #65: <see cref="BundledNetworks.BundledAcrossLoad{T}"/> checks a case before and after its loader reads it, which
/// does not tie the hashed bytes to the parsed bytes. <see cref="BundledNetworks.ReadOnceBundled"/> reads a single file
/// once and judges that very buffer, which the caller then parses (dist3ph-mesh and dist-opt's phase-balance case). The
/// verdict and the bytes are those of the old route, so every result is unchanged.
/// </summary>
public sealed class Bug65ReadOnceBundledTests
{
    private static string Repo(params string[] parts) => Path.Combine(new[] { CliProcess.Root() }.Concat(parts).ToArray());

    [Fact]
    public void The_buffer_hash_is_the_file_hash()
    {
        foreach (string f in new[] { Repo("data", "matpower", "dist", "case33bw.m"), Repo("data", "uk", "buses.json") })
            Assert.Equal(BundledNetworks.ContentHash(f), BundledNetworks.ContentHashOf(File.ReadAllBytes(f)));
        Assert.Equal(BundledNetworks.ContentHashOf("a\nb\n"u8.ToArray()), BundledNetworks.ContentHashOf("a\r\nb\r\n"u8.ToArray()));
    }

    [Fact]
    public void A_shipped_file_reads_bundled_with_its_exact_bytes_and_a_copy_elsewhere_does_not()
    {
        string shipped = Repo("data", "matpower", "dist", "case33bw.m");
        byte[] bytes = BundledNetworks.ReadOnceBundled(shipped, out bool bundled);
        Assert.True(bundled);
        Assert.Equal(File.ReadAllBytes(shipped), bytes);
        Assert.Equal(BundledNetworks.IsBundledPath(shipped), bundled);   // the same verdict as the path rule

        string dir = TestTemp.Under("gridsim-bug65-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string copy = Path.Combine(dir, "case33bw.m");
            File.Copy(shipped, copy);
            Assert.Equal(bytes, BundledNetworks.ReadOnceBundled(copy, out bool copyBundled));
            Assert.False(copyBundled);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_missing_file_throws_as_reading_it_would()
        => Assert.Throws<FileNotFoundException>(() => BundledNetworks.ReadOnceBundled(Repo("data", "matpower", "no-such-case.m"), out _));
}
