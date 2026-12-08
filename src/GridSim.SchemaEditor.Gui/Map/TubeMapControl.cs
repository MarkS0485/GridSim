using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GridSim.SchemaEditor.Gui.Map;

/// <summary>
/// The NETWORK MAP: the case drawn as a London Underground style schematic, in the look of the GridSim brand mark (the
/// dark tile, thick coloured lines at clean angles, white stations). Stations are buses (white dots with a dark
/// outline); a voltage level is a line colour (<see cref="TubeBands"/>); buses joined by transformers are interchanges
/// (white rings joined by a white connector). Wheel zooms about the pointer, drag pans, a click selects a station
/// (<see cref="StationClicked"/>), hovering shows its name, kV and type. Labels appear beside the stations once zoomed
/// in far enough, placed so they do not overlap each other or a station.
/// The layout comes from <see cref="TubeLayout"/>; this control only draws it (cached geometry per voltage band).
/// </summary>
internal sealed class TubeMapControl : Control
{
    private const double LabelScale = 15;     // px per grid cell from which labels are shown
    private const double MinScale = 0.25, MaxScale = 160;
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private readonly Typeface _face, _bold;
    private readonly IBrush _tile = new SolidColorBrush(TubeBands.Tile);
    private readonly IBrush _white = new SolidColorBrush(TubeBands.Station);
    private readonly IBrush _accent = new SolidColorBrush(Color.Parse("#21C7E6"));
    private readonly IBrush _muted = new SolidColorBrush(Color.Parse("#8492A0"));
    private readonly IBrush _tipBg = new SolidColorBrush(Color.Parse("#F0131A23"));
    private readonly IBrush[] _bandBrush = TubeBands.All.Select(b => (IBrush)new SolidColorBrush(b.Colour)).ToArray();

    private TubeGraph? _g;
    private int[] _gx = Array.Empty<int>(), _gy = Array.Empty<int>();
    private bool[] _interchange = Array.Empty<bool>();
    private StreamGeometry?[] _bandGeometry = Array.Empty<StreamGeometry?>();
    private StreamGeometry?[] _thinGeometry = Array.Empty<StreamGeometry?>();
    private StreamGeometry? _connectors;
    private List<(int A, int B)> _connectorPairs = new();
    private readonly Dictionary<long, int> _cell = new();
    private int[] _labelOrder = Array.Empty<int>();
    private readonly Dictionary<int, FormattedText> _labels = new();
    private string _message = "";

    private double _scale = 20;
    private Vector _offset;
    private bool _fitPending, _userMoved;
    private int _hover = -1, _selected = -1;
    private Point _pointer, _pressAt;
    private Vector _offsetAtPress;
    private bool _pressed, _dragging;

    public TubeMapControl(FontFamily font)
    {
        _face = new Typeface(font);
        _bold = new Typeface(font, FontStyle.Normal, FontWeight.SemiBold);
        ClipToBounds = true;
        Focusable = true;
    }

    /// <summary>A station was clicked: its index in the current <see cref="TubeGraph"/>.</summary>
    public event Action<int>? StationClicked;

    public TubeGraph? Graph => _g;

    /// <summary>The grid cell of every station on the map, by bus id (for the incremental update after an edit).</summary>
    public IReadOnlyDictionary<int, (int X, int Y)> PositionsById()
    {
        var d = new Dictionary<int, (int, int)>();
        if (_g is null) return d;
        for (int i = 0; i < _g.Count; i++) d[_g.Ids[i]] = (_gx[i], _gy[i]);
        return d;
    }

    /// <summary>Nothing to draw, with a message in the middle ("Laying out ...", "Open a case ...").</summary>
    public void Clear(string message)
    {
        _g = null;
        _message = message;
        _hover = _selected = -1;
        _labels.Clear();
        InvalidateVisual();
    }

    public void ShowMessage(string message)
    {
        _message = message;
        InvalidateVisual();
    }

