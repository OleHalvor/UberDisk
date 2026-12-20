using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using UberDisk.Core.Drives;

namespace UberDisk.Core.Platform.Linux;

/// <summary>Linux mounts as drive rail cards, what kind of disk each sits on, and whether deleting there is allowed.</summary>
[SupportedOSPlatform("linux")]
public static partial class LinuxDrives
{
    /// <summary>One card per real mount (see <see cref="MountInfo.Real"/>).</summary>
    public static IReadOnlyList<DriveMeta> List()
    {
        IReadOnlyList<MountEntry> mounts;
        try { mounts = MountInfo.Real(MountInfo.Read()); }
        catch (Exception) { return []; }
        return List(mounts, SizeReader.Default);
    }

    internal static IReadOnlyList<DriveMeta> List(IReadOnlyList<MountEntry> mounts, SizeReader sizes)
    {
        var list = new List<DriveMeta>();
        foreach (var m in mounts)
        {
            try { list.Add(From(m, sizes)); }
            catch (Exception) { /* unmounted while listing */ }
        }
        return list;
    }

    /// <summary>Fresh used/free space for a known mount, keeping its detected type.</summary>
    public static DriveMeta Refresh(DriveMeta m) => Refresh(m, SizeReader.Default);

    internal static DriveMeta Refresh(DriveMeta m, SizeReader sizes)
    {
        var size = sizes.Read(m.Root, m.Kind == MediaKind.Network);
        return size is var (total, free)
            ? m with { TotalBytes = total, FreeBytes = free, IsReady = true }
            : m with { IsReady = false };
    }

    private static DriveMeta From(MountEntry m, SizeReader sizes)
    {
        var size = sizes.Read(m.MountPoint, MountInfo.IsNetwork(m.FsType));
        var (total, free) = size ?? (0, 0);
        return new DriveMeta(m.MountPoint, m.MountPoint, LabelOf(m), KindOf(m), total, free, size is not null);
    }

    /// <summary>
    /// Reads a mount's size. A network share that doesn't answer (a hung NFS server) would block the caller for
    /// minutes, so a share is read on its own thread and given up on after a timeout: then it counts as not ready,
    /// and the stuck thread is left behind. While that read is still stuck, later reads of the share wait on it
    /// instead of starting another. Local mounts are read directly.
    /// </summary>
    internal sealed class SizeReader(Func<string, (long Total, long Free)?> read, TimeSpan timeout)
    {
        public static SizeReader Default { get; } = new(ReadDriveInfo, TimeSpan.FromSeconds(2));

        private readonly Dictionary<string, Task<(long Total, long Free)?>> _pending = new(StringComparer.Ordinal);

