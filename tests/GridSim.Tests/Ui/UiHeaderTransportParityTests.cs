using System.Text.RegularExpressions;
using System.Xml.Linq;
using GridSim.Ui.Schematic;
using GridSim.Ui.Shell;
using Xunit;

namespace GridSim.Tests.Ui;

/// <summary>
/// UI programme slice 1.7: the header and transport-bar extras of the Avalonia window (src/GridSim.App/MainWindow.axaml
/// and Run/RunViewModel.cs): the COLOR button's cycle (<see cref="MapCommands.NextColourMode"/>), the toggle buttons'
/// opacities (<see cref="MapCommands.ToggleButtonOpacity"/>), the replay timeline-reset rule of the scrubber, restart and
/// step back, the window title, and which transport controls show for a replay and for a live case. (The checks that
/// read the WPF window and compared labels, cycle, opacities, title and every control's size, margin, text and tip with
/// it went with the WPF app, 2026-11-30.)
/// </summary>
public sealed class UiHeaderTransportParityTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Root()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException("The GridSim checkout (GridSim.slnx) was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void The_COLOR_button_cycles_through_all_the_modes_and_comes_back()
    {
        // The cycle visits all four modes and comes back.
        var seen = new List<MapColourMode>();
        MapColourMode at = MapColourMode.Loading;
        for (int i = 0; i < 4; i++) { seen.Add(at); at = MapCommands.NextColourMode(at); }
        Assert.Equal(MapColourMode.Loading, at);
        Assert.Equal(4, seen.Distinct().Count());
    }

    [Fact]
    public void The_toggle_buttons_use_the_documented_opacities()
    {
        Assert.Equal(1.0, MapCommands.ButtonOnOpacity);
        Assert.Equal(0.55, MapCommands.ButtonOffOpacity);
        Assert.Equal(1.0, MapCommands.ToggleButtonOpacity(shown: true));
        Assert.Equal(0.55, MapCommands.ToggleButtonOpacity(shown: false));
        Assert.Equal(0.55, MapCommands.ToggleButtonOpacity(shown: true, available: false));
        Assert.Equal(0.55, MapCommands.ToggleButtonOpacity(shown: false, available: false));
    }

    [Fact]
    public void The_replay_moves_reset_the_timeline_where_they_should()
    {
        // Restart and step back reset after the move and before the render; next frame never; a scrub on a backward move
        // or onto frame 0. The Avalonia run view model's source, read as text.
        string app = File.ReadAllText(Path.Combine(Root(), "src", "GridSim.App", "Run", "RunViewModel.cs")).Replace("\r\n", "\n");
        Assert.Matches(@"Host\.ReplayRestart\(\);\s*\n\s*TimelineReset\?\.Invoke\(this, EventArgs\.Empty\);[^\n]*\n\s*ShowReplayFrame", app);
        Assert.Matches(@"Host\.ReplayRewind\(\);\s*\n\s*TimelineReset\?\.Invoke\(this, EventArgs\.Empty\);\s*\n\s*ShowReplayFrame", app);
        Assert.Contains("if (at.Cursor.Index == 0 || at.Cursor.Index < at.Before) TimelineReset?.Invoke(this, EventArgs.Empty);", app, StringComparison.Ordinal);
        Assert.Contains("SeekReplay((int)Math.Round(value));", app, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_title_is_the_stem_then_the_tier_line()
    {
        // The stem, then the run pipeline's tier line, built from the version and the licence tier.
        string vm = File.ReadAllText(Path.Combine(Root(), "src", "GridSim.App", "MainWindowViewModel.cs"));
        string run = File.ReadAllText(Path.Combine(Root(), "src", "GridSim.App", "Run", "RunViewModel.cs"));
        Assert.Contains("public const string TitleStem = \"GridSim  -  GB Transmission Control\";", vm, StringComparison.Ordinal);
        Assert.Contains("Title = $\"{TitleStem}  -  {Run.LicenceTierText}\";", vm, StringComparison.Ordinal);
        Assert.Contains("LicenceTierText = $\"v{GridSim.Core.BuildInfo.Version}  -  {licence.Entitlement.Tier.DisplayName()} licence\";",
            run, StringComparison.Ordinal);
        // And the window binds its title to it.
        XElement ava = XDocument.Load(Path.Combine(Root(), "src", "GridSim.App", "MainWindow.axaml")).Root!;
        Assert.Equal("{Binding Title}", (string?)ava.Attribute("Title"));
    }

    [Fact]
    public void The_replay_only_and_live_only_controls_show_only_in_their_mode()
    {
        XElement ava = XDocument.Load(Path.Combine(Root(), "src", "GridSim.App", "MainWindow.axaml")).Root!;
        XElement Named(XElement root, string name) =>
            Assert.Single(root.Descendants(), e => (string?)e.Attribute(X + "Name") == name);

        // The replay-only controls are shown only for a replay, the STEP picker only for a live case.
        foreach (string a in new[] { "RestartButton", "StepBackButton", "FrameReadout", "Scrubber" })
            Assert.Equal("{Binding Run.IsReplay}", (string?)Named(ava, a).Attribute("IsVisible"));
        Assert.Equal("{Binding Run.IsLive}", (string?)Named(ava, "StepPicker").Attribute("IsVisible"));
    }
}
