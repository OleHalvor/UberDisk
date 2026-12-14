using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using UberDisk.Core.Platform.Linux;

namespace UberDisk.Core.Deleting;

/// <summary>
/// The freedesktop.org Trash (what GNOME Files, Dolphin and others use). An item on the same file system as the data
/// home goes to <c>{dataHome}/Trash</c>; elsewhere to <c>{top}/.Trash/{uid}</c> when <c>{top}/.Trash</c> is a sticky
/// directory, else to <c>{top}/.Trash-{uid}</c>. The item is moved only with <see cref="LibC.Rename"/>, which never
/// copies and never replaces anything, so nothing is ever deleted for good: if the move can't be done, the item stays.
/// Trash folders must be real directories owned by the user, so nobody else can read or empty what lands there.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FreedesktopTrash : IRecycler
{
    private const UnixFileMode Mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const int MaxNameAttempts = 10_000;

    private readonly string _dataHome;
    private readonly uint _uidNum;
    private readonly string _uid;
    private readonly Func<string, string> _topDirOf;
    private readonly Func<string, ulong> _devOf;

    /// <summary>
    /// The current user's trash: data home is <c>$XDG_DATA_HOME</c> or <c>~/.local/share</c>, top dirs are mount
    /// points from <c>/proc/self/mountinfo</c>.
    /// </summary>
    public FreedesktopTrash()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        _dataHome = !string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg)
            ? Path.TrimEndingDirectorySeparator(xdg)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        _uidNum = LibC.GetUid();
        _uid = _uidNum.ToString(CultureInfo.InvariantCulture);
        _topDirOf = p => MountInfo.Of(p, MountInfo.Read())?.MountPoint
                         ?? throw new IOException($"Cannot find the mount of '{p}'.");
        // The data home may be a symlink to where it really lives; the item itself is never followed.
        _devOf = p => LibC.TryStat(p, out var st, followLinks: p == _dataHome)
            ? st.Dev
            : throw new IOException($"Cannot read '{p}'.");
    }

    internal FreedesktopTrash(string dataHome, uint uid, Func<string, string> topDirOf, Func<string, ulong> devOf)
    {
        _dataHome = Path.TrimEndingDirectorySeparator(dataHome);
        _uidNum = uid;
        _uid = uid.ToString(CultureInfo.InvariantCulture);
        _topDirOf = topDirOf;
        _devOf = devOf;
    }

    private string HomeTrash => Path.Combine(_dataHome, "Trash");

    /// <summary>
    /// Writes <c>info/&lt;name&gt;.trashinfo</c> under a name not yet used, then renames the item to
    /// <c>files/&lt;name&gt;</c>. If the rename fails, the <c>.trashinfo</c> is removed and the error rethrown.
    /// Throws <see cref="ArgumentException"/> for a path that is, or is inside, a trash folder.
    /// </summary>
    public void Recycle(string path, bool isDirectory)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Refusing an unsafe path.", nameof(path));
        path = Path.TrimEndingDirectorySeparator(path);
        var top = _topDirOf(path);
        if (DeleteSafety.CheckPath(path, top) != DeleteBlock.None)
            throw new ArgumentException("Refusing an unsafe path.", nameof(path));
        if (IsInTrash(path, top))
            throw new ArgumentException("It's inside the Trash; empty or restore it from the file manager.", nameof(path));

        bool home = IsHome(path);
        var root = home ? EnsureHomeTrash() : EnsureTopTrash(path, top);
        var info = Encoding.UTF8.GetBytes(
            "[Trash Info]\n" +
            "Path=" + Encode(home ? path : RelativeTo(top, path)) + "\n" +
            "DeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");

        var name = Path.GetFileName(path);
        for (int i = 1; i <= MaxNameAttempts; i++)
        {
            var n = i == 1 ? name : name + "." + i.ToString(CultureInfo.InvariantCulture);
            var infoPath = Path.Combine(root, "info", n + ".trashinfo");
            var dest = Path.Combine(root, "files", n);
            if (!TryCreateInfo(infoPath, info)) continue;
            if (Exists(dest))
            {
                File.Delete(infoPath);
                continue;
            }
            try
            {
                LibC.Rename(path, dest);
                return;
            }
            catch
            {
                File.Delete(infoPath);
                if (Exists(dest) && Exists(path)) continue; // someone took the name meanwhile
                throw;
            }
        }
        throw new IOException($"Cannot find a free name for '{name}' in the Trash.");
    }

    /// <summary>
    /// The folder holding <c>files/</c> and <c>info/</c> that <see cref="Recycle"/> would use for
    /// <paramref name="path"/>, created when missing. Throws <see cref="IOException"/> when no usable trash exists.
    /// </summary>
    public string TrashRootFor(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        return IsHome(path) ? EnsureHomeTrash() : EnsureTopTrash(path, _topDirOf(path));
    }

    /// <summary>The trash folders (holding <c>files/</c> and <c>info/</c>) that exist inside <paramref name="mountPoint"/>.</summary>
    public IReadOnlyList<string> TrashRootsUnder(string mountPoint)
    {
        var mp = Path.TrimEndingDirectorySeparator(mountPoint);
        var list = new List<string>();
        foreach (var root in new[] { HomeTrash, Path.Combine(mp, ".Trash", _uid), Path.Combine(mp, ".Trash-" + _uid) })
            if (IsInside(root, mp) && Directory.Exists(root)) list.Add(root);
        return list;
    }

    /// <summary>True for <c>{dataHome}/Trash</c> and for <c>.Trash</c> and <c>.Trash-{uid}</c> directly in a top dir.</summary>
    public bool IsTrashFolder(string fullPath)
    {
        var p = Path.TrimEndingDirectorySeparator(fullPath);
        if (p == HomeTrash) return true;
        var name = Path.GetFileName(p);
        if (name != ".Trash" && name != ".Trash-" + _uid) return false;
        var parent = Path.GetDirectoryName(p);
        return parent != null && Path.TrimEndingDirectorySeparator(_topDirOf(parent)) == parent;
    }

    private bool IsHome(string path) => _devOf(path) == _devOf(_dataHome);

    /// <summary>True when <paramref name="path"/> is, or is inside, the home trash or a trash folder in <paramref name="top"/>.</summary>
    private bool IsInTrash(string path, string top)
    {
        var t = Path.TrimEndingDirectorySeparator(top);
        foreach (var root in new[] { HomeTrash, Path.Combine(t, ".Trash"), Path.Combine(t, ".Trash-" + _uid) })
            if (path == root || IsInside(path, root)) return true;
        return false;
    }

    private string EnsureHomeTrash()
    {
        var root = HomeTrash;
        Guard(root, () =>
        {
            if (!EnsureOwnDir(root)) throw new IOException($"'{root}' is not a folder of yours.");
            EnsureSubDirs(root);
        });
        return root;
    }

    private string EnsureTopTrash(string path, string top)
    {
        var dotTrash = Path.Combine(top, ".Trash");
        if (LibC.TryStat(dotTrash, out var st) && st.Kind == FileKind.Directory
            && File.GetUnixFileMode(dotTrash).HasFlag(UnixFileMode.StickyBit))
        {
            var mine = Path.Combine(dotTrash, _uid);
            try
            {
                if (EnsureOwnDir(mine))
                {
                    EnsureSubDirs(mine);
                    return mine;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // fall back to .Trash-{uid}
            }
        }

        var root = Path.Combine(top, ".Trash-" + _uid);
        Guard(root, () =>
        {
            if (!EnsureOwnDir(root)) throw new IOException($"'{root}' is not a folder of yours.");
            EnsureSubDirs(root);
        });
        return root;
    }

    private void EnsureSubDirs(string root)
    {
        foreach (var sub in new[] { "files", "info" })
        {
            var dir = Path.Combine(root, sub);
            if (!EnsureOwnDir(dir)) throw new IOException($"'{dir}' is not a folder of yours.");
        }
    }

    /// <summary>
    /// Creates <paramref name="dir"/> with mode 0700 when missing; false when it is anything but a real directory
    /// owned by the user.
    /// </summary>
    private bool EnsureOwnDir(string dir)
    {
        if (!LibC.TryStat(dir, out _)) Directory.CreateDirectory(dir, Mode0700);
        return LibC.TryStat(dir, out var st) && st.Kind == FileKind.Directory && st.Uid == _uidNum;
    }

    private static void Guard(string root, Action create)
    {
        try
        {
            create();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"There is no usable Trash at '{root}': {e.Message}", e);
        }
    }

    /// <summary>Creates the file only if it doesn't exist yet; false when it does.</summary>
    private static bool TryCreateInfo(string infoPath, byte[] content)
    {
        FileStream fs;
        try
        {
            fs = new FileStream(infoPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
        catch (IOException) when (Exists(infoPath))
        {
            return false;
        }
        try
        {
            using (fs) fs.Write(content);
        }
        catch
        {
            File.Delete(infoPath);
            throw;
        }
        return true;
    }

    private static bool Exists(string path) => LibC.TryStat(path, out _);

    private static string RelativeTo(string top, string path)
    {
        var t = Path.TrimEndingDirectorySeparator(top);
        return t == "/" ? path[1..] : path[(t.Length + 1)..];
    }

    private static bool IsInside(string path, string dir) =>
        dir == "/" || path.StartsWith(dir + "/", StringComparison.Ordinal);

    /// <summary>Percent-encodes the UTF-8 bytes, keeping <c>/</c> and RFC 3986 unreserved characters.</summary>
    private static string Encode(string path)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.' or '_' or '~' or '/')
                sb.Append(c);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
