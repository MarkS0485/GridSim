using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GridSim.Core.IO;

/// <summary>
/// #839 / #122 (December 2026): which file on disk a path names, as the operating system identifies it, so two names of one
/// file (a hard link, a case alias, a link through a folder) are recognised as the same file. Windows: the volume serial
/// number and the 64-bit file index of <c>GetFileInformationByHandle</c>. Linux: the device (major, minor) and inode of
/// <c>statx</c>. macOS: <c>st_dev</c> and <c>st_ino</c> of <c>stat</c>. Two paths name the same file exactly when their
/// identities are equal.
/// <para>Best effort, never a guess: <see cref="Of"/> and <see cref="StatusOf"/> return null when the file does not exist,
/// cannot be opened or stated, or the platform is not one of the three (or its C library lacks the call), and a caller
/// then falls back to what it did before. Nothing is written or changed.</para>
/// </summary>
/// <param name="Volume">The volume (Windows serial number) or device (Unix) the file is on.</param>
/// <param name="Index">The file's number on that volume (Windows file index, Unix inode).</param>
public readonly record struct FileIdentity(ulong Volume, ulong Index)
{
    /// <summary>The identity of the existing file <paramref name="path"/> (links followed), or null when it cannot be read.</summary>
    public static FileIdentity? Of(string path) => StatusOf(path)?.Identity;

    /// <summary>True only when both paths name existing files whose identities could be read and are equal.</summary>
    public static bool SameFile(string a, string b) => Of(a) is FileIdentity x && Of(b) is FileIdentity y && x == y;

    /// <summary>
    /// The identity of the existing file <paramref name="path"/> with its change time and (Unix) owner, or null when they
    /// cannot be read. The change time is the time the file's content or metadata last changed as the system keeps it
    /// (Unix <c>ctime</c>, Windows <c>ChangeTime</c>); unlike the last-write time a program cannot simply set it back, so
    /// a replacement that keeps the size and the last-write time still changes it.
    /// </summary>
    public static FileStatus? StatusOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!File.Exists(full)) return null;
        try
        {
            if (OperatingSystem.IsWindows()) return Windows(full);
            if (OperatingSystem.IsLinux()) return Linux(full);
            if (OperatingSystem.IsMacOS()) return MacOs(full);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EntryPointNotFoundException
            or DllNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    // ---- Windows ----------------------------------------------------------------------------------------------------

    private const int ByHandleFileInformationBytes = 52;   // BY_HANDLE_FILE_INFORMATION
    private const int FileBasicInfoClass = 0;              // FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo
    private const int FileBasicInfoBytes = 40;             // FILE_BASIC_INFO (four LARGE_INTEGERs, a DWORD, padding)

    private static FileStatus? Windows(string full)
    {
        using SafeFileHandle h = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var info = new byte[ByHandleFileInformationBytes];
        var basic = new byte[FileBasicInfoBytes];
        bool added = false;
        try
        {
            h.DangerousAddRef(ref added);
            IntPtr raw = h.DangerousGetHandle();
            if (GetFileInformationByHandle(raw, info) == 0) return null;
            if (GetFileInformationByHandleEx(raw, FileBasicInfoClass, basic, FileBasicInfoBytes) == 0) return null;
        }
        finally
        {
            if (added) h.DangerousRelease();
        }
        // dwVolumeSerialNumber at 28, nFileIndexHigh at 44, nFileIndexLow at 48.
        ulong volume = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(28));
        ulong index = ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(44)) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(48));
        // ChangeTime at 24: a FILETIME (100 ns since 1601 UTC).
        long change = BinaryPrimitives.ReadInt64LittleEndian(basic.AsSpan(24));
        long ticks = change >= 0 && change <= DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks
            ? DateTime.FromFileTimeUtc(change).Ticks
            : 0;
        return new FileStatus(new FileIdentity(volume, index), ticks, null);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    private static extern int GetFileInformationByHandle(IntPtr file, byte[] information);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern int GetFileInformationByHandleEx(IntPtr file, int informationClass, byte[] information, uint size);

    // ---- Linux: statx, whose struct statx has one layout on every architecture -------------------------------------

    private const int AtFdCwd = -100;          // AT_FDCWD
    private const uint StatxBasicStats = 0x7FF; // STATX_BASIC_STATS
    private const int StatxBytes = 256;        // sizeof(struct statx)

    private static FileStatus? Linux(string full)
    {
        var buf = new byte[StatxBytes];
        if (Statx(AtFdCwd, Utf8Z(full), 0, StatxBasicStats, buf) != 0) return null;
        // stx_uid at 20, stx_ino at 32, stx_ctime (tv_sec s64, tv_nsec u32) at 96, stx_dev_major at 136, stx_dev_minor at 140.
        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(20));
        ulong ino = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(32));
        long sec = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(96));
        uint nsec = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(104));
        ulong dev = ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(136)) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(140));
        return new FileStatus(new FileIdentity(dev, ino), UnixTicks(sec, nsec), uid);
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directoryFd, byte[] path, int flags, uint mask, byte[] buffer);

    // ---- macOS: stat with the 64-bit inode layout (the only one on arm64; stat$INODE64 on x64) -----------------------

    private const int MacStatBytes = 144;   // sizeof(struct stat), 64-bit inode layout

    private static FileStatus? MacOs(string full)
    {
        var buf = new byte[MacStatBytes];
        byte[] path = Utf8Z(full);
        int rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? MacStatInode64(path, buf) : MacStat(path, buf);
        if (rc != 0) return null;
        // st_dev (int32) at 0, st_ino (u64) at 8, st_uid (u32) at 16, st_ctimespec (tv_sec s64, tv_nsec s64) at 64.
        ulong dev = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0));
        ulong ino = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8));
        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(16));
        long sec = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(64));
        long nsec = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(72));
        return new FileStatus(new FileIdentity(dev, ino), UnixTicks(sec, nsec), uid);
    }

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int MacStat(byte[] path, byte[] buffer);

    [DllImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)]
    private static extern int MacStatInode64(byte[] path, byte[] buffer);

    /// <summary>The effective user id of this process (Unix), or null on Windows or when it cannot be read.</summary>
    public static uint? CurrentUserId()
    {
        if (OperatingSystem.IsWindows()) return null;
        try { return GetEuid(); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    private static byte[] Utf8Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    // Seconds and nanoseconds since 1970 UTC as DateTime ticks; 0 when outside DateTime's range.
    private static long UnixTicks(long sec, long nsec)
    {
        const long minSeconds = -62_135_596_800L;   // 0001-01-01, in seconds after 1970
        const long maxSeconds = 253_402_300_799L;   // 9999-12-31 23:59:59, in seconds after 1970
        if (sec < minSeconds || sec > maxSeconds) return 0;
        return DateTime.UnixEpoch.Ticks + sec * TimeSpan.TicksPerSecond + Math.Clamp(nsec, 0, 999_999_999) / 100;
    }
}

/// <summary>#839 / #589: a file's identity, the change time the system keeps for it (UTC ticks; 0 when not available) and,
/// outside Windows, the user id that owns it.</summary>
/// <param name="Identity">Which file it is (<see cref="FileIdentity"/>).</param>
/// <param name="ChangeTimeUtcTicks">The last content or metadata change (Unix ctime, Windows ChangeTime), UTC ticks.</param>
/// <param name="OwnerUserId">The owning user id (Unix), or null on Windows.</param>
public readonly record struct FileStatus(FileIdentity Identity, long ChangeTimeUtcTicks, uint? OwnerUserId);