        /// <summary>Total and free bytes, or null when the mount isn't ready (or didn't answer in time).</summary>
        public (long Total, long Free)? Read(string mountPoint, bool network)
        {
            if (!network) return read(mountPoint);
            Task<(long Total, long Free)?> task;
            lock (_pending)
            {
                if (!_pending.TryGetValue(mountPoint, out task!))
                    _pending[mountPoint] = task = Task.Factory.StartNew(() => read(mountPoint), CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            try
            {
                if (!task.Wait(timeout)) return null;
            }
            catch (AggregateException) { /* the read failed: not ready */ }
            lock (_pending)
            {
                if (_pending.TryGetValue(mountPoint, out var t) && t == task) _pending.Remove(mountPoint);
            }
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        private static (long Total, long Free)? ReadDriveInfo(string mountPoint)
        {
            var d = new DriveInfo(mountPoint);
            if (!d.IsReady) return null;
            try { return (d.TotalSize, d.TotalFreeSpace); }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// The kind of disk under a mount, from sysfs. Partitions and device-mapper volumes (LVM, LUKS) are followed to
    /// the disk they sit on. When the mount's device number has no block device (btrfs), the disk is found from the
    /// mount's source device instead. A CD or DVD file system (iso9660, udf) counts as optical, a mount without any
    /// block device (tmpfs) as an SSD.
    /// </summary>
    public static MediaKind KindOf(MountEntry m, string sysRoot = "/sys")
    {
        if (MountInfo.IsNetwork(m.FsType)) return MediaKind.Network;
        if (m.FsType is "iso9660" or "udf") return MediaKind.Optical;
        var disk = Disk(m, sysRoot);
        if (disk is null) return MediaKind.Ssd;
        if (Path.GetFileName(disk).StartsWith("nvme", StringComparison.Ordinal)) return MediaKind.NvmeSsd;
        if (Flag(disk, "removable") || disk.Contains("/usb", StringComparison.Ordinal)) return MediaKind.Removable;
        if (Flag(disk, "queue/rotational")) return MediaKind.Hdd;
        return MediaKind.Ssd;
    }

    /// <summary>True when sysfs says the mount's disk is removable. No sysfs entry means not removable.</summary>
    public static bool IsRemovable(MountEntry m, string sysRoot = "/sys") =>
        Disk(m, sysRoot) is { } disk && Flag(disk, "removable");

    /// <summary>
    /// Whether a path may be moved to the Trash: not on a network share, not on a removable disk and not on a FUSE
    /// file system (NTFS through ntfs-3g is <c>fuseblk</c>), which can't rename without replacing and records no
    /// creation time. A USB SSD that sysfs doesn't flag as removable is allowed. False when no mount holds the path
    /// (which doesn't happen for an absolute path, since / is always mounted) and when the mount table can't be read.
    /// </summary>
    public static bool CanTrash(string path)
    {
        try { return CanTrash(path, MountInfo.Read(), "/sys"); }
        catch (Exception) { return false; }
    }

    internal static bool CanTrash(string path, IReadOnlyList<MountEntry> mounts, string sysRoot)
    {
        var m = MountInfo.Of(Path.GetFullPath(path), mounts);
        return m is not null && !MountInfo.IsNetwork(m.FsType) && !IsFuse(m.FsType) && !IsRemovable(m, sysRoot);
    }

    private static bool IsFuse(string fsType) =>
        fsType == "fuseblk" || fsType.StartsWith("fuse.", StringComparison.Ordinal);

    /// <summary>The file system label from <c>/dev/disk/by-label</c>; otherwise "Root" for / or the mount folder's name.</summary>
    public static string LabelOf(MountEntry m, string devRoot = "/dev")
    {
        try
        {
            var dir = Path.Combine(devRoot, "disk", "by-label");
            if (m.Source.StartsWith('/') && Directory.Exists(dir))
            {
                var source = RealPath(new FileInfo(m.Source));
                foreach (var link in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    if (RealPath(link) == source)
                        return HexEscape().Replace(link.Name, x => ((char)Convert.ToInt32(x.Groups[1].Value, 16)).ToString());
            }
        }
        catch (Exception) { /* no label */ }
        return m.MountPoint == "/" ? "Root" : Path.GetFileName(m.MountPoint);
    }

    /// <summary>Physical cores: distinct sibling lists under <c>cpu*/topology</c>, or the logical count if sysfs has none.</summary>
    public static int PhysicalCores(string sysRoot = "/sys")
    {
        try
        {
            var cores = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cpu in Directory.EnumerateDirectories(Path.Combine(sysRoot, "devices", "system", "cpu"), "cpu*"))
            {
                var n = Path.GetFileName(cpu).AsSpan(3);
                if (n.IsEmpty || !int.TryParse(n, out _)) continue;
                var topo = Path.Combine(cpu, "topology");
                var list = Read(Path.Combine(topo, "core_cpus_list")) ?? Read(Path.Combine(topo, "thread_siblings_list"));
                if (list is not null) cores.Add(list);
            }
            if (cores.Count > 0) return cores.Count;
        }
        catch (Exception) { /* no sysfs */ }
        return Environment.ProcessorCount;
    }

    /// <summary>
    /// The sysfs folder of the whole disk under a mount, or null when the mount has no block device. btrfs reports an
    /// anonymous device number (0:xx), so then the block device is looked up by the name the source resolves to,
    /// e.g. <c>/dev/mapper/vg-root</c> → <c>dm-0</c>.
    /// </summary>
    private static string? Disk(MountEntry m, string sysRoot)
    {
        var dev = RealPath(new DirectoryInfo(Path.Combine(sysRoot, "dev", "block", $"{m.Major}:{m.Minor}")))
                  ?? (m.Source.StartsWith('/') && RealPath(new FileInfo(m.Source)) is { } source
                      ? RealPath(new DirectoryInfo(Path.Combine(sysRoot, "class", "block", Path.GetFileName(source))))
                      : null);
        return dev is null ? null : WholeDisk(dev, 0);
    }

    private static string WholeDisk(string dev, int depth)
    {
        if (File.Exists(Path.Combine(dev, "partition"))) dev = Path.GetDirectoryName(dev)!;
        if (depth < 8 && Path.GetFileName(dev).StartsWith("dm-", StringComparison.Ordinal))
        {
            var slaves = new DirectoryInfo(Path.Combine(dev, "slaves"));
            var first = slaves.Exists ? slaves.EnumerateFileSystemInfos().MinBy(s => s.Name, StringComparer.Ordinal) : null;
            if (first is not null && RealPath(first) is { } next) return WholeDisk(next, depth + 1);
        }
        return dev;
    }

    /// <summary>The path with its symlinks followed, or null if it doesn't exist.</summary>
    private static string? RealPath(FileSystemInfo f)
    {
        try
        {
            var path = (f.LinkTarget is null ? f : f.ResolveLinkTarget(returnFinalTarget: true))?.FullName;
            return path is not null && Path.Exists(path) ? path : null;
        }
        catch (Exception) { return null; }
    }

    private static bool Flag(string dir, string file) => Read(Path.Combine(dir, file)) == "1";

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch (Exception) { return null; }
    }

    /// <summary>udev's escape for unsafe characters in by-label names, e.g. <c>\x20</c> for a space.</summary>
    [GeneratedRegex(@"\\x([0-9a-fA-F]{2})")]
    private static partial Regex HexEscape();
}
