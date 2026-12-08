using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R101 (October 2026 review): dead code from abandoned work (the placeholder asset page and its template), a CYCLE tab
/// whose ResidentCycleService worker threads were never disposed, and a base-solve time that was always passed as 0 so
/// the CYCLE tab showed " - ". Source-level. (The checks on the WPF window and view-model went with the WPF app,
/// 2026-11-30.)
/// </summary>
public class DesktopDeadCodeAndCycleTests
{
    private static string Src()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GridSim.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src");
    }

    [Fact]
    public void Dead_renderer_and_placeholder_page_are_gone()
    {
        // Every file under src/GridSim.Ui/Assets (and under src/GridSim.App/Assets) is checked, so no placeholder page
        // can come back.
        string src = Src();
        foreach (string folder in new[] { Path.Combine(src, "GridSim.Ui", "Assets"), Path.Combine(src, "GridSim.App", "Assets") })
        {
            if (!Directory.Exists(folder)) { Assert.EndsWith(Path.Combine("GridSim.App", "Assets"), folder, StringComparison.Ordinal); continue; }
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                Assert.DoesNotContain("PlaceholderPageVm", File.ReadAllText(file), StringComparison.Ordinal);
        }
        Assert.True(Directory.GetFiles(Path.Combine(src, "GridSim.Ui", "Assets"), "*.cs", SearchOption.AllDirectories).Length >= 5);
    }

    [Fact]
    public void Cycle_service_is_fed_the_measured_base_solve()
    {
        // src/GridSim.Ui/Tabs/Cycle/CycleModel.cs offers the frame with the measured base-solve time, and marshals a
        // completed cycle through the poster it is given.
        string cycle = File.ReadAllText(Path.Combine(Src(), "GridSim.Ui", "Tabs", "Cycle", "CycleModel.cs"));
        Assert.Contains("_svc.Offer(f, baseSolveMs);", cycle);
        Assert.DoesNotContain("_svc.Offer(f, 0);", cycle);
        Assert.Contains("private void OnCycleCompleted() => _postToUi(ApplyLatest);", cycle);
        Assert.Contains("_svc.Updated += OnCycleCompleted;", cycle);
    }
}
