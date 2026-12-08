using System.Text.Json;
using System.Text.Json.Serialization;

namespace GridSim.Core.Integrity;

/// <summary>One workload's reference: the digest of its canonical output, the canonical output itself (so a divergence
/// can name the first differing value and its distance in ulps), and the SHA-256 of each input file it read.</summary>
public sealed record WorkloadReference(string Id, string Set, int Version, string Digest, string Document, List<string> InputDigests);

/// <summary>
/// A reference set, <c>gridsim-integrity-references/1</c> (technical ch. 51): the digests one build produced for every
/// workload on the host that made them, with that build, runtime and SIMD tier. A release build carries its references
/// inside it; <c>gridsim integrity references</c> makes a set on the machine it runs on (the release step, or an
/// operator's own baseline). A set is never regenerated to make a divergence go away.
/// </summary>
public sealed record IntegrityReferences(string Schema, string Build, string BuildStatus, int Dotnet, string SimdTier, string CreatedUtc,
    List<WorkloadReference> Workloads)
{
    /// <summary>The schema tag.</summary>
    public const string SchemaTag = "gridsim-integrity-references/1";

    /// <summary>The set's id: the lower-case hex SHA-256 over its build, runtime, tier and each workload's id and digest.</summary>
    public string Id => IntegrityWorkloads.Digest(System.Text.Encoding.UTF8.GetBytes(
        Build + "\n" + Dotnet.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + SimdTier + "\n" +
        string.Concat(Workloads.OrderBy(w => w.Id, StringComparer.Ordinal).Select(w => w.Id + "\t" + w.Digest + "\n"))));

    /// <summary>The reference for <paramref name="id"/>, or null.</summary>
    public WorkloadReference? For(string id) => Workloads.FirstOrDefault(w => w.Id == id);

    /// <summary>Write the set as indented JSON.</summary>
    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, IntegrityJsonContext.Default.IntegrityReferences);

    /// <summary>Read and check a set: its schema, and every workload's digest against its document.</summary>
    /// <exception cref="InvalidDataException">It is not a reference set, or a digest does not match its document.</exception>
    public static IntegrityReferences Parse(byte[] bytes)
    {
        IntegrityReferences? r;
        try { r = JsonSerializer.Deserialize(bytes, IntegrityJsonContext.Default.IntegrityReferences); }
        catch (JsonException ex) { throw new InvalidDataException("not a reference set: " + ex.Message); }
        if (r is null || r.Schema != SchemaTag || r.Workloads is null)
            throw new InvalidDataException($"not a reference set (schema {SchemaTag} expected).");
        foreach (WorkloadReference w in r.Workloads)
            if (IntegrityWorkloads.Digest(System.Text.Encoding.UTF8.GetBytes(w.Document ?? "")) != w.Digest)
                throw new InvalidDataException($"the reference for {w.Id} does not match its own document: the set is damaged.");
        return r;
    }

    /// <summary>The set this build carries, or null (a development build carries none).</summary>
    public static IntegrityReferences? Embedded()
    {
        using Stream? s = typeof(IntegrityReferences).Assembly.GetManifestResourceStream("GridSim.Core.integrity-references.json");
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return Parse(ms.ToArray());
    }
}

/// <summary>Source-generated JSON for reference sets (Core is trim- and AOT-analysed).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(IntegrityReferences))]
internal sealed partial class IntegrityJsonContext : JsonSerializerContext;
