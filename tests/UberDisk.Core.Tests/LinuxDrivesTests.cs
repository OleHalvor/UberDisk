using System.Runtime.Versioning;
using UberDisk.Core.Drives;
using UberDisk.Core.Platform.Linux;

namespace UberDisk.Core.Tests;

[SupportedOSPlatform("linux")]
public class LinuxDrivesTests
{
    private const string Fixture = """
        22 1 253:0 / / rw,relatime shared:1 - ext4 /dev/mapper/vg-root rw,errors=remount-ro
        23 22 0:45 /@home /home rw,relatime shared:2 - btrfs /dev/sda2 rw,subvol=/@home
        24 22 0:45 /@home /srv/home rw,relatime shared:2 - btrfs /dev/sda2 rw,subvol=/@home
        25 22 0:22 / /proc rw,nosuid,nodev,noexec,relatime shared:13 - proc proc rw
        26 22 7:3 / /snap/x/1 ro,nodev,relatime shared:30 - squashfs /dev/loop3 ro
        27 22 0:51 / /run/user/1000 rw,nosuid,nodev,relatime shared:40 - tmpfs tmpfs rw,size=3257756k,mode=700
        28 22 8:17 / /media/ole/My\040Disk rw,nosuid,nodev,relatime shared:50 - exfat /dev/sdb1 rw,uid=1000
        29 22 0:60 / /mnt/nas rw,relatime shared:60 - nfs4 nas:/v rw,vers=4.2
        30 22 253:0 /usr/share/hunspell /var/snap/firefox/common/host-hunspell ro,relatime shared:70 - ext4 /dev/mapper/vg-root ro
        31 22 8:33 / /run/media/ole/STICK rw,nosuid,nodev,relatime shared:80 - vfat /dev/sdc1 rw,uid=1000
        32 22 8:49 / /run/mediax rw,relatime shared:81 - ext4 /dev/sdd1 rw
        """;

    /// <summary>An x-systemd.automount NFS share: the autofs trigger, then the share mounted over it.</summary>
    private const string Automount = """
        22 1 253:0 / / rw,relatime shared:1 - ext4 /dev/mapper/vg-root rw
        50 22 0:70 / /mnt/nas rw,relatime shared:90 - autofs systemd-1 rw,fd=50,pgrp=1,timeout=0,direct
        51 50 0:71 / /mnt/nas rw,relatime shared:91 - nfs4 nas:/v rw,vers=4.2
        """;

    /// <summary>Fedora-style btrfs: subvolumes /@ at / and /@home at /home on one device.</summary>
    private const string Btrfs = """
        40 1 0:45 /@ / rw,relatime shared:1 - btrfs /dev/sda2 rw,subvol=/@
        41 40 0:45 /@home /home rw,relatime shared:2 - btrfs /dev/sda2 rw,subvol=/@home
        """;

    /// <summary>The same btrfs with its top level (Root /) also mounted at /mnt/pool.</summary>
    private const string BtrfsPool = Btrfs + """

        42 40 0:45 / /mnt/pool rw,relatime shared:3 - btrfs /dev/sda2 rw,subvol=/
        """;

    private static IReadOnlyList<MountEntry> Mounts => MountInfo.Parse(Fixture);

    private static MountEntry Entry(uint major, uint minor, string fs = "ext4") =>
        new(1, 0, major, minor, "/", "/mnt/x", fs, "/dev/x");

    [Fact]
    public void Parse_reads_fields_after_the_separator()
    {
        var m = Mounts[1];
        Assert.Equal((23, 22, 0u, 45u), (m.Id, m.ParentId, m.Major, m.Minor));
        Assert.Equal(("/@home", "/home", "btrfs", "/dev/sda2"), (m.Root, m.MountPoint, m.FsType, m.Source));
    }

    [Fact]
    public void Parse_skips_blank_and_short_lines()
    {
        Assert.Equal(Mounts.Count, MountInfo.Parse("\n" + Fixture + "\n1 2 3\n\n").Count);
    }

    [Fact]
    public void Real_keeps_disks_and_network_shares_once()
    {
        Assert.Equal(new[] { "/", "/home", "/media/ole/My Disk", "/mnt/nas", "/run/media/ole/STICK" },
            MountInfo.Real(Mounts).Select(m => m.MountPoint));
    }

