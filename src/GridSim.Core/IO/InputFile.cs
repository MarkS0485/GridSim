using System.Text;

namespace GridSim.Core.IO;

/// <summary>
/// Bug #241: the input-size guard for a front end that reads a study or data file itself before handing its text to a
/// parser that takes a string (the CLI's study, data and control files). The same rule as the case parsers
/// (<see cref="InputFileLimits"/>): the file length is checked first, the read is held to the limit while it runs (so a
/// device or a file that grows is stopped too), and a longer file is refused with an <see cref="IOException"/> naming the
/// file and the limit (256 MiB). The text is decoded exactly as <see cref="File.ReadAllText(string)"/> decodes it (UTF-8
/// unless a byte order mark says otherwise), so a file within the limit gives the same string.
/// </summary>
public static class InputFile
{
    /// <summary>The limit in force, in bytes.</summary>
    public static long MaxBytes => InputFileLimits.MaxBytes;

    /// <summary><see cref="File.ReadAllText(string)"/> held to <see cref="MaxBytes"/>.</summary>
    /// <exception cref="IOException">The file is over the limit (the message names the file and the limit), or cannot be read.</exception>
    public static string ReadAllText(string path) => InputFileLimits.ReadAllText(path);

    /// <summary><see cref="File.ReadAllText(string, Encoding)"/> held to <see cref="MaxBytes"/>.</summary>
    /// <exception cref="IOException">The file is over the limit (the message names the file and the limit), or cannot be read.</exception>
    public static string ReadAllText(string path, Encoding encoding) => InputFileLimits.ReadAllText(path, encoding);

    /// <summary><see cref="File.ReadAllBytes(string)"/> held to <see cref="MaxBytes"/>.</summary>
    /// <exception cref="IOException">The file is over the limit (the message names the file and the limit), or cannot be read.</exception>
    public static byte[] ReadAllBytes(string path) => InputFileLimits.ReadAllBytes(path);

    /// <summary>
    /// #952: <see cref="File.ReadAllLines(string)"/> held to <see cref="MaxBytes"/>. The text is read through the same bounded
    /// reader as <see cref="ReadAllText(string)"/> and split exactly as <see cref="File.ReadAllLines(string)"/> splits it
    /// (on CRLF, LF or CR; a final line terminator gives no empty last line), so a file within the limit gives the same lines.
    /// </summary>
    /// <exception cref="IOException">The file is over the limit (the message names the file and the limit), or cannot be read.</exception>
    public static string[] ReadAllLines(string path)
    {
        using var reader = new StringReader(InputFileLimits.ReadAllText(path));
        var lines = new List<string>();
        string? line;
        while ((line = reader.ReadLine()) is not null) lines.Add(line);
        return lines.ToArray();
    }

    /// <summary>
    /// #1445: record, until the result is disposed, the bytes of every file the readers above (and every case parser that
    /// reads through the same limit) read in the current call context and the tasks it starts, for each full path
    /// <paramref name="keep"/> accepts. The run journal uses it to describe the bytes a run actually consumed rather than
    /// a separate earlier read. Recording copies the bytes and changes nothing a reader returns.
    /// </summary>
    public static ReadLog RecordReads(Func<string, bool> keep) => new(InputFileLimits.Record(keep));

    /// <summary>#1445: the bytes read while a <see cref="RecordReads"/> log was in force, by full path.</summary>
    public sealed class ReadLog : IDisposable
    {
        private readonly InputFileLimits.ReadRecorder _recorder;

        internal ReadLog(InputFileLimits.ReadRecorder recorder) => _recorder = recorder;

        /// <summary>Whether <paramref name="fullPath"/> was read: its bytes, or <paramref name="conflict"/> true when it was
        /// read twice with different bytes or only in part (its consumed content cannot be named).</summary>
        public bool TryGet(string fullPath, out byte[]? bytes, out bool conflict) => _recorder.Lookup(fullPath, out bytes, out conflict);

        /// <summary>Stop recording (later reads in this context are no longer kept).</summary>
        public void Dispose() => _recorder.Dispose();
    }
}
