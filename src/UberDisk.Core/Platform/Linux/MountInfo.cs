using System.Text;

namespace UberDisk.Core.Platform.Linux;

/// <summary>
/// One line of <c>/proc/self/mountinfo</c>. <see cref="Root"/> is the folder of the file system mounted here
/// (a btrfs subvolume or a bind mount source), <see cref="Source"/> the device or share it came from.
/// </summary>
public sealed record MountEntry(int Id, int ParentId, uint Major, uint Minor, string Root, string MountPoint, string FsType, string Source);

/// <summary>Reads the mount table and picks the mounts worth showing as drives.</summary>
public static class MountInfo
{
    private static readonly HashSet<string> DiskFs = new(StringComparer.Ordinal)
    {
        "ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "zfs", "vfat", "exfat", "ntfs", "ntfs3", "fuseblk", "hfsplus",
        "iso9660", "udf",
    };

    private static readonly HashSet<string> NetworkFs = new(StringComparer.Ordinal)
    {
        "nfs", "nfs4", "cifs", "smb3", "fuse.sshfs", "9p",
    };

    private static readonly string[] SystemDirs = ["/proc", "/sys", "/dev", "/run", "/snap"];

    /// <summary>Parses mountinfo text. Lines that don't have the expected fields are skipped.</summary>
    public static IReadOnlyList<MountEntry> Parse(string text)
    {
        var list = new List<MountEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var f = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // id parent major:minor root mountpoint options [optional fields...] - fstype source superoptions
            int sep = f.Length > 6 ? Array.IndexOf(f, "-", 6) : -1;
            if (sep < 0 || sep + 2 >= f.Length) continue;
            var dev = f[2].Split(':');
            if (dev.Length != 2
                || !int.TryParse(f[0], out int id) || !int.TryParse(f[1], out int parent)
                || !uint.TryParse(dev[0], out uint major) || !uint.TryParse(dev[1], out uint minor)) continue;
            list.Add(new MountEntry(id, parent, major, minor, Unescape(f[3]), Unescape(f[4]), Unescape(f[sep + 1]),
                Unescape(f[sep + 2])));
        }
        return list;
    }

    /// <summary>The mounts of this process, from <c>/proc/self/mountinfo</c>.</summary>
    public static IReadOnlyList<MountEntry> Read() => Parse(File.ReadAllText("/proc/self/mountinfo"));

    /// <summary>
    /// Disk and network file systems outside the system folders (removable media under <c>/run/media</c> counts),
    /// each file system folder once (bind mounts and a subvolume mounted twice keep the shortest mount point), in the
    /// order they first appear. A mount whose folder is inside another mount of the same file system (a bind mount of
    /// a subfolder, a subvolume under a mounted btrfs top level) is left out, since it is already shown there; the
    /// mount at / always stays.
    /// </summary>
    public static IReadOnlyList<MountEntry> Real(IReadOnlyList<MountEntry> all)
    {
        var list = new List<MountEntry>();
        var index = new Dictionary<(uint, uint, string), int>();
        foreach (var m in all)
        {
            if (!DiskFs.Contains(m.FsType) && !IsNetwork(m.FsType)) continue;
            if (SystemDirs.Any(d => IsUnder(m.MountPoint, d)) && !IsUnder(m.MountPoint, "/run/media")) continue;
            var key = (m.Major, m.Minor, m.Root);
            if (index.TryGetValue(key, out int i))
            {
                if (m.MountPoint.Length < list[i].MountPoint.Length) list[i] = m;
            }
            else
            {
                index[key] = list.Count;
                list.Add(m);
            }
        }
        return list.Where(e => e.MountPoint == "/" || !list.Any(f =>
            !ReferenceEquals(f, e) && f.Major == e.Major && f.Minor == e.Minor && IsUnder(e.Root, f.Root))).ToList();
    }

    /// <summary>
    /// The mount a path lives on: the longest mount point that is the path or one of its parents. When mounts share
    /// a mount point the later one wins, since it is mounted over the earlier (an NFS share over its autofs trigger).
    /// </summary>
    public static MountEntry? Of(string path, IReadOnlyList<MountEntry> mounts)
    {
        MountEntry? best = null;
        foreach (var m in mounts)
            if (IsUnder(path, m.MountPoint) && (best is null || m.MountPoint.Length >= best.MountPoint.Length))
                best = m;
        return best;
    }

    /// <summary>True for file systems that live on another machine.</summary>
    public static bool IsNetwork(string fsType) => NetworkFs.Contains(fsType);

    /// <summary>True when <paramref name="path"/> is <paramref name="dir"/> or inside it (whole path parts only).</summary>
    internal static bool IsUnder(string path, string dir) =>
        dir == "/"
            ? path.StartsWith('/')
            : path.StartsWith(dir, StringComparison.Ordinal)
              && (path.Length == dir.Length || path[dir.Length] == '/');

    /// <summary>Decodes the kernel's octal escapes (<c>\040</c> space, <c>\011</c> tab, <c>\012</c> newline, <c>\134</c> backslash).</summary>
    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 3 < s.Length && IsOctal(s[i + 1]) && IsOctal(s[i + 2]) && IsOctal(s[i + 3]))
            {
                sb.Append((char)((s[i + 1] - '0') * 64 + (s[i + 2] - '0') * 8 + (s[i + 3] - '0')));
                i += 3;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static bool IsOctal(char c) => c is >= '0' and <= '7';
}
