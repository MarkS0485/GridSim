using System.Diagnostics;

namespace GridSim.SchemaEditor.Gui.Map;

/// <summary>
/// The tube-map layout, from the topology alone (owner's direction, 2026-11-29: "most cases have enough information to
/// map by bus alone; we don't need a close-to-real map"), built by voltage CLASS, top down (the owner's method: "connect
/// up the 400 kV buses first: in the UK that's the spine. Then the 275 kV connects from it, sharing these points, then
/// 132, then 66, then 33 ..."; classes, not exact voltages, so a 380/220/110 kV case is treated the same: see
/// <see cref="TubeBands"/>). Deterministic: the same case gives the same map, every time (stations in bus-id order,
/// fixed iteration counts, no random numbers, no clock, one thread, no trigonometry).
/// <list type="number">
/// <item>The trunk: the highest class's largest connected component, laid out alone: pivot MDS (Brandes and Pich; hop
/// distances from up to 40 pivots chosen max-min) or the case's x/y when asked, refined by a spring embedder whose last
/// phase pulls every link towards the nearest of the eight compass directions, then snapped to a grid.</item>
/// <item>Each lower class in turn, descending: a component with a transformer (or a line) to a placed station is
/// anchored: those buses become interchanges on the cell beside the station they share, on the side away from its
/// existing lines; the rest of the component grows outward from the anchors along compass directions, is relaxed with
/// the anchors and everything already placed held fixed (only the new stations move), and snapped to the nearest free
/// cells.</item>
/// <item>Islands (components of a class with no link to anything placed, and the top class's other components) are
/// laid out like the trunk and packed in a tidy block to the side, one block per class.</item>
/// <item>Routing (<see cref="Route"/>): every link straight at 0/45/90/135 degrees, or one 45-degree elbow, choosing
/// the elbow that crosses fewer stations.</item>
/// </list>
/// </summary>
internal static class TubeLayout
{
    /// <summary>Bumped when the method changes, so cached layouts of the old method are not reused.</summary>
    public const int Version = 3;

    /// <summary>Grid cells per unit of the spring layout (the desired link length).</summary>
    private const double CellsPerUnit = 2.6;

    /// <summary>The layout: grid cell per station, and the interchange group per station (each its own here).</summary>
    internal sealed record Result(int[] Gx, int[] Gy, int[] Group, double Milliseconds);

    /// <summary>One group per station (interchanges are drawn from the transformers themselves).</summary>
    public static int[] Singletons(int n) => Enumerable.Range(0, n).ToArray();

    // =================================================================================================================
    // Full layout, class by class
    // =================================================================================================================

    /// <param name="stop">#615: asked between the layout's stages and on every refinement iteration; when it answers true the
    /// layout has been superseded (another layout or another case) and Compute ends with <see cref="OperationCanceledException"/>.
    /// Null runs to completion. The answer never changes a layout that completes.</param>
    public static Result Compute(TubeGraph g, bool seedFromXy, Func<bool>? stop = null)
    {
        ArgumentNullException.ThrowIfNull(g);
        var sw = Stopwatch.StartNew();
        var st = new LevelState(g);
        int n = g.Count;
        if (n == 0) return new Result(st.Gx, st.Gy, Singletons(0), 0);
        int[] cls = g.Kv.Select(TubeBands.Of).ToArray();

        // Same-class neighbours (lines, and transformers within a class) and cross-class neighbours.
        var same = new SortedSet<int>[n];
        var cross = new SortedSet<int>[n];
        for (int i = 0; i < n; i++) { same[i] = new SortedSet<int>(); cross[i] = new SortedSet<int>(); }
        foreach (TubeLink l in g.Links)
        {
            SortedSet<int>[] into = cls[l.A] == cls[l.B] ? same : cross;
            into[l.A].Add(l.B);
            into[l.B].Add(l.A);
        }
        int[][] adj = same.Select(x => x.ToArray()).ToArray();
        st.Cross = cross.Select(x => x.ToArray()).ToArray();
        st.Adj = adj;
        var size = Enumerable.Repeat(1, n).ToArray();
        List<int>[] members = Enumerable.Range(0, n).Select(i => new List<int> { i }).ToArray();

        // Classes present, highest first (TubeBands lists the highest class first).
        int[] levels = cls.Distinct().OrderBy(c => c).ToArray();
        for (int li = 0; li < levels.Length; li++)
        {
            StopIfAsked(stop);
            int level = levels[li];
            var comps = new List<int[]>();
            var seen = new bool[n];
            for (int s = 0; s < n; s++)
            {
                if (cls[s] != level || seen[s]) continue;
                var list = new List<int> { s };
                seen[s] = true;
                for (int h = 0; h < list.Count; h++)
                    foreach (int v in adj[list[h]])
                        if (!seen[v]) { seen[v] = true; list.Add(v); }
                list.Sort();
                comps.Add(list.ToArray());
            }
            var islands = new List<int[]>();
            if (li == 0)
            {
                int trunk = 0;
                for (int c = 1; c < comps.Count; c++) if (comps[c].Length > comps[trunk].Length) trunk = c;
                int[] comp = comps[trunk];
                (double[] px, double[] py) = Place(g, comp, adj, members, seedFromXy);
                Refine(comp, adj, size, px, py, seeded: seedFromXy && g.HasXy, stop);
                (_, int[] cx, int[] cy, _, _) = Snap(comp, adj, size, px, py);
                for (int i = 0; i < comp.Length; i++) st.Put(comp[i], cx[i], cy[i]);
                for (int c = 0; c < comps.Count; c++) if (c != trunk) islands.Add(comps[c]);
            }
            else
            {
                foreach (int[] comp in comps)
                {
                    StopIfAsked(stop);
                    if (comp.Any(b => st.Cross[b].Any(v => st.Placed[v]))) Grow(st, comp);
                    else islands.Add(comp);
                }
            }
            if (islands.Count > 0) PackIslands(g, st, islands, adj, size, members, seedFromXy, stop);
        }
        return new Result(st.Gx, st.Gy, Singletons(n), sw.Elapsed.TotalMilliseconds);
    }

