using System.Globalization;
using System.Reflection;
using GridSim.Core.Diagnostics;

namespace GridSim.Core.Licensing;

/// <summary>
/// R5 (#421, November 2026): the dates a licence check may trust besides the computer's clock, all of them local (GridSim
/// never contacts a licence or time server). The gate takes "today" as the latest of three dates:
/// <list type="bullet">
/// <item>the computer's UTC date;</item>
/// <item><see cref="SourceDate"/>, the date of the source commit this build was made from (stamped into GridSim.Core at
/// build time), since a build cannot be run before its source existed;</item>
/// <item>the high-water mark in <see cref="MarkFileName"/> beside the licence file: the latest UTC date this installation
/// has seen while a licence key was in use. It only ever moves forward.</item>
/// </list>
/// <para>
/// What this stops: setting the clock back to before a key's expiry day no longer makes the expired key apply again,
/// provided the mark file is still there (or the build itself is newer than the expiry). What it does not stop: deleting
/// or editing the mark file (it is a plain file the user owns, and there is no secret on the machine that could seal it),
/// using an older build whose source predates the expiry together with a clock set back, or a clock that was never set
/// forward in the first place. A clock set forward by mistake moves the mark forward too, and a key that then reads as
/// expired comes back only when the mark file is deleted; that trade-off is documented in the licensing chapter.
/// </para>
/// </summary>
public static class LicenceClock
{
    /// <summary>The high-water-mark file, kept in the licence file's folder.</summary>
    public const string MarkFileName = "licence-seen.txt";

    /// <summary>The assembly metadata key the build stamps the source commit's date under (yyyy-MM-dd).</summary>
    public const string SourceDateMetadataKey = "GridSimSourceDate";

    /// <summary>A mark file is one short line; anything longer is not read.</summary>
    private const int MaxMarkBytes = 256;

    /// <summary>The date of the source commit this build was made from, or null when the build recorded none (a build
    /// outside a git checkout).</summary>
    public static DateOnly? SourceDate { get; } = ParseDate(ReadMetadata(typeof(LicenceClock).Assembly, SourceDateMetadataKey));

    /// <summary>The mark file for the licence file at <paramref name="licenceFilePath"/>: the same folder.</summary>
    public static string MarkFilePathFor(string licenceFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(licenceFilePath);
        string full = Path.GetFullPath(licenceFilePath);
        return Path.Combine(Path.GetDirectoryName(full) ?? full, MarkFileName);
    }

    /// <summary>The later of <paramref name="a"/> and <paramref name="b"/> (a null <paramref name="b"/> is no date).</summary>
    internal static DateOnly Later(DateOnly a, DateOnly? b) => b is { } x && x > a ? x : a;

    /// <summary>A yyyy-MM-dd date, or null for anything else (blank, malformed, an error text a build captured).</summary>
    internal static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact((value ?? string.Empty).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
            ? d : null;

    /// <summary>The date in the mark file at <paramref name="path"/>, or null when there is none to read (no file, a
    /// folder, unreadable, too long or not a date). Never throws on file-system trouble.</summary>
    internal static DateOnly? ReadMark(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[MaxMarkBytes + 1];
            int total = 0, n;
            while (total < buffer.Length && (n = fs.Read(buffer, total, buffer.Length - total)) > 0) total += n;
            if (total > MaxMarkBytes) return null;
            string text = new System.Text.UTF8Encoding(false).GetString(buffer, 0, total).TrimStart('﻿');
            int nl = text.IndexOf('\n', StringComparison.Ordinal);
            return ParseDate(nl < 0 ? text : text[..nl]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                   or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Move the mark at <paramref name="path"/> forward to <paramref name="today"/> when it is earlier (or absent or
    /// damaged); never backward. Best effort: a folder that cannot be written (a read-only licence mount) leaves the mark
    /// as it is and never stops the program. The file is written beside itself and moved over, owner-only off Windows.
    /// </summary>
    internal static void AdvanceMark(string path, DateOnly today)
    {
        // #533: two resolutions in one process could interleave between the read and the replace, and the one carrying
        // the earlier date (read before the other's commit) then moved the mark backward. Updates are serialised here,
        // and the mark is read again just before the replace.
        lock (MarkGate) AdvanceMarkLocked(path, today);
    }

    private static readonly object MarkGate = new();

    private static void AdvanceMarkLocked(string path, DateOnly today)
    {
        string? temp = null;
        try
        {
            if (ReadMark(path) is { } held && held >= today) return;
            if (Directory.Exists(path)) return;
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            temp = UserOnlyFile.TempSibling(full);
            using (var fs = new FileStream(temp, UserOnlyFile.Options(FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            {
                byte[] line = System.Text.Encoding.ASCII.GetBytes(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\n");
                fs.Write(line);
            }
            // #533: another process may have moved the mark on since the first read; never replace a later date.
            if (ReadMark(full) is { } now && now >= today) return;
            File.Move(temp, full, overwrite: true);
            temp = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                   or System.Security.SecurityException or ArgumentException)
        {
            // Best effort by design: the mark is a guard against a clock set back, not a condition of running.
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left behind; harmless */ }
            }
        }
    }

    private static string? ReadMetadata(Assembly assembly, string key)
    {
        foreach (AssemblyMetadataAttribute meta in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            if (string.Equals(meta.Key, key, StringComparison.Ordinal))
                return meta.Value;
        return null;
    }
}
