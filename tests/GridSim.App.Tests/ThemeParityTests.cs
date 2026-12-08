using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace GridSim.App.Tests;

/// <summary>The repository root (the folder holding GridSim.slnx), found by walking up from the test binaries.</summary>
internal static class RepoRoot
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(System.IO.Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException($"GridSim.slnx not found above {AppContext.BaseDirectory}");
    }
}

/// <summary>
/// UI programme Phase 1.1: the Avalonia theme is dark and its styles apply the palette. (The tests that read the WPF
/// Theme.xaml and compared every colour, brush, font, size and keyed style with the app resources went with the WPF app,
/// 2026-11-30.)
/// </summary>
public sealed class ThemeParityTests
{
    [AvaloniaFact]
    public void The_app_is_dark_and_the_styles_apply_the_palette()
    {
        Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        var flat = new Button { Content = "x", Classes = { "FlatBtn" } };
        var label = new TextBlock { Text = "x", Classes = { "Label" } };
        var plain = new TextBlock { Text = "x" };
        var card = new Border { Classes = { "Card" }, Child = new StackPanel { Children = { flat, label, plain } } };
        var w = new Window { Content = card };
        w.Show();
        try
        {
            static Color Of(IBrush? b) => Assert.IsAssignableFrom<ISolidColorBrush>(b).Color;
            Assert.Equal(Color.Parse("#FF1B2430"), Of(flat.Background));   // PanelHi
            Assert.Equal(Color.Parse("#FF26323F"), Of(flat.BorderBrush));  // Border
            Assert.Equal(new CornerRadius(4), flat.CornerRadius);
            Assert.Equal(Color.Parse("#FF8492A0"), Of(label.Foreground));  // Muted
            Assert.Equal(11, label.FontSize);
            Assert.Equal(Color.Parse("#FFE6EDF3"), Of(plain.Foreground));  // Text
            Assert.Equal(12, plain.FontSize);                               // BaseFontSize
            Assert.Equal(Color.Parse("#FF131A23"), Of(card.Background));   // Panel

            using var temp = new TempFolder();
            var main = new MainWindow(TestShell.Options(temp));
            Assert.Equal(Color.Parse("#FF0A0E13"), Of(main.Background));   // Bg, as the WPF window
            Assert.Equal(1580, main.Width);
            Assert.Equal(940, main.Height);
            Assert.Equal(1100, main.MinWidth);
            Assert.Equal(700, main.MinHeight);
            Assert.Equal(WindowState.Maximized, main.WindowState);
        }
        finally { w.Close(); }
    }
}