    private static void StopIfAsked(Func<bool>? stop)
    {
        if (stop is not null && stop()) throw new OperationCanceledException("the layout was superseded");
    }

    /// <summary>What is placed so far: cells, occupancy and the bounding box.</summary>
    private sealed class LevelState
    {
        public LevelState(TubeGraph g)
        {
            G = g;
            Gx = new int[g.Count];
            Gy = new int[g.Count];
            Placed = new bool[g.Count];
        }

        public TubeGraph G { get; }
        public int[] Gx { get; }
        public int[] Gy { get; }
        public bool[] Placed { get; }
        public int[][] Adj { get; set; } = Array.Empty<int[]>();
        public int[][] Cross { get; set; } = Array.Empty<int[]>();
        public HashSet<long> Used { get; } = new();
        public int MaxX { get; private set; } = int.MinValue;
        public int MinY { get; private set; } = int.MaxValue;
        public long SumX { get; private set; }
        public long SumY { get; private set; }
        public int Count { get; private set; }

        public void Put(int i, int x, int y)
        {
            Gx[i] = x; Gy[i] = y; Placed[i] = true;
            Used.Add(Key(x, y));
            MaxX = Math.Max(MaxX, x);
            MinY = Math.Min(MinY, y);
            SumX += x; SumY += y; Count++;
        }

        /// <summary>The nearest free cell to (x, y) in the spiral order (distance, then y, then x), shifted right if full.
        /// With <paramref name="spaced"/>, a cell qualifies only when its eight neighbours are free too, so grown
        /// stations keep a clear cell between them (a map, not a lattice of dots); without, any free cell.</summary>
        public (int X, int Y) NearestFree(double x, double y, bool spaced = false)
        {
            int bx = (int)Math.Round(x, MidpointRounding.AwayFromZero), by = (int)Math.Round(y, MidpointRounding.AwayFromZero);
            for (int shift = 0; ; shift += 97)
                foreach ((int ox, int oy) in Spiral)
                {
                    int cx = bx + ox + shift, cy = by + oy;
                    if (Used.Contains(Key(cx, cy))) continue;
                    if (spaced && !Clear(cx, cy)) continue;
                    return (cx, cy);
                }
        }

        private bool Clear(int x, int y)
        {
            for (int ox = -1; ox <= 1; ox++)
                for (int oy = -1; oy <= 1; oy++)
                    if (Used.Contains(Key(x + ox, y + oy))) return false;
            return true;
        }

        /// <summary>The side of station <paramref name="s"/> away from its placed neighbours (else from the map's middle).</summary>
        public (double X, double Y) Outward(int s)
        {
            double ox = 0, oy = 0;
            foreach (int[] list in new[] { Adj[s], Cross[s] })
                foreach (int t in list)
                {
                    if (!Placed[t] || t == s) continue;
                    double ex = Gx[s] - Gx[t], ey = Gy[s] - Gy[t], d = Math.Sqrt(ex * ex + ey * ey);
                    if (d > 0) { ox += ex / d; oy += ey / d; }
                }
            if (ox * ox + oy * oy < 1e-9 && Count > 0) { ox = Gx[s] - (double)SumX / Count; oy = Gy[s] - (double)SumY / Count; }
            if (ox * ox + oy * oy < 1e-9) return (1, 0);
            double m = Math.Sqrt(ox * ox + oy * oy);
            return (ox / m, oy / m);
        }
    }

