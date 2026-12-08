using System.Globalization;

namespace GridSim.SchemaEditor.Gui.Map;

/// <summary>
/// Laid-out maps, kept by <see cref="TubeGraph.LayoutKey"/> (a hash of the topology and the seeding mode): in memory for
/// this run, and as small text files (bus id, grid x, grid y per line) in the editor's own settings folder
/// (GridSim/schema-editor/tubemap, or under GRIDSIM_SCHEMA_EDITOR_HOME), so a case opens straight onto its map the next
/// time. Never inside the case and never sent anywhere. A missing, unreadable or mismatched file is just a miss.
/// </summary>
internal static class TubeLayoutCache
{
    private const string Magic = "gridsim-tubemap 1";
    private static readonly Dictionary<string, (int[] Ids, int[] Gx, int[] Gy)> Memory = new(StringComparer.Ordinal);

    /// <summary>#616: the in-memory layouts kept at once. The least recently used goes first; it is still on disk, so a case
    /// that comes back reads its map from the file instead of laying it out again.</summary>
    internal const int MemoryCapacity = 8;

    // Keys in use order, least recent first (the UI thread is the only caller).
    private static readonly LinkedList<string> Recency = new();

    private static void Remember(string key, (int[] Ids, int[] Gx, int[] Gy) entry)
    {
        Memory[key] = entry;
        Touch(key);
        while (Memory.Count > MemoryCapacity && Recency.First is { } oldest)
        {
            Memory.Remove(oldest.Value);
            Recency.RemoveFirst();
        }
    }

    private static void Touch(string key)
    {
        Recency.Remove(key);
        Recency.AddLast(key);
    }

    private static string Folder
    {
        get
        {
            string? home = Environment.GetEnvironmentVariable("GRIDSIM_SCHEMA_EDITOR_HOME");
            string dir = !string.IsNullOrWhiteSpace(home)
                ? home
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GridSim", "schema-editor");
            return Path.Combine(dir, "tubemap");
        }
    }

    /// <summary>The cached grid cells for <paramref name="g"/>, or false; <paramref name="where"/> is "memory" or "disk".</summary>
    public static bool TryGet(string key, TubeGraph g, out int[] gx, out int[] gy, out string where)
    {
        ArgumentNullException.ThrowIfNull(g);
        gx = new int[g.Count];
        gy = new int[g.Count];
        where = "";
        if (Memory.TryGetValue(key, out (int[] Ids, int[] Gx, int[] Gy) m) && m.Ids.AsSpan().SequenceEqual(g.Ids))
        {
            m.Gx.CopyTo(gx, 0);
            m.Gy.CopyTo(gy, 0);
            Touch(key);
            where = "memory";
            return true;
        }
        try
        {
            string file = Path.Combine(Folder, key + ".txt");
            if (!File.Exists(file)) return false;
            string[] lines = File.ReadAllLines(file);
            if (lines.Length != g.Count + 2 || lines[0] != Magic || lines[1] != key) return false;
            for (int i = 0; i < g.Count; i++)
            {
                string[] p = lines[i + 2].Split(' ');
                if (p.Length != 3 || int.Parse(p[0], CultureInfo.InvariantCulture) != g.Ids[i]) return false;
                gx[i] = int.Parse(p[1], CultureInfo.InvariantCulture);
                gy[i] = int.Parse(p[2], CultureInfo.InvariantCulture);
            }
            Remember(key, ((int[])g.Ids.Clone(), (int[])gx.Clone(), (int[])gy.Clone()));
            where = "disk";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Keep a full layout. A failure to write the file is ignored (the cache is a convenience).</summary>
    public static void Put(string key, TubeGraph g, int[] gx, int[] gy)
    {
        ArgumentNullException.ThrowIfNull(g);
        Remember(key, ((int[])g.Ids.Clone(), (int[])gx.Clone(), (int[])gy.Clone()));
        try
        {
            Directory.CreateDirectory(Folder);
            var lines = new List<string>(g.Count + 2) { Magic, key };
            for (int i = 0; i < g.Count; i++)
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{g.Ids[i]} {gx[i]} {gy[i]}"));
            string file = Path.Combine(Folder, key + ".txt");
            File.WriteAllLines(file + ".tmp", lines);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the map is on screen; only the next open lays it out again.
        }
    }

    /// <summary>Forget a layout (RE-LAYOUT), in memory and on disk.</summary>
    public static void Forget(string key)
    {
        Memory.Remove(key);
        Recency.Remove(key);
        try { File.Delete(Path.Combine(Folder, key + ".txt")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a stale file is only a cache */ }
    }
}