    [Fact]
    public void Real_shows_removable_media_under_run_media_but_not_the_rest_of_run()
    {
        var real = MountInfo.Real(Mounts);
        Assert.Contains(real, m => m.MountPoint == "/run/media/ole/STICK" && m.FsType == "vfat");
        Assert.DoesNotContain(real, m => m.MountPoint == "/run/mediax");
    }

    [Fact]
    public void Real_hides_bind_mounts_of_folders_already_shown()
    {
        Assert.DoesNotContain(MountInfo.Real(Mounts), m => m.MountPoint.StartsWith("/var/snap", StringComparison.Ordinal));
    }

    [Fact]
    public void Real_keeps_sibling_btrfs_subvolumes()
    {
        Assert.Equal(new[] { "/", "/home" }, MountInfo.Real(MountInfo.Parse(Btrfs)).Select(m => m.MountPoint));
    }

    [Fact]
    public void Real_shows_a_btrfs_top_level_instead_of_the_subvolumes_inside_it_but_keeps_root()
    {
        // /@home is reachable as /mnt/pool/@home, so it goes; / never goes.
        Assert.Equal(new[] { "/", "/mnt/pool" }, MountInfo.Real(MountInfo.Parse(BtrfsPool)).Select(m => m.MountPoint));
    }

    [Fact]
    public void Of_picks_the_longest_mount_on_a_path_boundary()
    {
        Assert.Equal("/home", MountInfo.Of("/home/ole/x", Mounts)?.MountPoint);
        Assert.Equal("/home", MountInfo.Of("/home", Mounts)?.MountPoint);
        Assert.Equal("/", MountInfo.Of("/homework", Mounts)?.MountPoint);
        Assert.Equal("/run/user/1000", MountInfo.Of("/run/user/1000/f", Mounts)?.MountPoint);
    }

    [LinuxFact]
    public void Of_picks_the_later_mount_on_a_shared_mount_point_so_automounted_shares_cannot_be_trashed()
    {
        using var sys = FakeSys();
        var mounts = MountInfo.Parse(Automount);
        Assert.Equal("nfs4", MountInfo.Of("/mnt/nas/f", mounts)?.FsType);
        Assert.False(LinuxDrives.CanTrash("/mnt/nas/f", mounts, sys.Root));
    }

    [LinuxFact]
    public void KindOf_reads_the_disk_behind_partitions_and_device_mapper()
    {
        using var sys = FakeSys();
        Assert.Equal(MediaKind.NvmeSsd, LinuxDrives.KindOf(Entry(259, 2), sys.Root));
        Assert.Equal(MediaKind.Removable, LinuxDrives.KindOf(Entry(8, 17), sys.Root));
        Assert.Equal(MediaKind.Hdd, LinuxDrives.KindOf(Entry(8, 1), sys.Root));
        Assert.Equal(MediaKind.NvmeSsd, LinuxDrives.KindOf(Entry(253, 0), sys.Root));
        Assert.Equal(MediaKind.Network, LinuxDrives.KindOf(Entry(0, 60, "nfs4"), sys.Root));
        Assert.True(LinuxDrives.IsRemovable(Entry(8, 17), sys.Root));
        Assert.False(LinuxDrives.IsRemovable(Entry(8, 1), sys.Root));
    }

    [LinuxFact]
    public void KindOf_finds_the_disk_from_the_source_when_the_device_number_is_anonymous()
    {
        using var sys = FakeSys();
        using var dev = new TempTree().File("sdc2", 0).File("sdb1", 0).Dir("disk/by-id");
        File.CreateSymbolicLink(Path.Combine(dev.Root, "disk/by-id/ata-HDD-part2"), "../../sdc2");
        var hdd = new MountEntry(1, 0, 0, 45, "/@home", "/home", "btrfs", Path.Combine(dev.Root, "disk/by-id/ata-HDD-part2"));
        var usb = new MountEntry(2, 0, 0, 46, "/", "/media/ole/stick", "btrfs", Path.Combine(dev.Root, "sdb1"));
        Assert.Equal(MediaKind.Hdd, LinuxDrives.KindOf(hdd, sys.Root));
        Assert.False(LinuxDrives.IsRemovable(hdd, sys.Root));
        Assert.Equal(MediaKind.Removable, LinuxDrives.KindOf(usb, sys.Root));
        Assert.True(LinuxDrives.IsRemovable(usb, sys.Root));
        Assert.False(LinuxDrives.CanTrash("/media/ole/stick/a", [usb], sys.Root));
        Assert.True(LinuxDrives.CanTrash("/home/a", [hdd], sys.Root));
    }

