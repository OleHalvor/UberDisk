using System.Runtime.Versioning;
using UberDisk.Core.Platform.Linux;
using UberDisk.Core.Scanning;

namespace UberDisk.Core.Tests;

[SupportedOSPlatform("linux")]
public class LinuxReaderTests
{
    private static ScanOptions Opts() => new() { Reader = new LinuxDirectoryReader() };

    [LinuxFact]
    public void Sizes_are_allocated_blocks()
    {
        using var t = new TempTree().File("a", 10_000).File(".hidden", 5000).Dir("d");
        var sink = new List<RawEntry>();
        Assert.True(new LinuxDirectoryReader().TryRead(t.Root, sink));

        Assert.Equal(3, sink.Count);
        foreach (var name in new[] { "a", ".hidden" })
        {
            Assert.True(LibC.TryStat(Path.Combine(t.Root, name), out var st));
            var e = sink.Single(x => x.GetName() == name);
            Assert.False(e.IsDirectory);
            Assert.False(e.IsReparsePoint);
            Assert.Equal(st.Blocks * 512, e.AllocatedSize);
        }
        var d = sink.Single(x => x.GetName() == "d");
        Assert.True(d.IsDirectory);
        Assert.False(d.IsReparsePoint);
        Assert.Equal(0, d.AllocatedSize);
    }

    [LinuxFact]
    public void Hardlinks_counted_once()
    {
        using var t = new TempTree().File("a/f", 1 << 20).Dir("b");
        string a = Path.Combine(t.Root, "a", "f");
        LibC.Link(a, Path.Combine(t.Root, "b", "f"));
        Assert.True(LibC.TryStat(a, out var st));

        var root = ScanJob.ScanNow(t.Root, options: Opts());

        Assert.Equal(st.Blocks * 512, root.Size);
        Assert.True(root.Size >= 1 << 20);
        Assert.Equal(2, root.FileCount);
    }

    [LinuxFact]
    public void Symlinked_dir_skipped()
    {
        using var t = new TempTree().File("d/f", 10_000).File("g", 100);
        File.CreateSymbolicLink(Path.Combine(t.Root, "link"), Path.Combine(t.Root, "d"));
        File.CreateSymbolicLink(Path.Combine(t.Root, "flink"), Path.Combine(t.Root, "g"));

        var sink = new List<RawEntry>();
        Assert.True(new LinuxDirectoryReader().TryRead(t.Root, sink));
        var link = sink.Single(x => x.GetName() == "link");
        Assert.True(link.IsDirectory);
        Assert.True(link.IsReparsePoint);
        var flink = sink.Single(x => x.GetName() == "flink");
        Assert.False(flink.IsDirectory);
        Assert.True(flink.IsReparsePoint);

        var root = ScanJob.ScanNow(t.Root, options: Opts());
        Assert.DoesNotContain(root.Children!, c => c.Name == "link");
        Assert.NotNull(root.FindChildDir("d"));
        Assert.Equal(1, root.DirCount);
    }

    [LinuxFact]
    public void Mount_points_flagged()
    {
        var sink = new List<RawEntry>();
        Assert.True(new LinuxDirectoryReader().TryRead("/", sink));
        Assert.True(sink.Single(x => x.GetName() == "proc").IsReparsePoint);
        Assert.True(sink.Single(x => x.GetName() == "sys").IsReparsePoint);
        var usr = sink.Single(x => x.GetName() == "usr");
        Assert.True(usr.IsDirectory);
        Assert.False(usr.IsReparsePoint);
    }

    [LinuxFact]
    public void Symlinked_folder_uses_target_device()
    {
        // The link must live on another device than "/" to catch the bug, so prefer tmpfs /dev/shm.
        using var t = new TempTree();
        Assert.True(LibC.TryStat("/", out var rootSt));
        string dir = LibC.TryStat("/dev/shm", out var shmSt) && shmSt.Dev != rootSt.Dev ? "/dev/shm" : t.Root;
        var link = Path.Combine(dir, "uberdisk-" + Guid.NewGuid().ToString("N"));
        File.CreateSymbolicLink(link, "/");
        try
        {
            var sink = new List<RawEntry>();
            Assert.True(new LinuxDirectoryReader().TryRead(link, sink));
            var usr = sink.Single(x => x.GetName() == "usr");
            Assert.True(usr.IsDirectory);
            Assert.False(usr.IsReparsePoint);
        }
        finally
        {
            File.Delete(link);
        }
    }

    [LinuxFact]
    public void Unreadable_folder_marks_inaccessible()
    {
        if (LibC.GetUid() == 0) return;
        using var t = new TempTree().File("locked/f", 100).File("open/g", 100);
        var p = Path.Combine(t.Root, "locked");
        File.SetUnixFileMode(p, 0);
        try
        {
            Assert.False(new LinuxDirectoryReader().TryRead(p, new List<RawEntry>()));

            var root = ScanJob.ScanNow(t.Root, options: Opts());
            Assert.True(root.FindChildDir("locked")!.Inaccessible);
            Assert.False(root.FindChildDir("open")!.Inaccessible);
            Assert.Equal(1, root.FileCount);
        }
        finally
        {
            File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [LinuxFact]
    public void Missing_folder_returns_false()
    {
        using var t = new TempTree();
        Assert.False(new LinuxDirectoryReader().TryRead(Path.Combine(t.Root, "nope"), new List<RawEntry>()));
    }
}
