using System.Reflection;
using System.Text.RegularExpressions;
using GridSim.App.Assets;
using GridSim.Ui.Assets.Navigation;
using GridSim.Ui.Assets.Pages;
using Xunit;

namespace GridSim.App.Tests;

/// <summary>
/// UI programme ASSETS A3: the Avalonia ASSETS tab (src/GridSim.App/Assets/AssetsView.axaml). Pinned: the D-DOC-145
/// STATIC DEMO tags beside the ten fixed-value panel headers and the four DEMO captions; a DataTemplate for every page
/// type the Avalonia page factory makes; and no placeholder page anywhere under the ASSETS folders. (The tests that read
/// the WPF asset pages and compared their bindings and texts with this view went with the WPF app, 2026-11-30.)
/// </summary>
public sealed class AssetsViewParityTests
{
    private static string RepoRoot()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException("The GridSim checkout (GridSim.slnx) was not found above " + AppContext.BaseDirectory);
    }

    private static string Read(params string[] parts)
    {
        string path = Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "missing " + path);
        return File.ReadAllText(path);
    }

    private static string Avalonia() => Read("src", "GridSim.App", "Assets", "AssetsView.axaml");

    [Fact]
    public void Every_fixed_value_panel_header_carries_the_STATIC_DEMO_tag_and_the_fixed_dials_say_DEMO()
    {
        // The ten D-DOC-145 panels (Doc14DesktopPresentationTests pins them in WPF): each header shares its DockPanel
        // with a StaticDemoTag in the AXAML too.
        string avalonia = Avalonia();
        var blocks = Regex.Matches(avalonia, "<DockPanel Margin=\"0,0,0,8\">(?<b>.*?)</DockPanel>", RegexOptions.Singleline)
            .Select(m => m.Groups["b"].Value).Where(b => b.Contains("Classes=\"StaticDemoTag\"", StringComparison.Ordinal)).ToList();
        var tagged = blocks.SelectMany(b => Regex.Matches(b, "Text=\"(?<t>[^\"]+)\"").Select(m => m.Groups["t"].Value)).ToList();
        foreach ((string header, int times) in new[]
                 {
                     ("THERMAL", 1), ("DISSOLVED GAS ANALYSIS", 1), ("PROTECTION", 1), ("EVENT LOG", 3), ("ROUTE INTEGRITY", 1),
                     ("THERMAL ENVELOPE", 1), ("ACCESS &amp; CIVIL", 1), ("SUBSYSTEMS", 1),
                 })
            Assert.True(tagged.Count(t => t == header) == times, $"{header}: {tagged.Count(t => t == header)} tagged panels, expected {times}");
        foreach (string caption in new[] { "Caption=\"TOP-OIL  DEMO\"", "Caption=\"HOT-SPOT  DEMO\"", "Caption=\"CONDUCTOR  DEMO\"", "Text=\"TEMPERATURES: STATIC DEMO\"" })
            Assert.Contains(caption, avalonia, StringComparison.Ordinal);
        string theme = Read("src", "GridSim.App", "Theme", "ControlRoom.axaml");
        Assert.Contains("<Style Selector=\"TextBlock.StaticDemoTag\">", theme, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Text\" Value=\"STATIC DEMO\" />", theme, StringComparison.Ordinal);
        Assert.DoesNotContain("demo data", avalonia, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_page_the_Avalonia_factory_makes_has_its_template_and_no_placeholder_page_exists()
    {
        string avalonia = Avalonia();
        var explorer = new NavigableAssetExplorer(AppAssetPageFactory.Instance);
        AssetPageModel[] pages =
        {
            explorer.Home, explorer.CreateGeneratorFleet(), explorer.CreatePhasorFleet(), explorer.CreateInterconnectorFleet(),
            explorer.CreateTransformerFleet(), explorer.CreateCircuitFleet(), explorer.CreateSubstationFleet(), explorer.CreateTapChangerFleet(),
            explorer.CreateSubstationDetail(1), explorer.CreateGeneratorDetail(0, 1, "G"), explorer.CreateInterconnectorDetail(0, 1, "I"),
            explorer.CreateCircuitDetail(0, 1, 2, "C"), explorer.CreateTransformerDetail(0, 1, 2, "T"),
        };
        Assert.Equal(13, pages.Select(p => p.GetType()).Distinct().Count());
        foreach (AssetPageModel p in pages)
        {
            string prefix = p.GetType().Namespace == "GridSim.App.Assets" ? "assets:" : "pages:";
            Assert.Contains($"<DataTemplate DataType=\"{prefix}{p.GetType().Name}\">", avalonia, StringComparison.Ordinal);
            Assert.False(p.GetType().IsGenericType, $"{p.GetType()}: an AXAML template needs a closed, named type");
        }
        foreach (string dir in new[] { Path.Combine(RepoRoot(), "src", "GridSim.App", "Assets"), Path.Combine(RepoRoot(), "src", "GridSim.Ui", "Assets") })
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                Assert.DoesNotContain("PlaceholderPage", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Under_S7_the_protection_tag_shows_only_while_the_panel_is_the_demo()
    {
        // Test added 2026-10-20 (ASSETS fix S7, Mark approved): the PROTECTION panel's STATIC DEMO tag is shown by the
        // page's ProtectionIsDemo flag (true over the demo rows, false over the case's own settings: both directions are
        // asserted by behaviour in GridSim.Tests UiAssetFixesTests and the parity test's FixedS7ProtectionTag), exactly as
        // the WPF template binds it; every other STATIC DEMO tag in the AXAML stays unconditional.
        string avalonia = Avalonia();
        Assert.Matches(new Regex(@"<TextBlock Classes=""StaticDemoTag"" DockPanel\.Dock=""Right"" IsVisible=""\{Binding ProtectionIsDemo\}"" />\s*<TextBlock Text=""PROTECTION"""), avalonia);
        List<string> tags = Regex.Matches(avalonia, @"<TextBlock[^>]*Classes=""StaticDemoTag""[^>]*/>").Select(m => m.Value).ToList();
        Assert.Equal(1, tags.Count(t => t.Contains("IsVisible", StringComparison.Ordinal)));
    }
}
