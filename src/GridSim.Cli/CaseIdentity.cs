using System.Security.Cryptography;
using System.Text.Json;
using GridSim.Core.Security;

namespace GridSim.Cli;

/// <summary>
/// CLI-08: the consumed-file manifest of a native case, shared by every study verb that binds a case by SHA-256
/// (transmission-security, transfer-capability and motor-start through it, corrective-sequence, restoration-study,
/// planning-study). It used to be copied four times, so a file added to the loader's read list could be added to one copy
/// and not the others. One list now: eleven v1 directory files, or a v2 manifest with its <c>network</c>, <c>assets</c>,
/// <c>imports</c> and the schema files, in load order. Each verb still builds its own record, so the serialised output is
/// byte-identical to the copies this replaced.
/// </summary>
internal static class CaseIdentity
{
    /// <summary>The v1 directory files a case folder may hold, in load order.</summary>
    internal static readonly string[] V1Names =
    [
        "system.json", "buses.json", "generation.json", "demand.json", "transmission.json", "transformer.json",
        "onloadtapchanger.json", "asset-classes.json", "asset-bindings.json", "protections.json", "boundaries.json",
    ];

    /// <summary>The path comparison for "inside its declared root": exact on Linux and the other case-sensitive systems,
    /// ignoring case on Windows (the loader's own rule, FilePathComparison).</summary>
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The consumed files of <paramref name="path"/> (a case folder, or a v2 manifest) with their SHA-256, each
    /// built with <paramref name="make"/>(label, sha256). <paramref name="requireJsonExtension"/> keeps the one verb
    /// difference: planning-study reads any non-folder path as a manifest, the others only a <c>.json</c> one.
    /// studies-002: every case file is a side file (R1-02): it is judged by <see cref="SideFile.Resolve"/> (no network or
    /// device path, no link to one) and read through <see cref="SideFile.ReadAllBytes"/> with the case-file limit, so an
    /// oversized file is refused before it is read into memory. The bundled schema files keep the size limit only. The
    /// hashes, and so every record, are unchanged for every file that is read.</summary>
    /// <summary>#202: a manifest list member, which must be a JSON array.</summary>
    internal static JsonElement ManifestArray(JsonElement list, string member, string manifestPath) =>
        list.ValueKind == JsonValueKind.Array ? list
            : throw new InvalidDataException($"{Path.GetFileName(manifestPath)}: '{member}' must be a list of file names.");

    /// <summary>#202: a manifest file name, which must be a non-empty JSON string.</summary>
    internal static string ManifestString(JsonElement item, string member, string manifestPath) =>
        item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s ? s
            : throw new InvalidDataException($"{Path.GetFileName(manifestPath)}: every '{member}' item must be a file name (a string); one is {item.ValueKind}.");

    internal static List<T> Inputs<T>(string path, string root, Func<string, string, T> make, bool requireJsonExtension = true)
    {
        var files = new List<T>();
        void Add(string label, string full, bool sideFile = true)
        {
            // A relative path is the working folder's, as File.ReadAllBytes read it.
            string read = sideFile ? SideFile.Resolve(full, ".", label) : full;
            files.Add(make(label, Hash(SideFile.ReadAllBytes(read, SideFile.CaseMaxBytes, label))));
        }
        if (Directory.Exists(path))
        {
            foreach (string name in V1Names)
                if (File.Exists(Path.Combine(path, name))) Add(name, Path.Combine(path, name));
            return files;
        }
        Add(Path.GetFileName(path), path);
        if (requireJsonExtension && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return files;
        using JsonDocument manifest = JsonDocument.Parse(GridSim.Core.IO.Utf8Json.WithoutBom(
            SideFile.ReadAllBytes(path, SideFile.CaseMaxBytes, Path.GetFileName(path))));
        string directory = Path.GetDirectoryName(path)!;
        // #202 cli-b-019: the manifest is user JSON read before the loader validates it; a member of the wrong shape (a
        // non-array list, a non-string item, an import with no string library) is an input error naming it, not an
        // InvalidOperationException / KeyNotFoundException from the JsonElement accessors (an internal error).
        if (manifest.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{Path.GetFileName(path)}: a case manifest is a JSON object.");
        foreach (string kind in new[] { "network", "assets" })
            if (manifest.RootElement.TryGetProperty(kind, out JsonElement list))
                foreach (JsonElement item in ManifestArray(list, kind, path).EnumerateArray())
                {
                    string name = ManifestString(item, kind, path);
                    Add(kind + "/" + name, Inside(directory, name));
                }
        if (manifest.RootElement.TryGetProperty("imports", out JsonElement imports))
            foreach (JsonElement item in ManifestArray(imports, "imports", path).EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("library", out JsonElement lib))
                    throw new InvalidDataException($"{Path.GetFileName(path)}: every 'imports' entry is an object naming its 'library'.");
                string library = ManifestString(lib, "imports[].library", path);
                Add("imports/" + library, Inside(Path.Combine(root, "data"), library));
            }
        string schemas = Gated.FindV2Schemas(root) ?? throw new InvalidDataException("v2 schemas unavailable.");
        foreach (string schema in Directory.GetFiles(schemas, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            Add("schemas/" + Path.GetRelativePath(schemas, schema).Replace('\\', '/'), schema, sideFile: false);
        return files;
    }

    /// <summary>The full path of <paramref name="relative"/>, a file a case manifest names, which must lie inside
    /// <paramref name="root"/>. studies-002: it is judged by <see cref="SideFile.Resolve"/> first (no network or device path,
    /// no link to one); either refusal is an <see cref="InvalidDataException"/>.</summary>
    internal static string Inside(string root, string relative)
    {
        string full = SideFile.Resolve(relative, root, "case manifest entry");
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, PathComparison))
            throw new InvalidDataException("Dependency is outside its declared root.");
        return full;
    }

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
