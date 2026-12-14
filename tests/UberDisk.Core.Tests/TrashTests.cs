using System.Globalization;
using System.Runtime.Versioning;
using UberDisk.Core.Deleting;
using UberDisk.Core.Platform.Linux;

namespace UberDisk.Core.Tests;

[SupportedOSPlatform("linux")]
public class TrashTests
{
    private const UnixFileMode Mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Mode0555 = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead
        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private static readonly uint Uid = LibC.GetUid();

    /// <summary>A trash whose data home is {root}/data, with every path on one device and {root} as the top dir.</summary>
    private static (FreedesktopTrash Trash, string Home) HomeTrash(TempTree t, uint? uid = null)
    {
        var data = Path.Combine(t.Root, "data");
        Directory.CreateDirectory(data);
        return (new FreedesktopTrash(data, uid ?? Uid, _ => t.Root, _ => 1), Path.Combine(data, "Trash"));
    }

    /// <summary>A trash whose data home is on another device than {root}/top, the item's top dir.</summary>
    private static (FreedesktopTrash Trash, string Top) TopTrash(TempTree t, uint? uid = null)
    {
        var data = Path.Combine(t.Root, "data");
        var top = Path.Combine(t.Root, "top");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(top);
        var trash = new FreedesktopTrash(data, uid ?? Uid, _ => top, p => p.StartsWith(data, StringComparison.Ordinal) ? 1ul : 2ul);
        return (trash, top);
    }

    private static void MakeStickyWorldWritable(string dir) =>
        File.SetUnixFileMode(dir, UnixFileMode.StickyBit | Mode0700 | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
            | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

    /// <summary>Every entry below <paramref name="dir"/>, relative, sorted.</summary>
    private static string[] Entries(string dir) =>
        Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .Select(e => Path.GetRelativePath(dir, e)).Order(StringComparer.Ordinal).ToArray();

    private static Dictionary<string, string> Info(string file) =>
        File.ReadAllLines(file).Skip(1).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);

