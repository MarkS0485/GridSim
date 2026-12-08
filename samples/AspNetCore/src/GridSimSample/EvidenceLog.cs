using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GridSimSample;

/// <summary>One entry of the evidence log: the evidence of one answered request, chained to the entry before it.</summary>
/// <param name="Sequence">1 for the first entry, then one more per entry.</param>
/// <param name="Tenant">The tenant that asked.</param>
/// <param name="Evidence">The evidence block the answer carried.</param>
/// <param name="PreviousHash">The hash of the entry before (64 zeros for the first).</param>
/// <param name="Hash">SHA-256 of this entry's JSON with <c>Hash</c> empty: changing, removing or reordering an entry
/// breaks the chain from there on.</param>
public sealed record EvidenceEntry(long Sequence, string Tenant, EvidenceBlock Evidence, string PreviousHash, string Hash);

/// <summary>
/// An append-only, hash-chained log of every answered study, the shape the GridSim MCP study record uses. It holds no
/// clock time, so the same requests on the same build give the same chain. In memory here; a production host writes the
/// same entries to its own store. Singleton.
/// </summary>
public sealed class EvidenceLog
{
    private readonly Lock _gate = new();
    private readonly List<EvidenceEntry> _entries = [];

    /// <summary>Append the evidence of one answer and return its entry.</summary>
    public EvidenceEntry Append(string tenant, EvidenceBlock evidence)
    {
        lock (_gate)
        {
            string previous = _entries.Count == 0 ? new string('0', 64) : _entries[^1].Hash;
            var draft = new EvidenceEntry(_entries.Count + 1, tenant, evidence, previous, "");
            EvidenceEntry entry = draft with { Hash = HashOf(draft) };
            _entries.Add(entry);
            return entry;
        }
    }

    /// <summary>The entries of one tenant, in order.</summary>
    public IReadOnlyList<EvidenceEntry> For(string tenant)
    {
        lock (_gate) return _entries.Where(e => e.Tenant == tenant).ToArray();
    }

    /// <summary>True when every entry's hash is right and each points at the one before.</summary>
    public bool VerifyChain()
    {
        lock (_gate)
        {
            string previous = new('0', 64);
            foreach (EvidenceEntry e in _entries)
            {
                if (e.PreviousHash != previous || e.Hash != HashOf(e with { Hash = "" })) return false;
                previous = e.Hash;
            }
            return true;
        }
    }

    private static string HashOf(EvidenceEntry withoutHash) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(withoutHash, GridSimJson.Options))));
}