    private static int NearestDirection(double x, double y)
    {
        int best = 0;
        double bestDot = double.NegativeInfinity;
        for (int q = 0; q < 8; q++)
        {
            double dot = x * Directions[q].X + y * Directions[q].Y;
            if (dot > bestDot) { bestDot = dot; best = q; }
        }
        return best;
    }

    private static readonly int[] SiblingTurn = { 0, 1, -1, 2, -2, 3, -3, 4 };

    private static (int X, int Y) Step(int dir) => (Math.Sign(Math.Round(Directions[dir].X * 2)), Math.Sign(Math.Round(Directions[dir].Y * 2)));

    /// <summary>
    /// A lower-class component with anchors: anchors beside the station they share, the rest grown outward from them,
    /// relaxed with everything placed held fixed, then snapped to free cells.
    /// </summary>
    private static void Grow(LevelState st, int[] comp)
    {
        TubeGraph g = st.G;
        int n = comp.Length;
        var local = new Dictionary<int, int>(n);
        for (int i = 0; i < n; i++) local[comp[i]] = i;
        var px = new double[n];
        var py = new double[n];
        var fixedNode = new bool[n];
        var dirX = new double[n];
        var dirY = new double[n];
        var queue = new List<int>();

        // 1. Anchors: beside their highest-kV placed partner, on its open side.
        for (int i = 0; i < n; i++)
        {
            int b = comp[i], partner = -1;
            foreach (int v in st.Cross[b])
                if (st.Placed[v] && (partner < 0 || g.Kv[v] > g.Kv[partner])) partner = v;
            if (partner < 0) continue;
            (double ox, double oy) = st.Outward(partner);
            int baseDir = NearestDirection(ox, oy);
            (int X, int Y) cell = (int.MinValue, 0);
            foreach (int turn in SiblingTurn)
            {
                (int sx, int sy) = Step(((baseDir + turn) % 8 + 8) % 8);
                int x = st.Gx[partner] + sx, y = st.Gy[partner] + sy;
                if (!st.Used.Contains(Key(x, y))) { cell = (x, y); break; }
            }
            if (cell.X == int.MinValue) cell = st.NearestFree(st.Gx[partner] + ox * 2, st.Gy[partner] + oy * 2);
            st.Put(b, cell.X, cell.Y);
            px[i] = cell.X; py[i] = cell.Y;
            fixedNode[i] = true;
            double ex = cell.X - st.Gx[partner], ey = cell.Y - st.Gy[partner], m = Math.Sqrt(ex * ex + ey * ey);
            dirX[i] = ex / m; dirY[i] = ey / m;
            queue.Add(i);
        }

        // 2. Grow outward (multi-source BFS from the anchors): each child one link length on from its parent, siblings
        //    fanned out over the compass directions, starting straight on.
        var visited = new bool[n];
        foreach (int i in queue) visited[i] = true;
        for (int h = 0; h < queue.Count; h++)
        {
            int u = queue[h], k = 0;
            int baseDir = NearestDirection(dirX[u], dirY[u]);
            foreach (int vb in st.Adj[comp[u]])
            {
                int v = local[vb];
                if (visited[v]) continue;
                visited[v] = true;
                (double X, double Y) d = Directions[((baseDir + SiblingTurn[k % 8]) % 8 + 8) % 8];
                double len = CellsPerUnit * (1 + k / 8);
                px[v] = px[u] + d.X * len; py[v] = py[u] + d.Y * len;
                dirX[v] = d.X; dirY[v] = d.Y;
                k++;
                queue.Add(v);
            }
        }

        // 3. Relax the new stations (springs, repulsion among them and from every placed cell, octilinear pull).
        var edges = new List<(int A, int B)>();
        for (int i = 0; i < n; i++) foreach (int vb in st.Adj[comp[i]]) if (local[vb] > i) edges.Add((i, local[vb]));
        RelaxAroundFixed(st, px, py, fixedNode, edges);

        // 4. Snap, in growth order.
        foreach (int i in queue)
        {
            if (fixedNode[i]) continue;
            (int x, int y) = st.NearestFree(px[i], py[i], spaced: true);
            st.Put(comp[i], x, y);
        }
    }

