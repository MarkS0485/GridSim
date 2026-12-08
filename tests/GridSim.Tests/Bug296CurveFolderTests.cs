using Xunit;

namespace GridSim.Tests;

/// <summary>
/// Bug #296 (B194): the placed-protection verbs took their tabulated curves from the first data/protection-curves folder
/// found in up to eight ancestor folders of the program, so a stray folder above an install changed relay timings
/// without a trace. Without <c>--curves</c> they now read only the shipped folder beside the program, and report it when
/// it is missing. The test project runs the CLI as a process, so the lookup is checked at source level, and the shipped
/// folder beside the built CLI is checked to hold exactly the repository's curve files.
/// </summary>
public sealed class Bug296CurveFolderTests
{
    private static string Source => File.ReadAllText(Path.Combine(CliProcess.Root(), "src", "GridSim.Cli", "ProtectionDevicesCommand.cs"));

    [Fact]
    public void The_curve_lookup_is_the_fixed_folder_beside_the_program_with_no_ancestor_walk()
    {
        string src = Source;
        Assert.Contains("ShippedCurveFolder => Path.Combine(AppContext.BaseDirectory, \"data\", \"protection-curves\")", src, StringComparison.Ordinal);
        Assert.DoesNotContain("Path.GetDirectoryName(d)", src, StringComparison.Ordinal);
        Assert.DoesNotContain("up < 8", src, StringComparison.Ordinal);
        Assert.Contains("warning: protection curves: the shipped curve folder", src, StringComparison.Ordinal);
    }

    [Fact]
    public void The_built_program_carries_the_shipped_curve_folder_byte_for_byte()
    {
        string repo = Path.Combine(CliProcess.Root(), "data", "protection-curves");
        string shipped = Path.Combine(Path.GetDirectoryName(CliProcess.BuiltCliDll())!, "data", "protection-curves");
        Assert.True(Directory.Exists(shipped), $"the shipped curve folder '{shipped}' is missing beside the built CLI");
        string[] names = Directory.GetFiles(repo, "*.json").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(names);
        Assert.Equal(names, Directory.GetFiles(shipped, "*.json").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray());
        foreach (string n in names)
            Assert.Equal(File.ReadAllBytes(Path.Combine(repo, n)), File.ReadAllBytes(Path.Combine(shipped, n)));
    }
}
