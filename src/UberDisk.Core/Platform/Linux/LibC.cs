using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace UberDisk.Core.Platform.Linux;

/// <summary>What a directory entry is, from the file type bits of its mode.</summary>
public enum FileKind { Other, File, Directory, Symlink }

/// <summary>
/// The parts of <c>statx(2)</c> the scanner and the delete checks use. <see cref="Dev"/> is glibc's
/// <c>makedev(major, minor)</c>, the same number as <c>st_dev</c>. <see cref="Blocks"/> counts 512-byte units.
/// <see cref="BirthTicks"/> is the UTC creation time in <see cref="DateTime"/> ticks, or 0 when the file system
/// doesn't report one.
/// </summary>
public readonly record struct FileStat(ulong Dev, ulong Ino, uint Nlink, long Blocks, FileKind Kind, long Size, long BirthTicks);

/// <summary>The few libc calls UberDisk needs on Linux.</summary>
[SupportedOSPlatform("linux")]
public static partial class LibC
{
    private const int AT_FDCWD = -100;
    private const int AT_SYMLINK_NOFOLLOW = 0x100;
    private const uint STATX_BASIC_STATS = 0x7ff;
    private const uint STATX_BTIME = 0x800;
    private const int S_IFMT = 0xf000, S_IFREG = 0x8000, S_IFDIR = 0x4000, S_IFLNK = 0xa000;
    private const int EXDEV = 18;

    /// <summary><c>struct statx</c> from linux/stat.h; the layout is the same on every architecture.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuf
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Nlink;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Ino;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(48)] public ulong Blocks;
        [FieldOffset(80)] public long BtimeSec;
        [FieldOffset(88)] public uint BtimeNsec;
        [FieldOffset(136)] public uint DevMajor;
        [FieldOffset(140)] public uint DevMinor;
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int Statx(int dirfd, string path, int flags, uint mask, StatxBuf* buf);

    [LibraryImport("libc", EntryPoint = "rename", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RenameNative(string from, string to);

    [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinkNative(string existing, string newPath);

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUidNative();

    /// <summary>Stats <paramref name="path"/> without following a final symlink. False when it can't be read.</summary>
    public static unsafe bool TryStat(string path, out FileStat st)
    {
        StatxBuf b;
        if (Statx(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, STATX_BASIC_STATS | STATX_BTIME, &b) != 0)
        {
            st = default;
            return false;
        }
        var kind = (b.Mode & S_IFMT) switch
        {
            S_IFREG => FileKind.File,
            S_IFDIR => FileKind.Directory,
            S_IFLNK => FileKind.Symlink,
            _ => FileKind.Other,
        };
        long birth = (b.Mask & STATX_BTIME) != 0
            ? DateTime.UnixEpoch.Ticks + b.BtimeSec * TimeSpan.TicksPerSecond + b.BtimeNsec / 100
            : 0;
        st = new FileStat(MakeDev(b.DevMajor, b.DevMinor), b.Ino, b.Nlink, (long)b.Blocks, kind, (long)b.Size, birth);
        return true;
    }

    /// <summary>glibc's <c>makedev</c>.</summary>
    private static ulong MakeDev(ulong major, ulong minor) =>
        ((major & 0xfffff000) << 32) | ((major & 0xfff) << 8) | ((minor & 0xffffff00) << 12) | (minor & 0xff);

    /// <summary>
    /// <c>rename(2)</c>: moves within one file system and never copies. Throws <see cref="IOException"/> on failure;
    /// across file systems the message says the source "is on another drive".
    /// </summary>
    public static void Rename(string from, string to)
    {
        if (RenameNative(from, to) == 0) return;
        int errno = Marshal.GetLastPInvokeError();
        if (errno == EXDEV)
            throw new IOException($"Cannot move '{from}' to '{to}': it is on another drive.");
        throw new IOException($"Cannot move '{from}' to '{to}': {Marshal.GetPInvokeErrorMessage(errno)}");
    }

    /// <summary><c>link(2)</c>: makes <paramref name="newPath"/> a hard link to <paramref name="existing"/>.</summary>
    public static void Link(string existing, string newPath)
    {
        if (LinkNative(existing, newPath) == 0) return;
        int errno = Marshal.GetLastPInvokeError();
        throw new IOException($"Cannot link '{newPath}' to '{existing}': {Marshal.GetPInvokeErrorMessage(errno)}");
    }

    /// <summary>The real user id of this process.</summary>
    public static uint GetUid() => GetUidNative();
}