    private static void RelaxAroundFixed(LevelState st, double[] px, double[] py, bool[] fixedNode, List<(int A, int B)> edges)
    {
        int n = px.Length;
        const double R = 3.6, Obstacle = 2.2, L = CellsPerUnit;
        const int Iterations = 90;
        var dx = new double[n];
        var dy = new double[n];
        var head = new Dictionary<long, int>(n);
        var next = new int[n];
        for (int it = 0; it < Iterations; it++)
        {
            double t = 0.9 * (1.0 - (double)it / Iterations) + 0.05;
            Array.Clear(dx);
            Array.Clear(dy);
            head.Clear();
            for (int i = 0; i < n; i++)
            {
                long key = CellKey(px[i], py[i], R);
                next[i] = head.TryGetValue(key, out int hh) ? hh : -1;
                head[key] = i;
            }
            for (int i = 0; i < n; i++)
            {
                long cx = (long)Math.Floor(px[i] / R), cy = (long)Math.Floor(py[i] / R);
                for (long ox = -1; ox <= 1; ox++)
                    for (long oy = -1; oy <= 1; oy++)
                    {
                        if (!head.TryGetValue(((cx + ox) << 32) ^ ((cy + oy) & 0xFFFFFFFFL), out int j)) continue;
                        for (; j >= 0; j = next[j])
                        {
                            if (j <= i) continue;
                            double ex = px[j] - px[i], ey = py[j] - py[i], dd = ex * ex + ey * ey;
                            if (dd >= R * R) continue;
                            double dist = Math.Sqrt(dd);
                            if (dist < 1e-6) { (ex, ey) = Directions[(i * 3 + j * 5) % 8]; dist = 1; }
                            double f = 0.3 * (R - Math.Sqrt(dd)) / R / dist;
                            dx[i] -= ex * f; dy[i] -= ey * f;
                            dx[j] += ex * f; dy[j] += ey * f;
                        }
                    }
                if (fixedNode[i]) continue;
                // Placed stations (other classes, earlier components) push the new ones off their cells.
                int bx = (int)Math.Round(px[i], MidpointRounding.AwayFromZero), by = (int)Math.Round(py[i], MidpointRounding.AwayFromZero);
                for (int ox = -2; ox <= 2; ox++)
                    for (int oy = -2; oy <= 2; oy++)
                    {
                        if (!st.Used.Contains(Key(bx + ox, by + oy))) continue;
                        double ex = px[i] - (bx + ox), ey = py[i] - (by + oy), dd = ex * ex + ey * ey;
                        if (dd >= Obstacle * Obstacle) continue;
                        double dist = Math.Sqrt(dd);
                        if (dist < 1e-6) { (ex, ey) = Directions[(i * 5 + ox * 3 + oy + 64) % 8]; dist = 1; }
                        double f = 0.35 * (Obstacle - Math.Sqrt(dd)) / Obstacle / dist;
                        dx[i] += ex * f; dy[i] += ey * f;
                    }
            }
            double octi = it >= Iterations / 3 ? 0.3 : 0;
            foreach ((int a, int b) in edges)
            {
                double ex = px[b] - px[a], ey = py[b] - py[a], dist = Math.Sqrt(ex * ex + ey * ey);
                if (dist < 1e-9) continue;
                double f = 0.25 * (dist - L) / dist;
                dx[a] += ex * f; dy[a] += ey * f;
                dx[b] -= ex * f; dy[b] -= ey * f;
                if (octi > 0)
                {
                    int q = NearestDirection(ex / dist, ey / dist);
                    double tx = Directions[q].X * dist - ex, ty = Directions[q].Y * dist - ey;
                    dx[a] -= 0.5 * octi * tx; dy[a] -= 0.5 * octi * ty;
                    dx[b] += 0.5 * octi * tx; dy[b] += 0.5 * octi * ty;
                }
            }
            for (int i = 0; i < n; i++)
            {
                if (fixedNode[i]) continue;
                double m = Math.Sqrt(dx[i] * dx[i] + dy[i] * dy[i]);
                double s = m > t ? t / m : 1;
                px[i] += dx[i] * s;
                py[i] += dy[i] * s;
            }
        }
    }

    /// <summary>Islands: each laid out like the trunk, then packed in rows (largest first) in a block right of the map.</summary>
    private static void PackIslands(TubeGraph g, LevelState st, List<int[]> islands, int[][] adj, int[] size, List<int>[] members, bool seedFromXy, Func<bool>? stop)
    {
        var laid = new List<(int[] Comp, int[] Cx, int[] Cy, int W, int H)>();
        foreach (int[] comp in islands)
        {
            StopIfAsked(stop);
            (double[] px, double[] py) = Place(g, comp, adj, members, seedFromXy);
            Refine(comp, adj, size, px, py, seeded: seedFromXy && g.HasXy, stop);
            laid.Add(Snap(comp, adj, size, px, py));
        }
        var order = Enumerable.Range(0, laid.Count).OrderByDescending(i => laid[i].Comp.Length).ThenBy(i => i).ToList();
        double area = laid.Sum(p => (double)(p.W + 2) * (p.H + 2));
        int rowWidth = Math.Max(laid.Max(p => p.W), (int)Math.Ceiling(Math.Sqrt(area) * 1.3));
        int x0 = st.Count > 0 ? st.MaxX + 5 : 0, y0 = st.Count > 0 ? st.MinY : 0;
        int x = 0, y = 0, rowH = 0;
        foreach (int c in order)
        {
            (int[] comp, int[] cx, int[] cy, int w, int h) = laid[c];
            if (x > 0 && x + w > rowWidth) { x = 0; y += rowH + 2; rowH = 0; }
            for (int i = 0; i < comp.Length; i++) st.Put(comp[i], x0 + x + cx[i], y0 + y + cy[i]);
            x += w + 2;
            rowH = Math.Max(rowH, h);
        }
    }