    /// <summary>Show a laid-out map. <paramref name="fit"/> fits it to the window; otherwise the view stays where it was.</summary>
    public void SetLayout(TubeGraph g, int[] gx, int[] gy, int[] group, bool fit)
    {
        ArgumentNullException.ThrowIfNull(g);
        _g = g;
        _gx = gx;
        _gy = gy;
        _message = "";
        _hover = -1;
        if (_selected >= g.Count) _selected = -1;
        _labels.Clear();
        _cell.Clear();
        for (int i = 0; i < g.Count; i++) _cell[Key(gx[i], gy[i])] = i;

        // Interchanges: stations whose group has more than one bus.
        var groupSize = new Dictionary<int, int>();
        foreach (int gr in group) groupSize[gr] = groupSize.GetValueOrDefault(gr) + 1;
        _interchange = new bool[g.Count];
        for (int i = 0; i < g.Count; i++) _interchange[i] = groupSize[group[i]] > 1;
        foreach (TubeLink l in g.Links) if (l.Transformer) { _interchange[l.A] = true; _interchange[l.B] = true; }

        // One geometry per band (lines), one for the interchange connectors (transformers). Parallel circuits share a path.
        (int X, int Y)[][] routes = TubeLayout.Route(g, gx, gy);
        var band = new List<int>[TubeBands.All.Length];
        var conn = new List<int>();
        var thin = new List<int>[TubeBands.All.Length];
        var pairs = new List<(int, int)>();
        var seen = new HashSet<(int, int, bool)>();
        for (int e = 0; e < g.Links.Count; e++)
        {
            TubeLink l = g.Links[e];
            if (!seen.Add((l.A, l.B, l.Transformer))) continue;
            // A transformer between neighbouring cells of one interchange is its white connector; one that the layout
            // could not keep beside its partner (the group was full) is drawn as a thin link in the lower kV's colour.
            if (l.Transformer)
            {
                (int X, int Y)[] r = routes[e];
                bool adjacent = r.Length == 2 && Math.Max(Math.Abs(r[1].X - r[0].X), Math.Abs(r[1].Y - r[0].Y)) <= 1;
                if (adjacent) { conn.Add(e); pairs.Add((l.A, l.B)); }
                else { int tb = TubeBands.Of(Math.Min(g.Kv[l.A], g.Kv[l.B])); (thin[tb] ??= new List<int>()).Add(e); }
                continue;
            }
            int b = TubeBands.Of(Math.Max(g.Kv[l.A], g.Kv[l.B]));
            (band[b] ??= new List<int>()).Add(e);
        }
        _bandGeometry = band.Select(list => list is null ? null : Geometry(routes, list)).ToArray();
        _thinGeometry = thin.Select(list => list is null ? null : Geometry(routes, list)).ToArray();
        _connectors = conn.Count > 0 ? Geometry(routes, conn) : null;
        _connectorPairs = pairs;

        // Label priority: interchanges, then higher kV, then more links, then bus id.
        _labelOrder = Enumerable.Range(0, g.Count)
            .OrderByDescending(i => _interchange[i]).ThenByDescending(i => g.Kv[i]).ThenByDescending(i => g.Degree[i]).ThenBy(i => i).ToArray();
        if (fit) _fitPending = true;
        InvalidateVisual();
    }

    private static StreamGeometry Geometry((int X, int Y)[][] routes, List<int> edges)
    {
        var geo = new StreamGeometry();
        using StreamGeometryContext c = geo.Open();
        foreach (int e in edges)
        {
            (int X, int Y)[] r = routes[e];
            c.BeginFigure(new Point(r[0].X, r[0].Y), false);
            for (int i = 1; i < r.Length; i++) c.LineTo(new Point(r[i].X, r[i].Y));
            c.EndFigure(false);
        }
        return geo;
    }

    /// <summary>Highlight a station (the bus selected in RECORDS / PROPERTIES), -1 for none; pans to it when it is off screen.</summary>
    public void Highlight(int station, bool bringIntoView)
    {
        _selected = _g is not null && station >= 0 && station < _g.Count ? station : -1;
        if (_selected >= 0 && bringIntoView && Bounds.Width > 0)
        {
            Point p = ToScreen(_selected);
            if (p.X < 20 || p.Y < 20 || p.X > Bounds.Width - 20 || p.Y > Bounds.Height - 20)
                _offset = new Vector(Bounds.Width / 2 - _gx[_selected] * _scale, Bounds.Height / 2 - _gy[_selected] * _scale);
        }
        InvalidateVisual();
    }

