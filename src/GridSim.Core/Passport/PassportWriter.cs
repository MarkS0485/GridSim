using GridSim.Core.Diagnostics;

namespace GridSim.Core.Passport;

/// <summary>
/// The single writer of a passport file, built as <see cref="AuditLogWriter"/> is: an exclusive lock on
/// <c>&lt;passport&gt;.lock</c> for the writer's life, the existing file verified (against an anchor when given) before
/// anything is appended, each entry flushed to disk before <see cref="Append"/> returns, and a writer whose write failed
/// part-way refusing every later append.
/// </summary>
public sealed class PassportWriter : IDisposable
{
    private readonly Lock _gate = new();
    private readonly FileStream _lockFile;
    private readonly FileStream _stream;
    private int _count;
    private string _head;
    private bool _faulted;
    private bool _disposed;

    private PassportWriter(string path, FileStream lockFile, FileStream stream, PassportVerification verified)
    {
        FilePath = path;
        _lockFile = lockFile;
        _stream = stream;
        _count = verified.VerifiedCount;
        _head = verified.HeadHash;
        Verified = verified;
    }

    /// <summary>The full path of the passport file.</summary>
    public string FilePath { get; }

    /// <summary>What the file held when it was opened.</summary>
    public PassportVerification Verified { get; }

    /// <summary>The hash of the last entry in the file.</summary>
    public string Head
    {
        get { lock (_gate) return _head; }
    }

    /// <summary>The number of entries in the file.</summary>
    public int Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>Open <paramref name="path"/> for appending (created empty when missing; its folder must exist).</summary>
    public static PassportWriter Open(string path, AuditAnchor? expectedAnchor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        string? folder = Path.GetDirectoryName(full);
        if (folder is null || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Cannot open passport '{full}': its folder does not exist.");
        FileStream? lockFile = null, stream = null;
        try
        {
            string lockPath = full + ".lock";
            try { lockFile = new FileStream(lockPath, UserOnlyFile.Options(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
            catch (IOException ex)
            {
                throw new InvalidOperationException($"Passport '{full}' is already open for writing (its lock file '{lockPath}' is held). ({ex.Message})", ex);
            }
            try { stream = new FileStream(full, UserOnlyFile.Options(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)); }
            catch (IOException ex)
            {
                throw new InvalidOperationException($"Passport '{full}' could not be opened for exclusive writing. ({ex.Message})", ex);
            }
            var ms = new MemoryStream();
            stream.Position = 0;
            stream.CopyTo(ms);
            PassportVerification v = PassportFile.VerifyBytes(ms.ToArray(), expectedAnchor);
            v.ThrowIfInvalid(full);
            stream.Seek(0, SeekOrigin.End);
            var writer = new PassportWriter(full, lockFile, stream, v);
            lockFile = null;
            stream = null;
            return writer;
        }
        finally
        {
            stream?.Dispose();
            lockFile?.Dispose();
        }
    }

    /// <summary>Append <paramref name="entry"/>, which must follow the file's last entry. Durable when it returns.</summary>
    public void Append(PassportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        byte[] line = PassportFile.Encode(entry);
        if (line.Length - 1 > PassportFile.MaxEntryBytes)
            throw new PassportException($"The passport entry would be longer than the {PassportFile.MaxEntryBytes} bytes an entry may be.");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted) throw new InvalidOperationException($"Passport '{FilePath}' is faulted: an earlier write failed part-way. Verify it before appending again.");
            if (entry.Sequence != _count || !string.Equals(entry.PrevHash, _head, StringComparison.Ordinal))
                throw new PassportException("The entry does not follow the last entry of the passport file.");
            if (!string.Equals(PassportFile.ComputeHash(entry), entry.Hash, StringComparison.Ordinal))
                throw new PassportException("The entry's hash does not match its fields.");
            try
            {
                _stream.Write(line);
                _stream.Flush(flushToDisk: true);
            }
            catch
            {
                _faulted = true;
                throw;
            }
            _count++;
            _head = entry.Hash;
        }
    }

    /// <summary>Release the file and its lock.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _stream.Dispose();
            _lockFile.Dispose();
        }
    }
}
