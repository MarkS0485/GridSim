using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GridSim.Core.IO.Json.CaseEditing;
using GridSim.SchemaEditor.Gui.Map;
using GridSim.SchemaEditor.Ui.Views;

namespace GridSim.SchemaEditor.Gui;

/// <summary>
/// The NETWORK MAP tab: the tube map of the open case. It is laid out when the tab is first shown (on a worker thread;
/// cached per case topology, in memory and in the editor's settings folder), follows edits (new stations placed beside
/// their neighbours, RE-LAYOUT for a fresh map), and shares the selection with RECORDS / PROPERTIES both ways.
/// </summary>
internal sealed partial class MainWindow
{
    private TubeMapControl _map = null!;
    private bool _mapStale = true;       // the case changed since the map was last built
    private bool _mapFitNext = true;     // fit the next layout to the window (a new case)
    private int _mapGeneration;          // the layout run whose result may still be shown

    private bool MapVisible => CentreTabs.SelectedIndex == 1;

    private void WireMap()
    {
        _map = new TubeMapControl((FontFamily)this.FindResource("UiFont")!);
        MapHost.Children.Insert(0, _map);
        _map.Clear("Open a case (Ctrl+O) to see its network map.");
        _map.StationClicked += SelectBusFromMap;
        MapSeedBox.ItemsSource = new[] { "start: topology only", "start: case layout x / y" };
        MapSeedBox.SelectedIndex = 0;
        MapSeedBox.SelectionChanged += (_, e) => { e.Handled = true; if (S is not null) { _mapFitNext = true; RefreshMap(relayout: false); } };
        MapFitButton.Click += (_, _) => _map.Fit();
        MapRelayoutButton.Click += (_, _) => { if (S is not null) { _mapFitNext = true; RefreshMap(relayout: true); } };
        CentreTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, CentreTabs)) return;   // the lists inside the tabs raise the same routed event
            if (MapVisible && _mapStale) RefreshMap(relayout: false);
        };
    }

    /// <summary>A case was opened or closed.</summary>
    private void MapCaseChanged()
    {
        _mapGeneration++;
        _mapStale = true;
        _mapFitNext = true;
        MapLegend.IsVisible = false;
        MapStatus.Text = "";
        _map.Clear(S is null ? "Open a case (Ctrl+O) to see its network map." : "");
        if (S is not null && MapVisible) RefreshMap(relayout: false);
    }

    /// <summary>The case was edited (any change, undo or redo): rebuild the map now if it is showing, else when it is shown.</summary>
    private void MapEdited()
    {
        _mapStale = true;
        if (S is not null && MapVisible) RefreshMap(relayout: false);
    }

    private bool SeedFromXy => MapSeedBox.SelectedIndex == 1;

    private void RefreshMap(bool relayout)
    {
        if (S is null) return;
        _mapStale = false;
        var sw = Stopwatch.StartNew();
        TubeGraph g = TubeGraph.Build(S);
        double readMs = sw.Elapsed.TotalMilliseconds;
        bool seed = SeedFromXy && g.HasXy;
        string key = g.LayoutKey(seed);
        string counts = string.Create(CultureInfo.InvariantCulture, $"{g.Count:N0} stations, {g.Links.Count:N0} links");
        if (SeedFromXy && !g.HasXy) counts += " (not every bus has layout x / y: started from the topology)";

        if (relayout) TubeLayoutCache.Forget(key);
        else if (TubeLayoutCache.TryGet(key, g, out int[] cx, out int[] cy, out string where))
        {
            int[] group = TubeLayout.Singletons(g.Count);
            ShowMap(g, cx, cy, group, counts + $". Layout from the {where} cache; read {Ms(readMs)}, drawn {Ms(sw.Elapsed.TotalMilliseconds - readMs)}.");
            return;
        }
        else if (_map.Graph is TubeGraph old && old.Count > 0 && g.Count > 0 && !_mapFitNext)
        {
            // An edit: keep every station where it was and place the new ones beside their neighbours.
            var gx = new int[g.Count];
            var gy = new int[g.Count];
            int fresh = TubeLayout.PlaceIncrementally(g, _map.PositionsById(), gx, gy);
            int[] group = TubeLayout.Singletons(g.Count);
            ShowMap(g, gx, gy, group, counts + (fresh == 0
                ? ". Updated after the edit."
                : string.Create(CultureInfo.InvariantCulture, $". {fresh} new station(s) placed beside their neighbours; RE-LAYOUT for a fresh map.")));
            return;
        }

        if (g.Count == 0) { _map.Clear("This case has no buses to map."); MapStatus.Text = ""; return; }
        int generation = ++_mapGeneration;
        _map.Clear(string.Create(CultureInfo.InvariantCulture, $"Laying out {g.Count:N0} stations ..."));
        MapStatus.Text = counts + ". Laying out ...";
        // #615: a layout that another layout or another case supersedes stops at its next check (Compute asks between
        // stages and on every refinement iteration) instead of running to completion for a result nobody will show.
        _ = Task.Run(() => TubeLayout.Compute(g, seed, () => Volatile.Read(ref _mapGeneration) != generation)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (generation != _mapGeneration) { _ = t.Exception; return; }   // another case, or another layout, since (a stopped one is observed and dropped)
            if (t.Exception is not null) { _map.Clear("The map could not be laid out: " + t.Exception.GetBaseException().Message); return; }
            TubeLayout.Result r = t.Result;
            TubeLayoutCache.Put(key, g, r.Gx, r.Gy);
            var draw = Stopwatch.StartNew();
            ShowMap(g, r.Gx, r.Gy, r.Group, "");
            MapStatus.Text = counts + $". Laid out in {Ms(r.Milliseconds)} (read {Ms(readMs)}, routed and drawn {Ms(draw.Elapsed.TotalMilliseconds)}); cached for this case.";
        }), TaskScheduler.Default);
    }

    private static string Ms(double ms) => ms >= 1000
        ? (ms / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " s"
        : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";

    private void ShowMap(TubeGraph g, int[] gx, int[] gy, int[] group, string status)
    {
        bool fit = _mapFitNext;
        _mapFitNext = false;
        _map.SetLayout(g, gx, gy, group, fit);
        if (status.Length > 0) MapStatus.Text = status;
        BuildLegend(g);
        if (TopForm is RecordFormView rf) MapFollowForm(rf);
    }

    private void BuildLegend(TubeGraph g)
    {
        MapLegendRows.Children.Clear();
        MapLegendRows.Children.Add(new TextBlock { Text = "LINES (VOLTAGE CLASSES; kV IN THIS CASE)", Classes = { "Label" } });
        var kvs = new SortedSet<double>[TubeBands.All.Length];
        for (int i = 0; i < g.Count; i++) (kvs[TubeBands.Of(g.Kv[i])] ??= new SortedSet<double>()).Add(g.Kv[i]);
        for (int b = 0; b < TubeBands.All.Length; b++)
        {
            if (kvs[b] is null) continue;
            string text = TubeBands.All[b].Name + ":  " + string.Join(" / ", kvs[b].Reverse().Select(k => k.ToString("0.###", CultureInfo.InvariantCulture))) + " kV";
            MapLegendRows.Children.Add(LegendRow(new Rectangle { Width = 28, Height = 5, RadiusX = 2.5, RadiusY = 2.5, Fill = new SolidColorBrush(TubeBands.All[b].Colour) }, text));
        }
        var white = new SolidColorBrush(TubeBands.Station);
        var tile = new SolidColorBrush(TubeBands.Tile);
        MapLegendRows.Children.Add(LegendRow(new Ellipse { Width = 11, Height = 11, Fill = white, Stroke = tile, StrokeThickness = 2 }, "bus (station)"));
        var ring = new StackPanel { Orientation = Orientation.Horizontal, Width = 28 };
        ring.Children.Add(new Ellipse { Width = 13, Height = 13, Fill = white, Stroke = tile, StrokeThickness = 3 });
        ring.Children.Add(new Rectangle { Width = 4, Height = 7, Fill = white, VerticalAlignment = VerticalAlignment.Center });
        ring.Children.Add(new Ellipse { Width = 13, Height = 13, Fill = white, Stroke = tile, StrokeThickness = 3 });
        MapLegendRows.Children.Add(LegendRow(ring, "interchange (transformer)"));
        MapLegendRows.Children.Add(new TextBlock { Text = "wheel zooms, drag pans, click selects", Classes = { "Label" }, Margin = new Avalonia.Thickness(0, 4, 0, 0) });
        MapLegend.IsVisible = true;
    }

    private static StackPanel LegendRow(Control swatch, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var box = new Grid { Width = 30 };
        swatch.VerticalAlignment = VerticalAlignment.Center;
        swatch.HorizontalAlignment = HorizontalAlignment.Left;
        box.Children.Add(swatch);
        row.Children.Add(box);
        row.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>The reverse selection: the record shown in PROPERTIES is a bus, so highlight its station.</summary>
    private void MapFollowForm(View form)
    {
        if (_map.Graph is not TubeGraph g) return;
        int station = form is RecordFormView rf && g.ByRecord.TryGetValue((rf.Document, rf.ObjectPointer), out int i) ? i : -1;
        _map.Highlight(station, bringIntoView: station >= 0);
    }

    /// <summary>
    /// A station was clicked: select its bus in RECORDS (the first bus list in the section tree that holds it, usually
    /// its voltage level, with the tree following) and show it in PROPERTIES. The map tab stays in front.
    /// </summary>
    private void SelectBusFromMap(int station)
    {
        if (_map.Graph is not TubeGraph g || S is null || station < 0 || station >= g.Count) return;
        RecordRef bus = g.Refs[station];
        int row = TopList is View v && v.RowOf(bus) is int at ? at : -1;
        if (row < 0 && SectionTree.ItemsSource is IEnumerable<TreeViewItem> top && FindListHolding(top, bus, new List<TreeViewItem>()) is (TreeViewItem item, List<TreeViewItem> path, int r))
        {
            _quiet = true;
            try
            {
                foreach (TreeViewItem p in path) p.IsExpanded = true;
                SectionTree.SelectedItem = item;
                FilterBox.Text = "";
            }
            finally { _quiet = false; }
            _list.Clear();
            _list.Add(((NavNode)item.Tag!).Target!);
            RenderList(keepSelection: false);
            row = r;
        }
        if (row >= 0 && _visible.Contains(row)) SelectRow(row);
        else ShowForm(new RecordFormView(S, bus.Document, bus.Pointer, "bus " + g.Ids[station].ToString(CultureInfo.InvariantCulture)));
        Say(string.Create(CultureInfo.InvariantCulture,
            $"Map: bus {g.Ids[station]} {g.Names[station]} ({g.Kv[station]:0.###} kV) selected in RECORDS and PROPERTIES."));
    }

    private static (TreeViewItem Item, List<TreeViewItem> Path, int Row)? FindListHolding(IEnumerable<TreeViewItem> items, RecordRef bus, List<TreeViewItem> path)
    {
        foreach (TreeViewItem i in items)
        {
            if (i.Tag is NavNode { Target: View t } && !IsGroup(t) && t is not RecordFormView)
            {
                t.Refresh();
                if (t.RowOf(bus) is int row && row >= 0) return (i, new List<TreeViewItem>(path), row);
            }
            if (i.ItemsSource is IEnumerable<TreeViewItem> kids)
            {
                path.Add(i);
                if (FindListHolding(kids, bus, path) is { } hit) return hit;
                path.RemoveAt(path.Count - 1);
            }
        }
        return null;
    }
}