    // =================================================================================================================
    // Initial placement: pivot MDS, or the case's x/y
    // =================================================================================================================

    private static (double[] X, double[] Y) Place(TubeGraph g, int[] comp, int[][] adj, List<int>[] members, bool seedFromXy)
    {
        int n = comp.Length;
        var px = new double[n];
        var py = new double[n];
        if (n == 1) return (px, py);
        if (seedFromXy && g.HasXy)
        {
            for (int i = 0; i < n; i++)
            {
                List<int> m = members[comp[i]];
                double sx = 0, sy = 0;
                foreach (int b in m) { sx += g.X[b]; sy += g.Y[b]; }
                px[i] = sx / m.Count;
                py[i] = -sy / m.Count;   // case y grows northwards; screen y grows down
            }
            return (px, py);
        }
        if (n == 2) { px[1] = 1; return (px, py); }

        // Local indices.
        var local = new Dictionary<int, int>(n);
        for (int i = 0; i < n; i++) local[comp[i]] = i;
        var ladj = new int[n][];
        for (int i = 0; i < n; i++) ladj[i] = adj[comp[i]].Select(v => local[v]).ToArray();

        int k = Math.Min(n, 40);
        var dist = new double[k][];
        var minD = new int[n];
        Array.Fill(minD, int.MaxValue);
        // The first pivot: the station with most neighbours (ties: lowest index), the hub of the component.
        int pivot = 0;
        for (int i = 1; i < n; i++) if (ladj[i].Length > ladj[pivot].Length) pivot = i;
        var queue = new int[n];
        var d = new int[n];
        for (int j = 0; j < k; j++)
        {
            Array.Fill(d, -1);
            d[pivot] = 0;
            int head = 0, tail = 0;
            queue[tail++] = pivot;
            while (head < tail)
            {
                int u = queue[head++];
                foreach (int v in ladj[u]) if (d[v] < 0) { d[v] = d[u] + 1; queue[tail++] = v; }
            }
            dist[j] = new double[n];
            for (int i = 0; i < n; i++)
            {
                dist[j][i] = (double)d[i] * d[i];
                if (d[i] < minD[i]) minD[i] = d[i];
            }
            int next = 0;
            for (int i = 1; i < n; i++) if (minD[i] > minD[next]) next = i;
            pivot = next;
        }

        // Double centring of the n x k squared-distance matrix: C = -1/2 (D2 - row means - column means + grand mean).
        var colMean = new double[k];
        var rowMean = new double[n];
        double grand = 0;
        for (int j = 0; j < k; j++)
        {
            double s = 0;
            for (int i = 0; i < n; i++) { s += dist[j][i]; rowMean[i] += dist[j][i]; }
            colMean[j] = s / n;
            grand += s;
        }
        grand /= (double)n * k;
        for (int i = 0; i < n; i++) rowMean[i] /= k;
        for (int j = 0; j < k; j++)
            for (int i = 0; i < n; i++)
                dist[j][i] = -0.5 * (dist[j][i] - rowMean[i] - colMean[j] + grand);

        // B = C^T C (k x k), then its two leading eigenvectors by power iteration (fixed start vectors, fixed count).
        var bm = new double[k][];
        for (int a = 0; a < k; a++)
        {
            bm[a] = new double[k];
            for (int b = 0; b <= a; b++)
            {
                double s = 0;
                for (int i = 0; i < n; i++) s += dist[a][i] * dist[b][i];
                bm[a][b] = s;
            }
        }
        for (int a = 0; a < k; a++) for (int b = a + 1; b < k; b++) bm[a][b] = bm[b][a];
        double[] v1 = PowerIterate(bm, null, 0, out double l1);
        double[] v2 = PowerIterate(bm, v1, 1, out double l2);
        double s1 = l1 > 0 ? Math.Sqrt(Math.Sqrt(l1)) : 1, s2 = l2 > 0 ? Math.Sqrt(Math.Sqrt(l2)) : 1;
        for (int i = 0; i < n; i++)
        {
            double x = 0, y = 0;
            for (int j = 0; j < k; j++) { x += dist[j][i] * v1[j]; y += dist[j][i] * v2[j]; }
            px[i] = x / s1;
            py[i] = y / s2;
        }
        return (px, py);
    }