    [LinuxFact]
    public void CanTrash_refuses_removable_devices_and_network_shares()
    {
        using var sys = FakeSys();
        Assert.False(LinuxDrives.CanTrash("/media/ole/My Disk/a", Mounts, sys.Root));
        Assert.False(LinuxDrives.CanTrash("/mnt/nas/a", Mounts, sys.Root));
        Assert.True(LinuxDrives.CanTrash("/var/a", Mounts, sys.Root));
        Assert.True(LinuxDrives.CanTrash("/home/ole/a", Mounts, sys.Root));       // 0:45 has no sysfs entry
        Assert.True(LinuxDrives.CanTrash("/run/user/1000/a", Mounts, sys.Root));  // its own tmpfs mount
    }

    /// <summary>NTFS through ntfs-3g (fuseblk) on a fixed disk, and a FUSE cloud drive.</summary>
    private const string Fuse = """
        22 1 253:0 / / rw,relatime shared:1 - ext4 /dev/mapper/vg-root rw
        60 22 8:1 / /media/ole/Windows rw,nosuid,nodev,relatime shared:100 - fuseblk /dev/sda1 rw,user_id=0,group_id=0,allow_other,blksize=4096
        61 22 0:80 / /home/ole/Drive rw,nosuid,nodev,relatime shared:101 - fuse.rclone gdrive: rw,user_id=1000,group_id=1000
        """;

    [LinuxFact]
    public void CanTrash_refuses_ntfs_3g_and_other_fuse_file_systems()
    {
        using var sys = FakeSys();
        var mounts = MountInfo.Parse(Fuse);
        Assert.False(LinuxDrives.IsRemovable(mounts[1], sys.Root));
        Assert.False(LinuxDrives.CanTrash("/media/ole/Windows/a", mounts, sys.Root));
        Assert.False(LinuxDrives.CanTrash("/home/ole/Drive/a", mounts, sys.Root));
        Assert.True(LinuxDrives.CanTrash("/home/ole/a", mounts, sys.Root));
    }

    [LinuxFact]
    public void CanTrash_refuses_instead_of_throwing_when_the_mount_cant_be_found()
    {
        Assert.False(LinuxDrives.CanTrash("/home/a\0b"));
        Assert.False(UberDisk.Core.Deleting.DeleteSafety.HasRecycleBin("/home/a\0b"));
    }

    [LinuxFact]
    public void KindOf_calls_cd_and_dvd_file_systems_optical()
    {
        using var sys = FakeSys();
        Assert.Equal(MediaKind.Optical, LinuxDrives.KindOf(Entry(8, 1, "iso9660"), sys.Root));
        Assert.Equal(MediaKind.Optical, LinuxDrives.KindOf(Entry(8, 17, "udf"), sys.Root));
        Assert.False(new DriveMeta("/mnt/x", "/mnt/x", "x", MediaKind.Optical, 1, 0, true).AutoScan);
    }

    [LinuxFact]
    public void A_hung_network_share_does_not_hold_up_the_drive_list()
    {
        using var gate = new ManualResetEventSlim();
        int calls = 0;
        var sizes = new LinuxDrives.SizeReader(p =>
        {
            if (p != "/mnt/nas") return (100, 40);
            Interlocked.Increment(ref calls);
            gate.Wait(TimeSpan.FromSeconds(5));
            return (900, 300);
        }, TimeSpan.FromMilliseconds(200));
        var mounts = MountInfo.Real(Mounts);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var first = LinuxDrives.List(mounts, sizes);
            var second = LinuxDrives.List(mounts, sizes);
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
            foreach (var list in new[] { first, second })
            {
                Assert.Equal(mounts.Count, list.Count);
                Assert.Equal((false, 0L, 0L), list.Where(d => d.Root == "/mnt/nas").Select(d => (d.IsReady, d.TotalBytes, d.FreeBytes)).Single());
                Assert.Equal((true, 100L, 40L), list.Where(d => d.Root == "/").Select(d => (d.IsReady, d.TotalBytes, d.FreeBytes)).Single());
            }
            Assert.Equal(1, calls); // the second list waits on the read already running instead of starting another
        }
        finally { gate.Set(); }

