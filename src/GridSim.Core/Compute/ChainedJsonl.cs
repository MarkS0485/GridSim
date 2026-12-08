using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace GridSim.Core.Compute;

/// <summary>The outcome of verifying a chained JSON-lines file.</summary>
/// <param name="Valid">True when every line is canonical, carries <c>seq</c> 1, 2, 3 ... and links to the one before.</param>
/// <param name="Count">The lines read (all of them when valid; up to the first fault otherwise).</param>
/// <param name="HeadHash">The SHA-256 of the last valid line, or the genesis digest when there are none.</param>
/// <param name="Problem">Why it is not valid, naming the line; null when valid.</param>
public sealed record ChainVerification(bool Valid, int Count, string HeadHash, string? Problem);

/// <summary>
/// One hash-chained JSON-lines format for compute and integrity records (design decision 11, technical ch. 50 and 51).
/// Each line is a <see cref="CanonicalJson"/> object ended by one LF, with <c>seq</c> (1, 2, 3 ...) and <c>prev</c>: the
/// lower-case hex SHA-256 of the previous line's bytes (without its LF), or of the genesis bytes the caller names for
/// the first line (for the integrity journal, the manifest file). Editing, removing, reordering or inserting a line
/// breaks the chain at that line. A truncated tail is found by comparing <see cref="ChainVerification.HeadHash"/> with a
/// closing digest kept elsewhere. The audit log and the model passport keep their own published formats; new records
/// use this one.
/// </summary>
public static class ChainedJsonl
{
    /// <summary>The SHA-256, lower-case hex, of <paramref name="bytes"/>.</summary>
    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Append <paramref name="body"/> as the next line, adding <c>seq</c> and <c>prev</c>, and flush it to disk.
    /// Returns the new line's hash (the next line's <c>prev</c>).</summary>
    /// <exception cref="ArgumentException">The body already has <c>seq</c> or <c>prev</c>, or holds a non-integer number.</exception>
    public static string Append(string path, JsonObject body, int seq, string prev)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.ContainsKey("seq") || body.ContainsKey("prev")) throw new ArgumentException("seq and prev are added by the chain.", nameof(body));
        if (seq < 1) throw new ArgumentOutOfRangeException(nameof(seq));
        var line = (JsonObject)body.DeepClone();
        line["seq"] = seq;
        line["prev"] = prev;
        byte[] bytes = CanonicalJson.Encode(line);
        using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            fs.Write(bytes);
            fs.WriteByte((byte)'\n');
            fs.Flush(true);
        }
        return Hash(bytes);
    }

    /// <summary>Verify every line of <paramref name="path"/> against the chain, starting from <paramref name="genesis"/>.</summary>
    public static ChainVerification Verify(string path, string genesis) => Verify(File.ReadAllBytes(path), genesis);

    /// <summary>Verify the bytes of a chained file (as received, for example), starting from <paramref name="genesis"/>.</summary>
    public static ChainVerification Verify(byte[] all, string genesis)
    {
        string head = genesis;
        int count = 0, start = 0;
        while (start < all.Length)
        {
            int nl = Array.IndexOf(all, (byte)'\n', start);
            if (nl < 0) return new ChainVerification(false, count, head, $"line {count + 1} has no line end (a torn write)");
            ReadOnlySpan<byte> line = all.AsSpan(start, nl - start);
            JsonObject? o;
            try { o = JsonNode.Parse(line.ToArray()) as JsonObject; }
            catch (System.Text.Json.JsonException) { o = null; }
            if (o is null) return new ChainVerification(false, count, head, $"line {count + 1} is not a JSON object");
            byte[] canonical;
            try { canonical = CanonicalJson.Encode(o); }
            catch (ArgumentException) { return new ChainVerification(false, count, head, $"line {count + 1} is not in canonical form"); }
            if (!line.SequenceEqual(canonical)) return new ChainVerification(false, count, head, $"line {count + 1} is not in canonical form");
            if (o["seq"]?.GetValue<long>() != count + 1) return new ChainVerification(false, count, head, $"line {count + 1} carries seq {o["seq"]}");
            if (o["prev"]?.GetValue<string>() != head) return new ChainVerification(false, count, head, $"line {count + 1} does not link to the line before it");
            head = Hash(line);
            count++;
            start = nl + 1;
        }
        return new ChainVerification(true, count, head, null);
    }

    /// <summary>The lines of chained bytes as objects, in order (no verification; call <see cref="Verify(byte[], string)"/> first).</summary>
    public static List<JsonObject> ReadBytes(byte[] all) =>
        new UTF8Encoding(false).GetString(all).Split('\n').Where(l => l.Length > 0).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();

    /// <summary>The lines of a chained file as objects, in order (no verification; call <see cref="Verify(string, string)"/> first).</summary>
    public static List<JsonObject> Read(string path) =>
        File.ReadAllLines(path, new UTF8Encoding(false)).Where(l => l.Length > 0).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();
}