    private static double[] PowerIterate(double[][] m, double[]? orth, int salt, out double lambda)
    {
        int k = m.Length;
        var v = new double[k];
        for (int i = 0; i < k; i++) v[i] = 1.0 + ((i * 7 + salt * 3) % 11) * 0.1;
        var w = new double[k];
        lambda = 0;
        for (int it = 0; it < 120; it++)
        {
            if (orth is not null)
            {
                double dot = 0;
                for (int i = 0; i < k; i++) dot += v[i] * orth[i];
                for (int i = 0; i < k; i++) v[i] -= dot * orth[i];
            }
            double norm = 0;
            for (int i = 0; i < k; i++)
            {
                double s = 0;
                for (int j = 0; j < k; j++) s += m[i][j] * v[j];
                w[i] = s;
                norm += s * s;
            }
            norm = Math.Sqrt(norm);
            if (norm < 1e-300) break;
            lambda = norm;
            for (int i = 0; i < k; i++) v[i] = w[i] / norm;
        }
        return v;
    }

    // =================================================================================================================
    // Refinement: springs, repulsion, then octilinear forces
    // =================================================================================================================

    private static readonly (double X, double Y)[] Directions = BuildDirections();

    private static (double, double)[] BuildDirections()
    {
        double h = Math.Sqrt(0.5);
        return new (double, double)[] { (1, 0), (h, h), (0, 1), (-h, h), (-1, 0), (-h, -h), (0, -1), (h, -h) };
    }

    private static void Refine(int[] comp, int[][] adj, int[] size, double[] px, double[] py, bool seeded, Func<bool>? stop)
    {
        int n = comp.Length;
        if (n < 2) return;
        var local = new Dictionary<int, int>(n);
        for (int i = 0; i < n; i++) local[comp[i]] = i;
        var edges = new List<(int A, int B, double L)>();
        for (int i = 0; i < n; i++)
            foreach (int v in adj[comp[i]])
                if (local[v] > i) edges.Add((i, local[v], 1.0 + 0.22 * (size[comp[i]] + size[v] - 2)));
        var halfWidth = new double[n];
        for (int i = 0; i < n; i++) halfWidth[i] = 0.5 * (size[comp[i]] - 1) / CellsPerUnit;

        // Scale so the mean link is one unit long; separate coincident stations deterministically.
        double mean = 0;
        foreach ((int a, int b, _) in edges) mean += Math.Sqrt(Sq(px[a] - px[b]) + Sq(py[a] - py[b]));
        mean = edges.Count > 0 ? mean / edges.Count : 1;
        if (mean < 1e-9) mean = 1;
        for (int i = 0; i < n; i++) { px[i] /= mean; py[i] /= mean; }

        const double R = 1.6;
        int iterations = n > 1500 ? 260 : 320;
        int octiFrom = iterations * 45 / 100;
        var dx = new double[n];
        var dy = new double[n];
        var head = new Dictionary<long, int>(n);
        var next = new int[n];
        for (int it = 0; it < iterations; it++)
        {
            StopIfAsked(stop);
            double t = (seeded ? 0.12 : 0.35) * (1.0 - (double)it / iterations) + 0.02;
            Array.Clear(dx);
            Array.Clear(dy);

            // Repulsion within R, on a spatial hash of R-sized cells.
            head.Clear();
            for (int i = 0; i < n; i++)
            {
                long key = CellKey(px[i], py[i], R);
                next[i] = head.TryGetValue(key, out int h) ? h : -1;
                head[key] = i;
            }
            for (int i = 0; i < n; i++)
            {
                long cx = (long)Math.Floor(px[i] / R), cy = (long)Math.Floor(py[i] / R);
                for (long ox = -1; ox <= 1; ox++)
                    for (long oy = -1; oy <= 1; oy++)
                    {
                        if (!head.TryGetValue(((cx + ox) << 32) ^ ((cy + oy) & 0xFFFFFFFFL), out int j)) continue;
                        for (; j >= 0; j = next[j])
                        {
                            if (j <= i) continue;
                            double ex = px[j] - px[i], ey = py[j] - py[i];
                            double reach = R + halfWidth[i] + halfWidth[j];
                            double dd = ex * ex + ey * ey;
                            if (dd >= reach * reach) continue;
                            double dist = Math.Sqrt(dd);
                            if (dist < 1e-6)
                            {
                                // Coincident (leaves of one parent in the MDS): a fixed direction from the pair's indices.
                                (ex, ey) = Directions[(i * 3 + j * 5) % 8];
                                dist = 1;
                            }
                            double f = 0.18 * (reach - Math.Sqrt(dd)) / reach / dist;
                            dx[i] -= ex * f; dy[i] -= ey * f;
                            dx[j] += ex * f; dy[j] += ey * f;
                        }
                    }
            }

            // Springs along links; octilinear pull in the last phase.
            double octi = it >= octiFrom ? 0.25 * (it - octiFrom) / (double)(iterations - octiFrom) + 0.05 : 0;
            foreach ((int a, int b, double len) in edges)
            {
                double ex = px[b] - px[a], ey = py[b] - py[a];
                double dist = Math.Sqrt(ex * ex + ey * ey);
                if (dist < 1e-9) continue;
                double f = 0.25 * (dist - len) / dist;
                dx[a] += ex * f; dy[a] += ey * f;
                dx[b] -= ex * f; dy[b] -= ey * f;
                if (octi > 0)
                {
                    double ux = ex / dist, uy = ey / dist;
                    int best = 0;
                    double bestDot = double.NegativeInfinity;
                    for (int q = 0; q < 8; q++)
                    {
                        double dot = ux * Directions[q].X + uy * Directions[q].Y;
                        if (dot > bestDot) { bestDot = dot; best = q; }
                    }
                    double tx = Directions[best].X * dist - ex, ty = Directions[best].Y * dist - ey;
                    dx[a] -= 0.5 * octi * tx; dy[a] -= 0.5 * octi * ty;
                    dx[b] += 0.5 * octi * tx; dy[b] += 0.5 * octi * ty;
                }
            }

            for (int i = 0; i < n; i++)
            {
                double m = Math.Sqrt(dx[i] * dx[i] + dy[i] * dy[i]);
                double s = m > t ? t / m : 1;
                px[i] += dx[i] * s;
                py[i] += dy[i] * s;
            }
        }
    }