        var nas = LinuxDrives.List(mounts, sizes).Single(d => d.Root == "/mnt/nas");
        Assert.Equal((true, 900L, 300L), (nas.IsReady, nas.TotalBytes, nas.FreeBytes));
        Assert.Equal(1, calls);
        Assert.True(LinuxDrives.Refresh(nas with { IsReady = false }, sizes).IsReady);
        Assert.Equal(2, calls);
    }

    [LinuxFact]
    public void LabelOf_uses_by_label_links_then_falls_back_to_the_folder_name()
    {
        using var dev = new TempTree().File("sdb1", 0).Dir("disk/by-label");
        File.CreateSymbolicLink(Path.Combine(dev.Root, @"disk/by-label/My\x20Disk"), "../../sdb1");
        var m = new MountEntry(1, 0, 8, 17, "/", "/media/ole/x", "exfat", Path.Combine(dev.Root, "sdb1"));
        Assert.Equal("My Disk", LinuxDrives.LabelOf(m, dev.Root));
        Assert.Equal("x", LinuxDrives.LabelOf(m with { Source = "/dev/none" }, dev.Root));
        Assert.Equal("Root", LinuxDrives.LabelOf(m with { MountPoint = "/", Source = "/dev/none" }, dev.Root));
    }

    [LinuxFact]
    public void PhysicalCores_counts_distinct_core_lists()
    {
        using var sys = new TempTree();
        string[] lists = ["0-1", "0-1", "2-3", "2-3"];
        for (int i = 0; i < lists.Length; i++)
        {
            var topo = Path.Combine(sys.Root, $"devices/system/cpu/cpu{i}/topology");
            Directory.CreateDirectory(topo);
            File.WriteAllText(Path.Combine(topo, "core_cpus_list"), lists[i] + "\n");
        }
        Directory.CreateDirectory(Path.Combine(sys.Root, "devices/system/cpu/cpufreq"));
        Assert.Equal(2, LinuxDrives.PhysicalCores(sys.Root));
    }

    /// <summary>
    /// A sysfs with an NVMe disk (two partitions), a removable sdb, spinning sda and sdc, and a dm-0 on nvme0n1p3.
    /// sdb1 and sdc2 are only in <c>class/block</c>, not in <c>dev/block</c>.
    /// </summary>
    private static TempTree FakeSys()
    {
        var t = new TempTree();
        string nvme = "devices/pci0/nvme/nvme0/nvme0n1", sda = "devices/pci0/ata1/sda", sdb = "devices/pci0/ata2/sdb";
        t.File($"{nvme}/nvme0n1p2/partition", 1).File($"{nvme}/nvme0n1p3/partition", 1);
        t.File($"{sdb}/sdb1/partition", 1);
        Write(t, $"{sdb}/removable", "1");
        t.File($"{sda}/sda1/partition", 1);
        Write(t, $"{sda}/removable", "0");
        Write(t, $"{sda}/queue/rotational", "1");
        string sdc = "devices/pci0/ata3/sdc";
        t.File($"{sdc}/sdc2/partition", 2);
        Write(t, $"{sdc}/queue/rotational", "1");
        t.Dir("devices/virtual/block/dm-0/slaves").Dir("dev/block");
        Link(t, "devices/virtual/block/dm-0/slaves/nvme0n1p3", $"{nvme}/nvme0n1p3");
        Link(t, "dev/block/259:2", $"{nvme}/nvme0n1p2");
        Link(t, "dev/block/8:17", $"{sdb}/sdb1");
        Link(t, "dev/block/8:1", $"{sda}/sda1");
        Link(t, "dev/block/253:0", "devices/virtual/block/dm-0");
        t.Dir("class/block");
        Link(t, "class/block/sdc2", $"{sdc}/sdc2");
        Link(t, "class/block/sdb1", $"{sdb}/sdb1");
        return t;
    }

    private static void Write(TempTree t, string rel, string text)
    {
        var p = Path.Combine(t.Root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text + "\n");
    }

    private static void Link(TempTree t, string rel, string targetRel)
    {
        var p = Path.Combine(t.Root, rel);
        Directory.CreateSymbolicLink(p, Path.GetRelativePath(Path.GetDirectoryName(p)!, Path.Combine(t.Root, targetRel)));
    }
}
