using System.Xml.Linq;
using GridSim.Ui.Tabs.Harmonics;
using Xunit;

namespace GridSim.Tests.Ui;

/// <summary>
/// UI programme slice 1.7: the HARMONICS tab, four fixed texts held by the shared <see cref="HarmonicsModel"/> and shown
/// by the Avalonia view (src/GridSim.App/Tabs/HarmonicsView.axaml). These tests check the model's texts and that the view
/// binds each of them in order and scrolls vertically. (The checks that read the WPF window's HARMONICS XAML and compared
/// the words, sizes, weights, margins, font and colour with it went with the WPF app, 2026-11-30.)
/// </summary>
public sealed class UiHarmonicsParityTests
{
    private static readonly XNamespace Ava = "https://github.com/avaloniaui";

    private static string Root()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException("The GridSim checkout (GridSim.slnx) was not found above " + AppContext.BaseDirectory);
    }

    private static XElement AvaloniaView() =>
        XDocument.Load(Path.Combine(Root(), "src", "GridSim.App", "Tabs", "HarmonicsView.axaml")).Root!;

    [Fact]
    public void The_model_holds_four_texts_and_its_properties_give_the_same_words()
    {
        Assert.Equal(4, HarmonicsModel.Texts.Count);

        // The bindable properties give the same words as the constants, one for one.
        var m = new HarmonicsModel();
        Assert.Equal(new[] { m.Title, m.Summary, m.Command, m.Note }, HarmonicsModel.Texts);
        Assert.Equal("gridsim harmonics <case> [--spectra <gridsim-harmonics/1.json> | --synth-sources] [--enableExport]", m.Command);

        // The honesty rule holds for the shared text.
        Assert.Contains("cannot be run from this app or the CLI yet", m.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Avalonia_view_binds_the_four_texts_in_order_and_scrolls()
    {
        XElement avaPanel = Assert.Single(AvaloniaView().Descendants(Ava + "StackPanel"));
        // It scrolls vertically when the window is short.
        Assert.Equal("Auto", (string?)Assert.Single(AvaloniaView().Descendants(Ava + "ScrollViewer")).Attribute("VerticalScrollBarVisibility"));

        XElement[] ava = avaPanel.Elements(Ava + "TextBlock").ToArray();
        string[] bindings = { "{Binding Title}", "{Binding Summary}", "{Binding Command}", "{Binding Note}" };
        Assert.Equal(bindings.Length, ava.Length);
        for (int i = 0; i < ava.Length; i++)
            Assert.Equal(bindings[i], (string?)ava[i].Attribute("Text"));
    }
}
