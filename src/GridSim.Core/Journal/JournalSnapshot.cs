using System.Security.Cryptography;
using GridSim.Core.Security;

namespace GridSim.Core.Journal;

/// <summary>
/// The journal's optional snapshot store: input files kept by content, <c>&lt;journal folder&gt;/objects/ab/cdef...</c>
/// (the SHA-256 of the bytes, split after two characters). An object is written once (create-new), then made read-only;
/// an object already present is not written again. Files over <see cref="MaxBytes"/> are not kept. Outputs are never
/// kept. Nothing is ever deleted automatically.
/// </summary>
public static class JournalSnapshot
{
    /// <summary>The largest file the store keeps (256 MiB).</summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>The store folder of a journal.</summary>
    public static string ObjectsDir(string journalPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(journalPath))!, "objects");

    /// <summary>The object path for a SHA-256 (lower-case hex).</summary>
    public static string ObjectPath(string objectsDir, string sha256) => Path.Combine(objectsDir, sha256[..2], sha256[2..]);

    /// <summary>
    /// Keep <paramref name="bytes"/> (whose SHA-256 is <paramref name="sha256"/>) in the store. Returns null when it is
    /// kept (or already was), else why not (recorded as the entry's <c>snapshotSkipped</c>): "size" when it is over the
    /// limit; "damaged" when a damaged object of that hash is in the store and cannot be removed; "busy" when another
    /// program held the file (a sharing or lock violation) through every retry of the move; "write-failed" when the move
    /// failed for any other reason (a full disk, a read-only volume, a path that is too long).
    /// </summary>
    public static string? Put(string objectsDir, string sha256, byte[] bytes)
    {
        // #782: the hash names the object's path (its first two characters a folder, the rest the file), so only a
        // SHA-256 in hex is taken, as Get takes; text such as "ab..\..\outside" used to compose a path outside the store.
        ArgumentNullException.ThrowIfNull(sha256);
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            throw new ArgumentException("A snapshot object is named by a SHA-256 in hexadecimal (64 characters).", nameof(sha256));
        if (bytes.LongLength > MaxBytes) return "size";
        string path = ObjectPath(objectsDir, sha256);
        // SEC-06: an object that is there is kept only when it still has its own hash; one cut short by a crash or a full
        // disk (it used to be skipped for ever, and every Get then reported it damaged) is replaced.
        if (File.Exists(path))
        {
            bool? intact = Intact(path, sha256, bytes.LongLength, out Exception? unreadable);
            if (intact == true) return null;
            // #1318: an object there that cannot be read is unverified, so it is not claimed as kept (it used to be): a
            // sharing or lock violation is "busy", anything else "damaged". It is left as it is.
            if (intact is null) return unreadable is not null && IsSharingOrLock(unreadable) ? "busy" : "damaged";
            try
            {
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
            // R3-05: a damaged object that cannot be removed is reported, not claimed as kept.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "damaged"; }
        }
        // #101 corerest-005: a store folder that cannot be made (a read-only volume) is "write-failed", not an exception.
        try
        {
            JournalFile.CreateUserOnlyDirectory(objectsDir);
            JournalFile.CreateUserOnlyDirectory(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "write-failed"; }
        // SEC-06: written to a temporary sibling, flushed to disk, then moved into place, so the final name only ever holds
        // a whole object.
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(temp, o))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.SetAttributes(temp, File.GetAttributes(temp) | FileAttributes.ReadOnly);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead);
            // R3-05: on Windows a scanner or indexer often opens a file just closed; the move is retried briefly, and a move
            // that still cannot be made is reported ("busy") instead of escaping. R4-05: only a sharing or lock violation
            // is retried; any other failure is reported at once as "write-failed" (it was retried and called "busy").
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temp, path, overwrite: false); break; }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && !File.Exists(path))
                {
                    if (!IsSharingOrLock(ex)) return "write-failed";
                    if (attempt >= 4) return "busy";
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(path))
        {
            // Another writer kept the same bytes first: the object is content-addressed, so it is the same object.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // #101 corerest-005: writing the temporary object failed (a full disk, a read-only volume): reported as the
            // doc says, instead of escaping from Put.
            return "write-failed";
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.SetAttributes(temp, FileAttributes.Normal); File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    /// <summary>R4-05: a sharing violation (32) or a lock violation (33) in the low word of the HResult, or on Windows an
    /// access refusal (which a scanner holding the file also gives); the failures a short retry can outlast.</summary>
    internal static bool IsSharingOrLock(Exception ex) => ex switch
    {
        UnauthorizedAccessException => OperatingSystem.IsWindows(),
        IOException io => (io.HResult & 0xFFFF) is 32 or 33,
        _ => false,
    };

    /// <summary>SEC-06: true when the object at <paramref name="path"/> has the expected length and its own hash. A Put of an
    /// object that is there re-hashes it (time in its size, where it used to be a file-exists check). #1318: null when the
    /// object cannot be read (<paramref name="unreadable"/> says why); it used to count as intact.</summary>
    private static bool? Intact(string path, string sha256, long length, out Exception? unreadable)
    {
        unreadable = null;
        try
        {
            if (new FileInfo(path).Length != length) return false;
            using FileStream fs = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(fs)) == sha256;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable = ex; return null; }   // unreadable now: left as it is
    }

    /// <summary>
    /// The bytes of the object <paramref name="sha256"/>, or null with <paramref name="why"/> when it is missing, lies
    /// outside the store (a link or junction on the way) or no longer has its own hash.
    /// </summary>
    public static byte[]? Get(string objectsDir, string sha256, out string? why)
    {
        why = null;
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) { why = "not a SHA-256"; return null; }
        string path = ObjectPath(objectsDir, sha256);
        string full = Path.GetFullPath(path);
        string? refusal = PathConfinement.Refusal(path, full, objectsDir);
        if (refusal is not null) { why = "snapshot object refused: " + refusal; return null; }
        if (!File.Exists(full)) { why = "no snapshot object"; return null; }
        // #937: the store never keeps an object over MaxBytes, so a larger file is damaged; refused before it is read
        // (it used to be read whole first, however large). The read itself is capped too, for a file that grows meanwhile.
        // #1319: an object that is there but cannot be read (permissions, another program holding it) is reported like the
        // other refusals; the exception used to escape and end the whole replay batch.
        byte[]? bytes;
        try { bytes = ReadCapped(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            why = "snapshot object unreadable: " + ex.Message;
            return null;
        }
        if (bytes is null) { why = "snapshot object damaged (larger than the store keeps)"; return null; }
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha256) { why = "snapshot object damaged (its hash differs)"; return null; }
        return bytes;
    }

    /// <summary>#937: the whole file, or null when it holds more than <see cref="MaxBytes"/>.</summary>
    private static byte[]? ReadCapped(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > MaxBytes) return null;
        var buffer = new byte[fs.Length];
        int total = 0, n;
        while (total < buffer.Length && (n = fs.Read(buffer, total, buffer.Length - total)) > 0) total += n;
        if (total < buffer.Length) Array.Resize(ref buffer, total);       // shrank meanwhile: the hash check decides
        else if (fs.ReadByte() >= 0) return null;                         // grew meanwhile: over what was measured
        return buffer;
    }
}
