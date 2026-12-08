using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GridSim.Core.IO;
using GridSim.Core.Model;
using GridSim.Ui.Hosting;
using GridSim.Ui.Presentation;
using Xunit;

namespace GridSim.Tests.Ui;

/// <summary>
/// UI programme slice 1.8: the GDA bridge of the Avalonia app (GridSim.Ui.Hosting.BridgeChoices and BridgeSession).
/// The trip-by-name refusal gives the documented answers, and the Avalonia transport bar's bridge pickers list the shared
/// choices, bind the session's selection and show only in bridge mode. (The tests that read the WPF window's bridge
/// code and compared the choices, constants, texts and picker attributes with it went with the WPF app, 2026-11-30.)
/// </summary>
public sealed class UiBridgeParityTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Root()
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GridSim.slnx"))) return d.FullName;
        throw new InvalidOperationException("The GridSim checkout (GridSim.slnx) was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void The_shared_trip_refusal_answers_as_documented()
    {
        // The toy network of BridgeProtocolTests: SlackGen, UnitA; L1-2, T2-3.
        GridModel m = BridgeProtocol.ReadTopology("""
        { "type": "topology", "model": { "name": "toy3", "baseMva": 100,
          "buses": [ { "id": 1, "type": "Slack", "baseKv": 400, "name": "Slack400" }, { "id": 2, "type": "Pv", "baseKv": 400, "name": "Gen400" },
                     { "id": 3, "type": "Pq", "baseKv": 132, "pd": 80, "qd": 20, "name": "Load132" } ],
          "generators": [ { "bus": 1, "pg": 0, "name": "SlackGen" }, { "bus": 2, "pg": 120, "vg": 1.02, "mBase": 200, "h": 4.0, "name": "UnitA", "type": "CCGT" } ],
          "branches": [ { "from": 1, "to": 2, "r": 0.004, "x": 0.04, "b": 0.02, "rateAMva": 500, "name": "L1-2" },
                        { "from": 2, "to": 3, "r": 0.006, "x": 0.08, "tap": 1.0, "rateAMva": 250, "name": "T2-3", "isTransformer": true } ] } }
        """).ToModel();
        Assert.Null(BridgeChoices.TripRefusal(m, "UnitA"));
        Assert.Null(BridgeChoices.TripRefusal(m, "l1-2"));   // case-insensitive, as the server matches
        Assert.Equal("it has no name, and the bridge selects the element to trip by name", BridgeChoices.TripRefusal(m, null));
        Assert.Equal("it has no name, and the bridge selects the element to trip by name", BridgeChoices.TripRefusal(m, "  "));
        Assert.Equal("its name matches 2 elements in this model, and the bridge selects by name, so it could trip a different one",
            BridgeChoices.TripRefusal(m, "-"));
        Assert.Equal("its name matches 0 elements in this model, and the bridge selects by name, so it could trip a different one",
            BridgeChoices.TripRefusal(m, "nowhere"));
        Assert.Throws<ArgumentNullException>(() => BridgeChoices.TripRefusal(null!, "x"));
    }

    [Fact]
    public void The_bridge_pickers_list_the_shared_choices_and_show_only_in_bridge_mode()
    {
        XElement ava = XDocument.Load(Path.Combine(Root(), "src", "GridSim.App", "MainWindow.axaml")).Root!;
        XElement Named(XElement root, string name) =>
            Assert.Single(root.Descendants(), e => (string?)e.Attribute(X + "Name") == name);

        // Shown exactly while the feed is a bridge source.
        foreach (string name in new[] { "BridgeZoneLabel", "BridgeZonePicker", "BridgeStartLabel", "BridgeStartPicker", "BridgeSourceLabel", "BridgeSourcePicker" })
            Assert.Equal("{Binding Run.IsBridge}", (string?)Named(ava, name).Attribute("IsVisible"));
        // The pickers list the shared choices and bind the session's selection.
        Assert.Equal("{x:Static hosting:BridgeChoices.Zones}", (string?)Named(ava, "BridgeZonePicker").Attribute("ItemsSource"));
        Assert.Equal("{Binding Run.Bridge.SelectedZone}", (string?)Named(ava, "BridgeZonePicker").Attribute("SelectedItem"));
        Assert.Equal("{x:Static hosting:BridgeChoices.Starts}", (string?)Named(ava, "BridgeStartPicker").Attribute("ItemsSource"));
        Assert.Equal("{Binding Run.Bridge.SelectedStart}", (string?)Named(ava, "BridgeStartPicker").Attribute("SelectedItem"));
        Assert.Equal("{x:Static hosting:BridgeChoices.Sources}", (string?)Named(ava, "BridgeSourcePicker").Attribute("ItemsSource"));
        Assert.Equal("{Binding Run.Bridge.SelectedSource}", (string?)Named(ava, "BridgeSourcePicker").Attribute("SelectedItem"));
        // SPEED is disabled on a bridge feed.
        Assert.Equal("{Binding Run.CanChooseSpeed}", (string?)Named(ava, "SpeedButton").Attribute("IsEnabled"));
    }
}
