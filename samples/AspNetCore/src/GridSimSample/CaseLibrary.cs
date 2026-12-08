using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using GridSim.Core;
using GridSim.Core.IO;
using GridSim.Core.Model;
using Microsoft.Extensions.Options;

namespace GridSimSample;

/// <summary>A loaded case: the immutable model, where it came from, and its identity hash.</summary>
/// <param name="Id">The id a request names the case by.</param>
/// <param name="Model">The model. <see cref="GridModel"/> is immutable, so one instance serves every request.</param>
/// <param name="CaseSha256">The case identity, computed exactly as <c>gridsim rpc</c> computes <c>case_sha256</c>.</param>
/// <param name="Bundled">True for a network that ships with GridSim (not counted against a licence bus limit).</param>
/// <param name="Source">For an upload, the file as received (its bytes and extension); null for a built-in case.</param>
public sealed record LoadedCase(string Id, GridModel Model, string CaseSha256, bool Bundled, UploadedFile? Source = null);

/// <summary>An uploaded case file as received.</summary>
public sealed record UploadedFile(string Extension, byte[] Bytes);

/// <summary>
/// The cases this host serves. The built-in IEEE and CIGRE cases are parsed once, on first use, and shared by every
/// request; uploaded cases are kept by content hash, up to <see cref="GridSimOptions.MaxCachedUploads"/>.
/// Registered as a singleton: everything it holds is immutable.
/// </summary>
public sealed class CaseLibrary(IOptions<GridSimOptions> options)
{
    private static readonly Dictionary<string, Func<GridModel>> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["case9"] = IeeeCases.Case9,
        ["case14"] = IeeeCases.Case14,
        ["case30"] = IeeeCases.Case30,
        ["case57"] = IeeeCases.Case57,
        ["case118"] = IeeeCases.Case118,
        ["case300"] = IeeeCases.Case300,
    };

    private readonly ConcurrentDictionary<string, Lazy<LoadedCase>> _builtIn = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LoadedCase> _uploads = new(StringComparer.Ordinal);

    /// <summary>The ids of the built-in cases.</summary>
    public static IReadOnlyCollection<string> BuiltInIds => BuiltIn.Keys;

    /// <summary>The case named <paramref name="id"/> for <paramref name="tenant"/>: a built-in name, or the id of an upload
    /// that tenant made; null when unknown. One tenant never sees another tenant's uploads.</summary>
    public LoadedCase? Find(string tenant, string id)
    {
        if (BuiltIn.TryGetValue(id, out Func<GridModel>? factory))
            return _builtIn.GetOrAdd(id, key => new Lazy<LoadedCase>(
                () => new LoadedCase(key.ToLowerInvariant(), factory(), BuiltInHash(key.ToLowerInvariant()), Bundled: true),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return _uploads.TryGetValue(UploadKey(tenant, id), out LoadedCase? upload) ? upload : null;
    }

    /// <summary>Keep an uploaded case for <paramref name="tenant"/>. Its id is its content hash, so the same file uploaded
    /// twice is one case. When the cache is full an older upload is dropped (a client then uploads it again).</summary>
    public LoadedCase AddUpload(string tenant, GridModel model, string caseSha256, UploadedFile source)
    {
        string key = UploadKey(tenant, caseSha256);
        if (_uploads.Count >= options.Value.MaxCachedUploads && !_uploads.ContainsKey(key))
            foreach (string old in _uploads.Keys.Take(_uploads.Count - options.Value.MaxCachedUploads + 1))
                _uploads.TryRemove(old, out _);
        return _uploads.GetOrAdd(key, _ => new LoadedCase(caseSha256, model, caseSha256, Bundled: false, source));
    }

    private static string UploadKey(string tenant, string id) => tenant + "/" + id;

    /// <summary>The identity of a built-in case: the name and the build that defines it (the rule of <c>gridsim rpc</c>).</summary>
    public static string BuiltInHash(string name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("built-in:" + name + ":" + BuildInfo.InformationalVersion)));
}