    /// <summary>Fit the whole map to the window.</summary>
    public void Fit()
    {
        _fitPending = true;
        InvalidateVisual();
    }

    /// <summary>Until the user pans or zooms, a resized window refits the map (the window is often sized after the first fit).</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_g is not null && !_userMoved && (Math.Abs(finalSize.Width - Bounds.Width) > 1 || Math.Abs(finalSize.Height - Bounds.Height) > 1))
            _fitPending = true;
        return base.ArrangeOverride(finalSize);
    }

    private void DoFit()
    {
        _fitPending = false;
        _userMoved = false;
        if (_g is null || _g.Count == 0 || Bounds.Width < 10 || Bounds.Height < 10) return;
        int minX = _gx.Min(), maxX = _gx.Max(), minY = _gy.Min(), maxY = _gy.Max();
        double w = maxX - minX + 2, h = maxY - minY + 2;
        _scale = Math.Clamp(Math.Min(Bounds.Width / w, Bounds.Height / h) * 0.94, MinScale, 48);
        _offset = new Vector(Bounds.Width / 2 - (minX + maxX) / 2.0 * _scale, Bounds.Height / 2 - (minY + maxY) / 2.0 * _scale);
    }

    private Point ToScreen(int i) => new(_gx[i] * _scale + _offset.X, _gy[i] * _scale + _offset.Y);

    private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

    private double StationRadius => Math.Clamp(_scale * 0.32, 1.6, 10);

    private double LineWidth => Math.Clamp(_scale * 0.19, 1.1, 6.5);

    // =================================================================================================================
    // Drawing
    // =================================================================================================================

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(_tile, null, bounds, 6, 6);
        if (_g is null || _g.Count == 0)
        {
            if (_message.Length > 0)
            {
                var t = Text(_message, 14, _muted, _face);
                context.DrawText(t, new Point((bounds.Width - t.Width) / 2, (bounds.Height - t.Height) / 2));
            }
            return;
        }
        if (_fitPending) DoFit();

        double s = _scale, r = StationRadius, w = LineWidth;
        using (context.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
        {
            for (int b = _bandGeometry.Length - 1; b >= 0; b--)
                if (_bandGeometry[b] is StreamGeometry geo)
                    context.DrawGeometry(null, new Pen(_bandBrush[b], w / s, null, PenLineCap.Round, PenLineJoin.Round), geo);
            for (int b = _thinGeometry.Length - 1; b >= 0; b--)
                if (_thinGeometry[b] is StreamGeometry geo)
                    context.DrawGeometry(null, new Pen(_bandBrush[b], w * 0.45 / s, null, PenLineCap.Round, PenLineJoin.Round), geo);
            if (_connectors is not null)
            {
                double outline = Math.Max(1, r * 0.4);
                context.DrawGeometry(null, new Pen(_tile, (r * 0.8 + 2 * outline) / s, null, PenLineCap.Round, PenLineJoin.Round), _connectors);
                context.DrawGeometry(null, new Pen(_white, r * 0.8 / s, null, PenLineCap.Round, PenLineJoin.Round), _connectors);
            }
        }

        // Stations, in screen space (their size is clamped in pixels), culled to the window.
        var visible = new List<int>();
        Rect view = bounds.Inflate(r + 2);
        bool outlined = r >= 2.6;
        var stationPen = new Pen(_tile, Math.Max(1, r * 0.3));
        var ringPen = new Pen(_tile, Math.Max(1.2, r * 0.42));
        for (int i = 0; i < _g.Count; i++)
        {
            Point p = ToScreen(i);
            if (!view.Contains(p)) continue;
            visible.Add(i);
            if (_interchange[i]) context.DrawEllipse(_white, outlined ? ringPen : null, p, r * 1.05, r * 1.05);
            else context.DrawEllipse(_white, outlined ? stationPen : null, p, r * 0.82, r * 0.82);
        }

        if (s >= LabelScale) DrawLabels(context, visible, r, bounds);

        if (_selected >= 0)
        {
            Point p = ToScreen(_selected);
            context.DrawEllipse(null, new Pen(_tile, 5), p, r + 6, r + 6);
            context.DrawEllipse(null, new Pen(_accent, 2.5), p, r + 6, r + 6);
        }
        if (_hover >= 0 && _hover != _selected)
            context.DrawEllipse(null, new Pen(_white, 1.5), ToScreen(_hover), r + 4, r + 4);
        if (_hover >= 0 && !_dragging) DrawTip(context, _hover, bounds);
    }

    private static FormattedText Text(string text, double size, IBrush brush, Typeface face) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);

    private void DrawLabels(DrawingContext context, List<int> visible, double r, Rect bounds)
    {
        // Obstacles: every visible station; then labels greedily, by priority, at the first free of four places.
        const double Bucket = 64;
        var grid = new Dictionary<long, List<Rect>>();
        void Add(Rect q)
        {
            for (long bx = (long)Math.Floor(q.X / Bucket); bx <= (long)Math.Floor(q.Right / Bucket); bx++)
                for (long by = (long)Math.Floor(q.Y / Bucket); by <= (long)Math.Floor(q.Bottom / Bucket); by++)
                {
                    long k = (bx << 32) ^ (by & 0xFFFFFFFFL);
                    if (!grid.TryGetValue(k, out List<Rect>? l)) grid[k] = l = new List<Rect>();
                    l.Add(q);
                }
        }
        bool Free(Rect q)
        {
            if (q.X < 0 || q.Y < 0 || q.Right > bounds.Width || q.Bottom > bounds.Height) return false;
            for (long bx = (long)Math.Floor(q.X / Bucket); bx <= (long)Math.Floor(q.Right / Bucket); bx++)
                for (long by = (long)Math.Floor(q.Y / Bucket); by <= (long)Math.Floor(q.Bottom / Bucket); by++)
                    if (grid.TryGetValue((bx << 32) ^ (by & 0xFFFFFFFFL), out List<Rect>? l))
                        foreach (Rect o in l) if (o.Intersects(q)) return false;
            return true;
        }
        var isVisible = new HashSet<int>(visible);
        foreach (int i in visible)
        {
            Point p = ToScreen(i);
            Add(new Rect(p.X - r, p.Y - r, 2 * r, 2 * r));
        }
        // The interchange connectors are obstacles too, so a label never sits on one.
        foreach ((int a, int b) in _connectorPairs)
        {
            if (!isVisible.Contains(a) && !isVisible.Contains(b)) continue;
            Point pa = ToScreen(a), pb = ToScreen(b);
            Add(new Rect(pa, pb).Normalize().Inflate(r * 0.6));
        }
        int placed = 0;
        double size = Math.Clamp(_scale * 0.5, 10, 13);
        var spots = new Rect[4];
        foreach (int i in _labelOrder)
        {
            if (!isVisible.Contains(i)) continue;
            if (placed >= 1500) break;
            string name = _g!.Names[i].Length > 0 ? _g.Names[i] : "bus " + _g.Ids[i].ToString(CultureInfo.InvariantCulture);
            if (!_labels.TryGetValue(i, out FormattedText? t))
                _labels[i] = t = Text(name, size, _white, _interchange[i] ? _bold : _face);
            Point p = ToScreen(i);
            double gap = r + 3;
            spots[0] = new Rect(p.X + gap, p.Y - t.Height / 2, t.Width, t.Height);
            spots[1] = new Rect(p.X - gap - t.Width, p.Y - t.Height / 2, t.Width, t.Height);
            spots[2] = new Rect(p.X - t.Width / 2, p.Y - gap - t.Height, t.Width, t.Height);
            spots[3] = new Rect(p.X - t.Width / 2, p.Y + gap, t.Width, t.Height);
            foreach (Rect q in spots)
            {
                if (!Free(q)) continue;
                context.DrawText(t, q.TopLeft);
                Add(q);
                placed++;
                break;
            }
        }
    }

    private void DrawTip(DrawingContext context, int i, Rect bounds)
    {
        TubeGraph g = _g!;
        string kv = g.Kv[i].ToString("0.###", CultureInfo.InvariantCulture);
        int lines = 0, tx = 0;
        foreach (TubeLink l in g.Links) if (l.A == i || l.B == i) { if (l.Transformer) tx++; else lines++; }
        string text = (g.Names[i].Length > 0 ? g.Names[i] : "(no name)") + "\n" +
            string.Create(CultureInfo.InvariantCulture, $"bus {g.Ids[i]}  |  {kv} kV  |  type {g.Types[i]}\n") +
            string.Create(CultureInfo.InvariantCulture, $"{lines} line(s), {tx} transformer(s), {g.Generators[i]} generator(s), {g.Demands[i]} demand(s)\n") +
            "click selects it in RECORDS / PROPERTIES";
        FormattedText t = Text(text, 12, _white, _face);
        double x = _pointer.X + 16, y = _pointer.Y + 18;
        if (x + t.Width + 16 > bounds.Width) x = Math.Max(4, _pointer.X - t.Width - 24);
        if (y + t.Height + 12 > bounds.Height) y = Math.Max(4, _pointer.Y - t.Height - 20);
        var box = new Rect(x, y, t.Width + 16, t.Height + 10);
        context.DrawRectangle(_tipBg, new Pen(_bandBrush[TubeBands.Of(g.Kv[i])], 1.5), box, 4, 4);
        context.DrawText(t, new Point(x + 8, y + 5));
    }

    // =================================================================================================================
    // Pointer: hover, click, drag to pan, wheel to zoom
    // =================================================================================================================

    private int HitTest(Point p)
    {
        if (_g is null) return -1;
        double wx = (p.X - _offset.X) / _scale, wy = (p.Y - _offset.Y) / _scale;
        int cx = (int)Math.Round(wx, MidpointRounding.AwayFromZero), cy = (int)Math.Round(wy, MidpointRounding.AwayFromZero);
        double reach = StationRadius + 5, best = double.MaxValue;
        int hit = -1;
        for (int ox = -1; ox <= 1; ox++)
            for (int oy = -1; oy <= 1; oy++)
                if (_cell.TryGetValue(Key(cx + ox, cy + oy), out int i))
                {
                    Point q = ToScreen(i);
                    double d = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                    if (d <= reach && d < best) { best = d; hit = i; }
                }
        return hit;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _dragging = false;
        _pressAt = e.GetPosition(this);
        _offsetAtPress = _offset;
        e.Pointer.Capture(this);
        Focus();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        if (_pressed)
        {
            Vector moved = _pointer - _pressAt;
            if (!_dragging && Math.Abs(moved.X) + Math.Abs(moved.Y) > 4) _dragging = true;
            if (_dragging) { _offset = _offsetAtPress + moved; _userMoved = true; InvalidateVisual(); return; }
        }
        int h = HitTest(_pointer);
        Cursor = h >= 0 ? HandCursor : Cursor.Default;
        if (h != _hover || h >= 0) { _hover = h; InvalidateVisual(); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);
        if (!_dragging)
        {
            int h = HitTest(e.GetPosition(this));
            if (h >= 0)
            {
                _selected = h;
                InvalidateVisual();
                StationClicked?.Invoke(h);
            }
        }
        _dragging = false;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover < 0) return;
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Point p = e.GetPosition(this);
        double factor = Math.Pow(1.2, e.Delta.Y);
        double next = Math.Clamp(_scale * factor, MinScale, MaxScale);
        factor = next / _scale;
        _offset = new Vector(p.X - (p.X - _offset.X) * factor, p.Y - (p.Y - _offset.Y) * factor);
        _scale = next;
        _userMoved = true;
        _labels.Clear();
        InvalidateVisual();
        e.Handled = true;
    }
}
