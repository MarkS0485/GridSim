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

    private static Stream Open(string path) =>
        new LimitedStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan),
            Path.GetFileName(path), MaxBytes);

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
