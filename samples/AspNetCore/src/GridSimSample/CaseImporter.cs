using System.Security.Cryptography;
using System.Text;
using GridSim.Core.IO.Cim;
using GridSim.Core.IO.Cim.Zip;
using GridSim.Core.IO.Matpower;
using GridSim.Core.IO.Psse;
using GridSim.Core.Model;
using Microsoft.Extensions.Options;

namespace GridSimSample;

/// <summary>An upload is larger than <see cref="GridSimOptions.MaxUploadBytes"/>. Answered 413.</summary>
public sealed class UploadTooLargeException(long limit)
    : Exception($"The case file is larger than {limit} bytes (GridSim:MaxUploadBytes).");

/// <summary>
/// Reads an uploaded case into a <see cref="GridModel"/>: MATPOWER (<c>.m</c>), PSS/E RAW (<c>.raw</c>) or a CGMES
/// archive (<c>.zip</c>). The bytes are read into memory under a size limit and parsed from memory: no upload is written
/// to disk, so no client-chosen name ever becomes a path. Each parse runs under a deadline. GridSim's readers check what
/// they read (a MATPOWER case with no reference bus, a zip entry that climbs out of its folder, a document with a DTD) and
/// throw <see cref="InvalidDataException"/> naming the problem; the model is then checked once more with
/// <see cref="GridModel.Validate"/>.
/// </summary>
public sealed class CaseImporter(IOptions<GridSimOptions> options, CaseLibrary library)
{
    /// <summary>The file types accepted, by extension.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".m", ".raw", ".zip"];

    /// <summary>Read, parse, validate and keep an uploaded case.</summary>
    public async Task<LoadedCase> ImportAsync(string tenant, IFormFile file, CancellationToken cancellation)
    {
        long limit = options.Value.MaxUploadBytes;
        if (file.Length > limit) throw new UploadTooLargeException(limit);
        string extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!Extensions.Contains(extension))
            throw new InvalidDataException($"Unsupported case file type '{extension}'; send one of: {string.Join(", ", Extensions)}.");

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await file.CopyToAsync(buffer, cancellation).ConfigureAwait(false);
            if (buffer.Length > limit) throw new UploadTooLargeException(limit);
            bytes = buffer.ToArray();
        }

        // The identity of a file case: the SHA-256 of its bytes (the rule gridsim rpc uses for case_sha256).
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (library.Find(tenant, sha) is { } known) return known;

        // The readers are synchronous and do not take a token, so the deadline bounds the wait; a parse that outlives it
        // finishes on its pool thread and is dropped.
        string name = "upload-" + sha[..12];
        GridModel model = await Task.Run(() => Parse(extension, bytes, name), cancellation)
            .WaitAsync(options.Value.ParseTimeout, cancellation).ConfigureAwait(false);

        IReadOnlyList<GridDiagnostic> errors = model.Validate().Where(d => d.Severity == ValidationSeverity.Error).ToArray();
        if (errors.Count > 0)
            throw new InvalidDataException("The case is not valid: " + string.Join(" ", errors.Select(d => d.Message)));
        return library.AddUpload(tenant, model, sha, new UploadedFile(extension, bytes));
    }

    /// <summary>Parse the bytes of one file type.</summary>
    public static GridModel Parse(string extension, byte[] bytes, string name) => extension switch
    {
        ".m" => MatpowerParser.Parse(Encoding.UTF8.GetString(bytes), name),
        ".raw" => PsseRawParser.Parse(Encoding.UTF8.GetString(bytes), name),
        ".zip" => ParseCgmes(bytes, name),
        _ => throw new InvalidDataException($"Unsupported case file type '{extension}'."),
    };

    private static GridModel ParseCgmes(byte[] bytes, string name)
    {
        using var zip = new MemoryStream(bytes, writable: false);
        CgmesArchive archive = CgmesArchiveReader.Read(zip);
        CimNetwork network = CimImporter.Parse(archive.Entries.Select(e => e.Text));
        return CimGridModelBridge.ToGridModel(network, name: name);
    }
}
