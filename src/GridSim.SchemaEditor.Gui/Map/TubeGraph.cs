using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GridSim.Core.IO.Json.CaseEditing;
using GridSim.Core.IO.Json.Lossless;

namespace GridSim.SchemaEditor.Gui.Map;

/// <summary>
/// The network as the tube map sees it, read from the open case's documents (v1 folder or v2 network alike, through
/// the collection roles): stations are buses, sorted by id; links are lines and transformers between two known buses.
/// Read on the UI thread (the session is not thread-safe); the arrays are then handed to the layout on a worker.
/// Nothing here is written anywhere: the map is a view of the case, never part of it.
/// </summary>
internal sealed class TubeGraph
{
    private TubeGraph(int count)
    {
        Ids = new int[count];
        Names = new string[count];
        Kv = new double[count];
        Types = new string[count];
        X = new double[count];
        Y = new double[count];
        Refs = new RecordRef[count];
        Generators = new int[count];
        Demands = new int[count];
        Degree = new int[count];
    }

    /// <summary>Bus ids, ascending (the station index order everywhere).</summary>
    public int[] Ids { get; }

    public string[] Names { get; }

    /// <summary>Base kV (0 when the record has none).</summary>
    public double[] Kv { get; }

    /// <summary>The bus type as written (pq, pv, slack), or "pq (absent)".</summary>
    public string[] Types { get; }

    /// <summary>Layout x / y from the case, NaN when absent (used only when the map is seeded from them).</summary>
    public double[] X { get; }

    public double[] Y { get; }

    public RecordRef[] Refs { get; }

    public int[] Generators { get; }

    public int[] Demands { get; }

    /// <summary>Distinct neighbours per station (lines and transformers).</summary>
    public int[] Degree { get; }

    /// <summary>Links between station indices, sorted (lower index, higher index, lines before transformers, name).</summary>
    public IReadOnlyList<TubeLink> Links { get; private set; } = Array.Empty<TubeLink>();

    /// <summary>Station index by the bus record's (document, pointer), for the selection in the other panes.</summary>
    public IReadOnlyDictionary<(int Doc, string Pointer), int> ByRecord { get; private set; } = new Dictionary<(int, string), int>();

    public int Count => Ids.Length;

    /// <summary>True when every bus has a layout x and y.</summary>
    public bool HasXy { get; private set; }

    /// <summary>A hash of what the layout depends on (bus ids and who joins whom, by lines or transformers), plus the
    /// seeding mode and the layout version. Names, kV and electrical values do not move a station.</summary>
    public string LayoutKey(bool seedFromXy)
    {
        var sb = new StringBuilder(Count * 8 + Links.Count * 12);
        sb.Append("tube-v").Append(TubeLayout.Version).Append(seedFromXy ? "|xy|" : "|topo|");
        foreach (int id in Ids) sb.Append(id.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append('|');
        foreach (TubeLink l in Links)
            sb.Append(Ids[l.A].ToString(CultureInfo.InvariantCulture)).Append(l.Transformer ? '=' : '-').Append(Ids[l.B].ToString(CultureInfo.InvariantCulture)).Append(';');
        if (seedFromXy)
            for (int i = 0; i < Count; i++)
                sb.Append(X[i].ToString("R", CultureInfo.InvariantCulture)).Append(':').Append(Y[i].ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Read the case's buses, lines and transformers (and count generators and demands per bus).</summary>
    public static TubeGraph Build(CaseSession s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var buses = new SortedDictionary<int, (string Name, double Kv, string Type, double X, double Y, RecordRef Ref)>();
        foreach ((RecordRef r, JsonSourceNode n, StringComparer cmp) in Records(s, CaseRoles.Buses))
        {
            if (RecordRead.Int(n, "id", cmp) is not int id || buses.ContainsKey(id)) continue;
            buses[id] = (RecordRead.Str(n, "name", cmp) ?? "", RecordRead.Num(n, "baseKv", cmp) ?? 0,
                RecordRead.Str(n, "type", cmp) ?? "pq (absent)",
                RecordRead.Num(n, "x", cmp) ?? double.NaN, RecordRead.Num(n, "y", cmp) ?? double.NaN, r);
        }

        var g = new TubeGraph(buses.Count);
        var index = new Dictionary<int, int>(buses.Count);
        var byRecord = new Dictionary<(int, string), int>(buses.Count);
        int k = 0;
        bool xy = buses.Count > 0;
        foreach (KeyValuePair<int, (string Name, double Kv, string Type, double X, double Y, RecordRef Ref)> b in buses)
        {
            g.Ids[k] = b.Key;
            g.Names[k] = b.Value.Name;
            g.Kv[k] = b.Value.Kv;
            g.Types[k] = b.Value.Type;
            g.X[k] = b.Value.X;
            g.Y[k] = b.Value.Y;
            g.Refs[k] = b.Value.Ref;
            if (double.IsNaN(b.Value.X) || double.IsNaN(b.Value.Y)) xy = false;
            index[b.Key] = k;
            byRecord[(b.Value.Ref.Document, b.Value.Ref.Pointer)] = k;
            k++;
        }
        g.HasXy = xy;
        g.ByRecord = byRecord;

        var links = new List<TubeLink>();
        foreach (string role in new[] { CaseRoles.Lines, CaseRoles.Transformers })
            foreach ((RecordRef _, JsonSourceNode n, StringComparer cmp) in Records(s, role))
            {
                if (RecordRead.Int(n, "from", cmp) is not int f || RecordRead.Int(n, "to", cmp) is not int t) continue;
                if (!index.TryGetValue(f, out int a) || !index.TryGetValue(t, out int c) || a == c) continue;
                links.Add(new TubeLink(Math.Min(a, c), Math.Max(a, c), role == CaseRoles.Transformers, RecordRead.Str(n, "name", cmp) ?? ""));
            }
        links.Sort(static (p, q) =>
        {
            int d = p.A.CompareTo(q.A);
            if (d == 0) d = p.B.CompareTo(q.B);
            if (d == 0) d = p.Transformer.CompareTo(q.Transformer);
            return d != 0 ? d : string.CompareOrdinal(p.Name, q.Name);
        });
        g.Links = links;

        var seen = new HashSet<long>();
        foreach (TubeLink l in links)
            if (seen.Add(((long)l.A << 32) | (uint)l.B)) { g.Degree[l.A]++; g.Degree[l.B]++; }

        foreach ((string role, int[] counts) in new[] { (CaseRoles.Generators, g.Generators), (CaseRoles.Demands, g.Demands) })
            foreach ((RecordRef _, JsonSourceNode n, StringComparer cmp) in Records(s, role))
                if (RecordRead.Int(n, "bus", cmp) is int bus && index.TryGetValue(bus, out int i)) counts[i]++;
        return g;
    }

    private static IEnumerable<(RecordRef Ref, JsonSourceNode Node, StringComparer Cmp)> Records(CaseSession s, string role)
    {
        foreach (RecordCollection c in s.CollectionsOf(role))
        {
            CaseDocument d = s.Documents[c.Document];
            if (s.ArrayOf(c) is not JsonSourceNode root) continue;
            for (int i = 0; i < root.Elements.Count; i++)
            {
                JsonSourceNode rec = root.Elements[i];
                if (rec.Kind == JsonSourceKind.Object) yield return (new RecordRef(d.Id, c.ArrayPointer, i), rec, d.KeyComparer);
            }
        }
    }
}

/// <summary>A line or transformer between stations <see cref="A"/> &lt; <see cref="B"/>.</summary>
internal readonly record struct TubeLink(int A, int B, bool Transformer, string Name);