    private static double Sq(double v) => v * v;

    private static long CellKey(double x, double y, double cell) =>
        ((long)Math.Floor(x / cell) << 32) ^ ((long)Math.Floor(y / cell) & 0xFFFFFFFFL);

    private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

    // =================================================================================================================
    // Snap to the grid
    // =================================================================================================================

    private static readonly (int X, int Y)[] Spiral = BuildSpiral(48);

    private static (int, int)[] BuildSpiral(int radius)
    {
        var list = new List<(int, int)>();
        for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++) list.Add((x, y));
        return list.OrderBy(p => p.Item1 * p.Item1 + p.Item2 * p.Item2).ThenBy(p => p.Item2).ThenBy(p => p.Item1).ToArray();
    }

    private static (int[] Comp, int[] Cx, int[] Cy, int W, int H) Snap(int[] comp, int[][] adj, int[] size, double[] px, double[] py)
    {
        int n = comp.Length;
        var cx = new int[n];
        var cy = new int[n];
        var used = new HashSet<long>();
        IEnumerable<int> order = Enumerable.Range(0, n).OrderByDescending(i => adj[comp[i]].Length).ThenByDescending(i => size[comp[i]]).ThenBy(i => i);
        foreach (int i in order)
        {
            int s = size[comp[i]];
            double tx = px[i] * CellsPerUnit - (s - 1) / 2.0, ty = py[i] * CellsPerUnit;
            int bx = (int)Math.Round(tx, MidpointRounding.AwayFromZero), by = (int)Math.Round(ty, MidpointRounding.AwayFromZero);
            bool done = false;
            for (int shift = 0; !done; shift += 97)
            {
                foreach ((int ox, int oy) in Spiral)
                {
                    int x = bx + ox + shift, y = by + oy;
                    bool free = true;
                    for (int c = -1; c <= s && free; c++)
                        if ((c >= 0 && c < s) ? used.Contains(Key(x + c, y)) : (s > 1 && used.Contains(Key(x + c, y)))) free = false;
                    if (!free) continue;
                    for (int c = 0; c < s; c++) used.Add(Key(x + c, y));
                    cx[i] = x;
                    cy[i] = y;
                    done = true;
                    break;
                }
            }
        }
        int minX = cx.Min(), minY = cy.Min(), maxX = int.MinValue, maxY = cy.Max();
        for (int i = 0; i < n; i++) maxX = Math.Max(maxX, cx[i] + size[comp[i]] - 1);
        for (int i = 0; i < n; i++) { cx[i] -= minX; cy[i] -= minY; }
        return (comp, cx, cy, maxX - minX + 1, maxY - minY + 1);
    }

    // =================================================================================================================
    // Incremental placement after an edit, and routing
    // =================================================================================================================

    /// <summary>
    /// After an edit: keep every station that was on the map where it was (by bus id), and put each new one on the free
    /// cell nearest its placed neighbours (or beside the map). Cheap, so it runs on every edit; RE-LAYOUT recomputes.
    /// Returns the number of stations placed afresh.
    /// </summary>
    public static int PlaceIncrementally(TubeGraph g, IReadOnlyDictionary<int, (int X, int Y)> previous, int[] gx, int[] gy)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(previous);
        int n = g.Count;
        var known = new bool[n];
        var used = new HashSet<long>();
        int maxX = 0, minY = 0;
        for (int i = 0; i < n; i++)
            if (previous.TryGetValue(g.Ids[i], out (int X, int Y) p) && used.Add(Key(p.X, p.Y)))
            {
                gx[i] = p.X; gy[i] = p.Y; known[i] = true;
                maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y);
            }
        var nbrs = new List<int>[n];
        for (int i = 0; i < n; i++) nbrs[i] = new List<int>();
        foreach (TubeLink l in g.Links) { nbrs[l.A].Add(l.B); nbrs[l.B].Add(l.A); }
        int fresh = 0;
        bool progress = true;
        while (progress)
        {
            progress = false;
            for (int i = 0; i < n; i++)
            {
                if (known[i]) continue;
                double sx = 0, sy = 0;
                int c = 0;
                foreach (int v in nbrs[i]) if (known[v]) { sx += gx[v]; sy += gy[v]; c++; }
                if (c == 0) continue;
                PlaceNear(i, sx / c + 1, sy / c + 1);
                progress = true;
            }
        }
        for (int i = 0; i < n; i++) if (!known[i]) PlaceNear(i, maxX + 3, minY);
        return fresh;

        void PlaceNear(int i, double x, double y)
        {
            int bx = (int)Math.Round(x, MidpointRounding.AwayFromZero), by = (int)Math.Round(y, MidpointRounding.AwayFromZero);
            for (int off = 0; ; off += 97)
                foreach ((int ox, int oy) in Spiral)
                    if (used.Add(Key(bx + ox + off, by + oy)))
                    {
                        gx[i] = bx + ox + off; gy[i] = by + oy; known[i] = true; fresh++;
                        return;
                    }
        }
    }

    /// <summary>
    /// The drawn path of every link, in grid cells: two points (a straight run at 0/45/90/135 degrees) or three (a
    /// straight run and a 45-degree run meeting at one elbow). Of the two elbows, the one whose path passes over fewer
    /// other stations wins; on a tie the diagonal is put at the end with fewer links, so a hub's lines leave it straight.
    /// </summary>
    public static (int X, int Y)[][] Route(TubeGraph g, int[] gx, int[] gy)
    {
        ArgumentNullException.ThrowIfNull(g);
        var at = new HashSet<long>();
        for (int i = 0; i < g.Count; i++) at.Add(Key(gx[i], gy[i]));
        var routes = new (int X, int Y)[g.Links.Count][];
        for (int e = 0; e < g.Links.Count; e++)
        {
            TubeLink l = g.Links[e];
            int ax = gx[l.A], ay = gy[l.A], bx = gx[l.B], by = gy[l.B];
            int ddx = bx - ax, ddy = by - ay, adx = Math.Abs(ddx), ady = Math.Abs(ddy);
            if (adx == 0 || ady == 0 || adx == ady) { routes[e] = new[] { (ax, ay), (bx, by) }; continue; }
            int d = Math.Min(adx, ady), sx = Math.Sign(ddx), sy = Math.Sign(ddy);
            (int, int) diagFirst = (ax + sx * d, ay + sy * d);    // diagonal leaves A
            (int, int) diagLast = (bx - sx * d, by - sy * d);     // diagonal arrives at B
            int c1 = Crossings(at, (ax, ay), diagFirst, (bx, by)), c2 = Crossings(at, (ax, ay), diagLast, (bx, by));
            bool first = c1 != c2 ? c1 < c2 : g.Degree[l.A] < g.Degree[l.B];
            routes[e] = new[] { (ax, ay), first ? diagFirst : diagLast, (bx, by) };
        }
        return routes;
    }

    private static int Crossings(HashSet<long> at, (int X, int Y) a, (int X, int Y) m, (int X, int Y) b)
    {
        int c = 0;
        foreach (var (p, q) in new[] { (a, m), (m, b) })
        {
            int sx = Math.Sign(q.X - p.X), sy = Math.Sign(q.Y - p.Y);
            int steps = Math.Max(Math.Abs(q.X - p.X), Math.Abs(q.Y - p.Y));
            for (int s = 1; s <= steps; s++)
            {
                int x = p.X + sx * s, y = p.Y + sy * s;
                if ((x, y) == b) break;
                if (at.Contains(Key(x, y))) c++;
            }
        }
        return c;
    }
}
