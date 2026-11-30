namespace GridSim.SchemaEditor.Gui.Engine;

/// <summary>
/// The recent-cases list (File, Recent): up to ten paths, newest first, one per line in a plain text file. It lives in
/// the user's application-data folder (GridSim/schema-editor/recent.txt), or under GRIDSIM_SCHEMA_EDITOR_HOME when that
/// is set. It is local state only: nothing is sent anywhere. A missing or unreadable file is an empty list.
/// </summary>
internal static class RecentCases
{
    private const int Max = 10;

    private static string FilePath
    {
        get
        {
            string? home = Environment.GetEnvironmentVariable("GRIDSIM_SCHEMA_EDITOR_HOME");
            string dir = !string.IsNullOrWhiteSpace(home)
                ? home
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GridSim", "schema-editor");
            return Path.Combine(dir, "recent.txt");
        }
    }

    /// <summary>The list, newest first; paths that no longer exist are left out.</summary>
    public static IReadOnlyList<string> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? File.ReadAllLines(FilePath).Where(p => p.Length > 0 && (File.Exists(p) || Directory.Exists(p))).Distinct(StringComparer.OrdinalIgnoreCase).Take(Max).ToList()
                : Array.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Put a path at the top. A failure to write is ignored (the list is a convenience, never a reason to fail an open).</summary>
    public static void Add(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            var list = new List<string> { full };
            list.AddRange(Load().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)));
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, list.Take(Max));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the case is open; only the recent list is not updated.
        }
    }
}