    [LinuxFact]
    public void Moves_file_into_home_trash_and_writes_info()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);
        var item = Path.Combine(t.Root, "a.txt");
        File.WriteAllText(item, "hello");

        trash.Recycle(item, false);

        Assert.False(File.Exists(item));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(home, "files", "a.txt")));
        var infoFile = Path.Combine(home, "info", "a.txt.trashinfo");
        var text = File.ReadAllText(infoFile);
        Assert.StartsWith("[Trash Info]\nPath=", text);
        Assert.DoesNotContain("\r", text);
        Assert.NotEqual(0xEF, File.ReadAllBytes(infoFile)[0]);
        var info = Info(infoFile);
        Assert.Equal(item, info["Path"]);
        var when = DateTime.ParseExact(info["DeletionDate"], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        Assert.True(Math.Abs((DateTime.Now - when).TotalMinutes) < 1);
    }

    [LinuxFact]
    public void Moves_folder_with_contents()
    {
        using var t = new TempTree().File("d/sub/b.bin", 100).File("d/c.txt", 10);
        var (trash, home) = HomeTrash(t);
        var item = Path.Combine(t.Root, "d");

        trash.Recycle(item, true);

        Assert.False(Directory.Exists(item));
        Assert.Equal(100, new FileInfo(Path.Combine(home, "files", "d", "sub", "b.bin")).Length);
        Assert.Equal(10, new FileInfo(Path.Combine(home, "files", "d", "c.txt")).Length);
        Assert.Equal(item, Info(Path.Combine(home, "info", "d.trashinfo"))["Path"]);
    }

    [LinuxFact]
    public void Same_name_twice_gets_unique_names()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);
        var item = Path.Combine(t.Root, "a.txt");

        File.WriteAllText(item, "first");
        trash.Recycle(item, false);
        File.WriteAllText(item, "second");
        trash.Recycle(item, false);

        Assert.False(File.Exists(item));
        Assert.Equal("first", File.ReadAllText(Path.Combine(home, "files", "a.txt")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(home, "files", "a.txt.2")));
        Assert.Equal(item, Info(Path.Combine(home, "info", "a.txt.trashinfo"))["Path"]);
        Assert.Equal(item, Info(Path.Combine(home, "info", "a.txt.2.trashinfo"))["Path"]);
    }

    [LinuxFact]
    public void A_name_taken_in_files_without_info_is_skipped()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);
        Directory.CreateDirectory(Path.Combine(home, "files"));
        File.WriteAllText(Path.Combine(home, "files", "a.txt"), "orphan");
        var item = Path.Combine(t.Root, "a.txt");
        File.WriteAllText(item, "new");

        trash.Recycle(item, false);

        Assert.Equal("orphan", File.ReadAllText(Path.Combine(home, "files", "a.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(home, "files", "a.txt.2")));
        Assert.Equal(["a.txt.2.trashinfo"], Directory.GetFiles(Path.Combine(home, "info")).Select(Path.GetFileName));
    }

    [LinuxFact]
    public void Odd_names_are_percent_encoded()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);
        var item = Path.Combine(t.Root, "a b%cü.txt");
        File.WriteAllText(item, "x");

        trash.Recycle(item, false);

        Assert.True(File.Exists(Path.Combine(home, "files", "a b%cü.txt")));
        Assert.Equal(t.Root + "/a%20b%25c%C3%BC.txt", Info(Path.Combine(home, "info", "a b%cü.txt.trashinfo"))["Path"]);

        var bad = Path.Combine(t.Root, "bad\nname");
        File.WriteAllText(bad, "y");
        Assert.Throws<ArgumentException>(() => trash.Recycle(bad, false));
        Assert.True(File.Exists(bad));
        Assert.Single(Directory.GetFiles(Path.Combine(home, "info")));
    }

    [LinuxFact]
    public void Other_filesystem_uses_topdir_trash()
    {
        using var t = new TempTree();
        var (trash, top) = TopTrash(t);
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "x");

        trash.Recycle(item, false);

        var root = Path.Combine(top, ".Trash-" + Uid);
        Assert.False(File.Exists(item));
        Assert.True(File.Exists(Path.Combine(root, "files", "x")));
        Assert.Equal(Mode0700, File.GetUnixFileMode(root));
        Assert.Equal("x", Info(Path.Combine(root, "info", "x.trashinfo"))["Path"]);
        Assert.False(Directory.Exists(Path.Combine(t.Root, "data", "Trash")));
    }

    [LinuxFact]
    public void Sticky_dot_Trash_is_preferred()
    {
        using var t = new TempTree();
        var (trash, top) = TopTrash(t);
        var dotTrash = Path.Combine(top, ".Trash");
        Directory.CreateDirectory(dotTrash);
        MakeStickyWorldWritable(dotTrash);
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "x");

        trash.Recycle(item, false);

        var root = Path.Combine(dotTrash, Uid.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(root, trash.TrashRootFor(item));
        Assert.True(File.Exists(Path.Combine(root, "files", "x")));
        Assert.Equal("x", Info(Path.Combine(root, "info", "x.trashinfo"))["Path"]);
        Assert.False(Directory.Exists(Path.Combine(top, ".Trash-" + Uid)));
    }

    [LinuxFact]
    public void Dot_Trash_without_sticky_bit_or_as_symlink_is_not_used()
    {
        using var t = new TempTree().Dir("elsewhere");
        var (trash, top) = TopTrash(t);
        var dotTrash = Path.Combine(top, ".Trash");
        var target = Path.Combine(t.Root, "elsewhere");
        File.SetUnixFileMode(target, UnixFileMode.StickyBit | Mode0700);
        File.CreateSymbolicLink(dotTrash, target);
        var item = Path.Combine(top, "x");

        Assert.Equal(Path.Combine(top, ".Trash-" + Uid), trash.TrashRootFor(item));

        File.Delete(dotTrash);
        Directory.CreateDirectory(dotTrash);
        Assert.Equal(Path.Combine(top, ".Trash-" + Uid), trash.TrashRootFor(item));
    }

    [LinuxFact]
    public void Symlinked_Trash_dash_uid_is_refused()
    {
        using var t = new TempTree().Dir("elsewhere");
        var (trash, top) = TopTrash(t);
        File.CreateSymbolicLink(Path.Combine(top, ".Trash-" + Uid), Path.Combine(t.Root, "elsewhere"));
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "x");

        Assert.Throws<IOException>(() => trash.Recycle(item, false));
        Assert.True(File.Exists(item));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(t.Root, "elsewhere")));
    }

    [LinuxFact]
    public void Unwritable_topdir_refuses_and_leaves_item()
    {
        if (LibC.GetUid() == 0) return; // root can write anywhere
        using var t = new TempTree();
        var (trash, top) = TopTrash(t);
        var item = Path.Combine(top, "sub", "item");
        Directory.CreateDirectory(Path.GetDirectoryName(item)!);
        File.WriteAllText(item, "keep");
        File.SetUnixFileMode(top, Mode0555);
        try
        {
            Assert.Throws<IOException>(() => trash.Recycle(item, false));
            Assert.Equal("keep", File.ReadAllText(item));
            Assert.Empty(Directory.GetFiles(t.Root, "*.trashinfo", SearchOption.AllDirectories));
        }
        finally
        {
            File.SetUnixFileMode(top, Mode0700);
        }
    }

    [LinuxFact]
    public void Items_inside_the_home_Trash_are_refused()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);
        var x = Path.Combine(t.Root, "x");
        File.WriteAllText(x, "x");
        trash.Recycle(x, false);
        var before = Entries(home);

        foreach (var p in new[] { home, home + "/", Path.Combine(home, "info"), Path.Combine(home, "files"), Path.Combine(home, "files", "x") })
        {
            var e = Assert.Throws<ArgumentException>(() => trash.Recycle(p, Directory.Exists(p)));
            Assert.Contains("It's inside the Trash; empty or restore it from the file manager.", e.Message);
            Assert.True(Path.Exists(p));
        }
        Assert.Equal(before, Entries(home));
        Assert.Equal("x", File.ReadAllText(Path.Combine(home, "files", "x")));
    }

    [LinuxFact]
    public void Items_inside_a_topdir_Trash_are_refused()
    {
        using var t = new TempTree();
        var (trash, top) = TopTrash(t);
        var y = Path.Combine(top, "y");
        File.WriteAllText(y, "y");
        trash.Recycle(y, false);
        var dotTrash = Path.Combine(top, ".Trash");
        Directory.CreateDirectory(Path.Combine(dotTrash, "other"));
        var before = Entries(top);

        var root = Path.Combine(top, ".Trash-" + Uid);
        foreach (var p in new[] { root, Path.Combine(root, "files", "y"), Path.Combine(root, "info"), dotTrash, Path.Combine(dotTrash, "other") })
        {
            Assert.Throws<ArgumentException>(() => trash.Recycle(p, Directory.Exists(p)));
            Assert.True(Path.Exists(p));
        }
        Assert.Equal(before, Entries(top));

        var lookalike = Path.Combine(top, ".Trash-" + Uid + "x");
        File.WriteAllText(lookalike, "z");
        trash.Recycle(lookalike, false);
        Assert.True(File.Exists(Path.Combine(root, "files", ".Trash-" + Uid + "x")));
    }

    [LinuxFact]
    public void Home_trash_owned_by_someone_else_is_refused()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t, Uid + 1); // the Trash we make is owned by Uid, not by the trash's user
        Directory.CreateDirectory(home);
        var item = Path.Combine(t.Root, "a.txt");
        File.WriteAllText(item, "keep");

        Assert.Throws<IOException>(() => trash.Recycle(item, false));

        Assert.Equal("keep", File.ReadAllText(item));
        Assert.Empty(Directory.GetFiles(t.Root, "*.trashinfo", SearchOption.AllDirectories));
    }

    [LinuxFact]
    public void Trash_dash_uid_owned_by_someone_else_is_refused()
    {
        using var t = new TempTree();
        uint other = Uid + 1;
        var (trash, top) = TopTrash(t, other);
        var root = Path.Combine(top, ".Trash-" + other);
        Directory.CreateDirectory(root);
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "keep");

        Assert.Throws<IOException>(() => trash.Recycle(item, false));

        Assert.Equal("keep", File.ReadAllText(item));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [LinuxFact]
    public void Dot_Trash_uid_owned_by_someone_else_is_not_used()
    {
        using var t = new TempTree();
        uint other = Uid + 1;
        var (trash, top) = TopTrash(t, other);
        var dotTrash = Path.Combine(top, ".Trash");
        Directory.CreateDirectory(dotTrash);
        MakeStickyWorldWritable(dotTrash);
        var mine = Path.Combine(dotTrash, other.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(mine);
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "keep");

        // Falls back to .Trash-{uid}, which is refused too because this process can't create it as that user.
        var e = Assert.Throws<IOException>(() => trash.Recycle(item, false));

        Assert.Contains(Path.Combine(top, ".Trash-" + other), e.Message);
        Assert.Equal("keep", File.ReadAllText(item));
        Assert.Empty(Directory.EnumerateFileSystemEntries(mine));
    }

    [LinuxFact]
    public void Failed_rename_removes_info()
    {
        using var t = new TempTree();
        var (trash, home) = HomeTrash(t);

        Assert.Throws<IOException>(() => trash.Recycle(Path.Combine(t.Root, "missing"), false));

        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(home, "info")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(home, "files")));
    }

    [LinuxFact]
    public void Trash_roots_and_folders_are_recognised()
    {
        using var t = new TempTree();
        var (trash, top) = TopTrash(t);
        var item = Path.Combine(top, "x");
        File.WriteAllText(item, "x");
        trash.Recycle(item, false);

        Assert.Equal([Path.Combine(top, ".Trash-" + Uid)], trash.TrashRootsUnder(top));
        Assert.Empty(trash.TrashRootsUnder(Path.Combine(t.Root, "data")));
        Assert.True(trash.IsTrashFolder(Path.Combine(top, ".Trash-" + Uid)));
        Assert.True(trash.IsTrashFolder(Path.Combine(top, ".Trash")));
        Assert.True(trash.IsTrashFolder(Path.Combine(t.Root, "data", "Trash")));
        Assert.False(trash.IsTrashFolder(Path.Combine(top, "sub", ".Trash")));
        Assert.False(trash.IsTrashFolder(Path.Combine(top, ".Trash-" + (Uid + 1))));
        Assert.False(trash.IsTrashFolder(Path.Combine(top, "x")));
    }

    [Fact]
    public void Default_recycler_matches_platform()
    {
        if (OperatingSystem.IsWindows()) Assert.IsType<ShellRecycler>(Recyclers.CreateDefault(IntPtr.Zero));
        else if (OperatingSystem.IsLinux()) Assert.IsType<FreedesktopTrash>(Recyclers.CreateDefault(IntPtr.Zero));
        else Assert.Throws<PlatformNotSupportedException>(() => Recyclers.CreateDefault(IntPtr.Zero));
    }
}
