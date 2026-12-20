using System.Diagnostics;
using System.Runtime.Versioning;
using UberDisk.Core.Platform.Linux;

namespace UberDisk.Core.Tests;

[SupportedOSPlatform("linux")]
public class LibCTests
{
    [LinuxFact]
    public void TryStat_file()
    {
        using var t = new TempTree().File("a", 10_000);
        Assert.True(LibC.TryStat(Path.Combine(t.Root, "a"), out var st));
        Assert.Equal(FileKind.File, st.Kind);
        Assert.Equal(10_000, st.Size);
        Assert.True(st.Blocks * 512 >= 10_000);
        Assert.Equal(1u, st.Nlink);
        Assert.NotEqual(0ul, st.Ino);
    }

    [LinuxFact]
    public void TryStat_matches_coreutils_stat()
    {
        using var t = new TempTree().File("a", 10_000);
        var p = Path.Combine(t.Root, "a");
        Assert.True(LibC.TryStat(p, out var st));
        var f = Stat(p, "%i %d %h %b %s %W").Split(' ');
        Assert.Equal(ulong.Parse(f[0]), st.Ino);
        Assert.Equal(ulong.Parse(f[1]), st.Dev);
        Assert.Equal(uint.Parse(f[2]), st.Nlink);
        Assert.Equal(long.Parse(f[3]), st.Blocks);
        Assert.Equal(long.Parse(f[4]), st.Size);
        long birth = long.Parse(f[5]);
        if (birth == 0) Assert.Equal(0, st.BirthTicks);
        else Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(birth).UtcTicks, st.BirthTicks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
    }

    [LinuxFact]
    public void TryStat_reports_owner()
    {
        using var t = new TempTree().File("a", 1);
        Assert.True(LibC.TryStat(Path.Combine(t.Root, "a"), out var st));
        Assert.Equal(LibC.GetUid(), st.Uid);
    }

    [LinuxFact]
    public void TryStat_directory()
    {
        using var t = new TempTree().Dir("d");
        Assert.True(LibC.TryStat(Path.Combine(t.Root, "d"), out var st));
        Assert.Equal(FileKind.Directory, st.Kind);
    }

    [LinuxFact]
    public void TryStat_hardlink()
    {
        using var t = new TempTree().File("a", 100);
        string a = Path.Combine(t.Root, "a"), b = Path.Combine(t.Root, "b");
        LibC.Link(a, b);
        Assert.True(LibC.TryStat(a, out var sa));
        Assert.True(LibC.TryStat(b, out var sb));
        Assert.Equal(2u, sa.Nlink);
        Assert.Equal(2u, sb.Nlink);
        Assert.Equal((sa.Dev, sa.Ino), (sb.Dev, sb.Ino));
    }

    [LinuxFact]
    public void TryStat_symlink_not_followed()
    {
        using var t = new TempTree().Dir("d");
        var l = Path.Combine(t.Root, "l");
        File.CreateSymbolicLink(l, Path.Combine(t.Root, "d"));
        Assert.True(LibC.TryStat(l, out var st));
        Assert.Equal(FileKind.Symlink, st.Kind);
    }

    [LinuxFact]
    public void TryStat_symlink_followed()
    {
        using var t = new TempTree().Dir("d");
        var l = Path.Combine(t.Root, "l");
        File.CreateSymbolicLink(l, Path.Combine(t.Root, "d"));
        Assert.True(LibC.TryStat(l, out var st, followLinks: true));
        Assert.Equal(FileKind.Directory, st.Kind);
        Assert.True(LibC.TryStat(Path.Combine(t.Root, "d"), out var dst));
        Assert.Equal(dst.Ino, st.Ino);
    }

    [LinuxFact]
    public void TryStat_sparse()
    {
        using var t = new TempTree();
        var p = Path.Combine(t.Root, "sparse");
        using (var fs = new FileStream(p, FileMode.CreateNew)) fs.SetLength(1L << 30);
        Assert.True(LibC.TryStat(p, out var st));
        Assert.Equal(1L << 30, st.Size);
        Assert.True(st.Blocks * 512 < 1L << 20);
    }

    [LinuxFact]
    public void Rename_moves_and_missing_source_throws_IOException()
    {
        using var t = new TempTree().File("a", 10);
        string a = Path.Combine(t.Root, "a"), b = Path.Combine(t.Root, "b");
        LibC.Rename(a, b);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
        var ex = Assert.Throws<IOException>(() => LibC.Rename(a, Path.Combine(t.Root, "c")));
        Assert.Contains(a, ex.Message);
    }

    [LinuxFact]
    public void Rename_onto_existing_file_throws_and_keeps_both()
    {
        using var t = new TempTree();
        string a = Path.Combine(t.Root, "a"), b = Path.Combine(t.Root, "b");
        File.WriteAllText(a, "source");
        File.WriteAllText(b, "existing");
        var ex = Assert.Throws<IOException>(() => LibC.Rename(a, b));
        Assert.Contains("already exists", ex.Message);
        Assert.Contains(a, ex.Message);
        Assert.Contains(b, ex.Message);
        Assert.Equal("source", File.ReadAllText(a));
        Assert.Equal("existing", File.ReadAllText(b));
    }

    [LinuxFact]
    public void Rename_onto_existing_empty_directory_throws_and_keeps_both()
    {
        using var t = new TempTree().Dir("a").Dir("b");
        string a = Path.Combine(t.Root, "a"), b = Path.Combine(t.Root, "b");
        File.WriteAllText(Path.Combine(a, "inside"), "x");
        var ex = Assert.Throws<IOException>(() => LibC.Rename(a, b));
        Assert.Contains("already exists", ex.Message);
        Assert.Equal("x", File.ReadAllText(Path.Combine(a, "inside")));
        Assert.True(Directory.Exists(b));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    [LinuxFact]
    public void Rename_across_file_systems_says_another_drive()
    {
        const string shm = "/dev/shm";
        using var t = new TempTree().File("a", 10);
        var a = Path.Combine(t.Root, "a");
        if (!LibC.TryStat(shm, out var shmSt) || !LibC.TryStat(t.Root, out var tmpSt) || shmSt.Dev == tmpSt.Dev) return;
        var to = Path.Combine(shm, "uberdisk-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ex = Assert.Throws<IOException>(() => LibC.Rename(a, to));
            Assert.Contains("is on another drive", ex.Message);
            Assert.True(File.Exists(a));
        }
        finally
        {
            File.Delete(to);
        }
    }

    [LinuxFact]
    public void TryStat_missing()
    {
        using var t = new TempTree();
        Assert.False(LibC.TryStat(Path.Combine(t.Root, "nope"), out _));
    }

    [LinuxFact]
    public void GetUid_matches_id()
    {
        var psi = new ProcessStartInfo("id", "-u") { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert.Equal(uint.Parse(s), LibC.GetUid());
    }

    private static string Stat(string path, string format)
    {
        var psi = new ProcessStartInfo("stat") { RedirectStandardOutput = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(format);
        psi.ArgumentList.Add(path);
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return s;
    }
}
