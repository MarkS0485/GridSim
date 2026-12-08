using System.Text;

namespace GridSim.Core.IO;

/// <summary>
/// The size a case or study input file may have before a parser reads it whole into memory. The file parsers read a
/// file completely (text or bytes) before parsing it, so an enormous file would exhaust memory before any format check
/// could refuse it. The file length is checked first and a longer file is refused with an <see cref="InputFileTooLargeException"/>
/// that names the file and the limit. The limit is far above any real case (the largest shipped case file is a few
/// tens of MB); it is a guard against a hostile or mistaken file, not a model-size limit. A file of exactly the limit
/// is read.
/// </summary>
internal static class InputFileLimits
{
    /// <summary>The default limit: 256 MiB.</summary>
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    private static readonly AsyncLocal<long?> Scoped = new();

    /// <summary>The limit in force for the current call context.</summary>
    public static long MaxBytes => Scoped.Value ?? DefaultMaxBytes;

    /// <summary>Use <paramref name="maxBytes"/> as the limit in the current async context until the result is disposed (tests).</summary>
    public static IDisposable Scope(long maxBytes)
    {
        long? previous = Scoped.Value;
        Scoped.Value = maxBytes;
        return new Restore(previous);
    }

    /// <summary>Throw <see cref="InputFileTooLargeException"/> when the file is longer than the limit. A missing file is left to the reader.</summary>
    public static void Check(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > MaxBytes)
            throw new InputFileTooLargeException(Path.GetFileName(path), info.Length, MaxBytes);
    }

    // io-019 (#230): the check reads FileInfo.Length, which a device, a FIFO or a /proc file reports as 0 (and a file
    // that grows while it is read understates), so File.ReadAllText / ReadAllBytes then read without bound until memory
    // ran out. The readers below also count the bytes as they read and refuse at the limit. They decode exactly as
    // File.ReadAllText does (a StreamReader with byte order mark detection, UTF-8 unless an encoding is given).

    /// <summary><see cref="File.ReadAllText(string)"/> after the size check, held to the limit while it reads.</summary>
    public static string ReadAllText(string path) => ReadAllText(path, Encoding.UTF8);

    /// <summary><see cref="File.ReadAllText(string, Encoding)"/> after the size check, held to the limit while it reads.</summary>
    public static string ReadAllText(string path, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        Check(path);
        using var reader = new StreamReader(Open(path), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary><see cref="File.ReadAllBytes(string)"/> after the size check, held to the limit while it reads.</summary>
    public static byte[] ReadAllBytes(string path)
    {
        Check(path);
        using Stream s = Open(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static Stream Open(string path)
    {
        Stream s = new LimitedStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan),
            Path.GetFileName(path), MaxBytes);
        // #65: while a load is recorded, the bytes of each file it reads (that the recorder keeps) are kept as they are read.
        ReadRecorder? recorder = Recording.Value;
        if (recorder is null) return s;
        string full = Path.GetFullPath(path);
        return recorder.Keeps(full) ? new RecordingStream(s, full, recorder) : s;
    }

    // #65: the recorder in force for the current call context (null: reads are not recorded).
    private static readonly AsyncLocal<ReadRecorder?> Recording = new();

    /// <summary>
    /// #65: record, until the result is disposed, the bytes of every file the readers above read in the current call
    /// context (and the tasks it starts) whose full path <paramref name="keep"/> accepts. A caller that judges a load by
    /// the content it read (<see cref="GridSim.Core.Licensing.BundledNetworks.LoadRecorded{T}"/>) judges these very bytes,
    /// so the content parsed and the content judged are one read. Recording copies the bytes and changes nothing a reader
    /// returns.
    /// </summary>
    internal static ReadRecorder Record(Func<string, bool> keep) => new(keep);

    /// <summary>#65: the bytes a recorded load read, by full path. A file read twice with different bytes, or read only in
    /// part, is <see cref="Lookup"/>'s conflict: its content cannot be told.</summary>
    internal sealed class ReadRecorder : IDisposable
    {
        private readonly Func<string, bool> _keep;
        private readonly ReadRecorder? _previous;
        private readonly Dictionary<string, byte[]> _bytes = new(PathKey);
        private readonly HashSet<string> _conflicts = new(PathKey);
        private readonly Lock _gate = new();
        private bool _disposed;

        internal ReadRecorder(Func<string, bool> keep)
        {
            ArgumentNullException.ThrowIfNull(keep);
            _keep = keep;
            _previous = Recording.Value;
            Recording.Value = this;
        }

        /// <summary>True when this recorder (or one it is nested in) keeps the file.</summary>
        internal bool Keeps(string fullPath) => _keep(fullPath) || (_previous?.Keeps(fullPath) ?? false);

        /// <summary>The number of files recorded (conflicts included).</summary>
        internal int Count { get { lock (_gate) return _bytes.Count + _conflicts.Count; } }

        internal void Add(string fullPath, byte[]? bytes)
        {
            if (_keep(fullPath))
                lock (_gate)
                {
                    bool conflict = bytes is null
                        || (_bytes.TryGetValue(fullPath, out byte[]? seen) && !seen.AsSpan().SequenceEqual(bytes));
                    if (conflict) { _conflicts.Add(fullPath); _bytes.Remove(fullPath); }
                    else if (!_conflicts.Contains(fullPath)) _bytes[fullPath] = bytes!;
                }
            _previous?.Add(fullPath, bytes);
        }

        /// <summary>Whether the file was recorded: its bytes, or <paramref name="conflict"/> true when it was read twice
        /// with different bytes or only in part.</summary>
        internal bool Lookup(string fullPath, out byte[]? bytes, out bool conflict)
        {
            lock (_gate)
            {
                conflict = _conflicts.Contains(fullPath);
                if (conflict) { bytes = null; return true; }
                return _bytes.TryGetValue(fullPath, out bytes);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Recording.Value = _previous;
        }

        private static StringComparer PathKey =>
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }

    /// <summary>#65: passes reads through unchanged and hands the recorder the whole content when the reader reaches the
    /// end (a file left part read is recorded as a conflict).</summary>
    private sealed class RecordingStream(Stream inner, string fullPath, ReadRecorder recorder) : Stream
    {
        private readonly MemoryStream _copy = new();
        private bool _ended;
        private bool _done;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _copy.Length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            if (n > 0) _copy.Write(buffer, offset, n); else if (count > 0) _ended = true;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = inner.Read(buffer);
            if (n > 0) _copy.Write(buffer[..n]); else if (buffer.Length > 0) _ended = true;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_done)
            {
                _done = true;
                recorder.Add(fullPath, _ended ? _copy.ToArray() : null);
                _copy.Dispose();
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A read-only stream that throws <see cref="InputFileTooLargeException"/> once more than the limit has been read.</summary>
    private sealed class LimitedStream(Stream inner, string fileName, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        private int Count(int n)
        {
            _read += n;
            if (_read > limit) throw new InputFileTooLargeException(fileName, _read, limit);
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Restore(long? previous) : IDisposable
    {
        public void Dispose() => Scoped.Value = previous;
    }
}

/// <summary>An input file is longer than <see cref="InputFileLimits.MaxBytes"/>. An <see cref="IOException"/>, so callers that treat unreadable input as an input error do so here too.</summary>
internal sealed class InputFileTooLargeException(string fileName, long length, long limit)
    : IOException($"{fileName}: the file is {length} bytes, over the {limit}-byte limit for an input file; it was not read")
{
    public string FileName { get; } = fileName;
    public long Length { get; } = length;
    public long Limit { get; } = limit;
}
