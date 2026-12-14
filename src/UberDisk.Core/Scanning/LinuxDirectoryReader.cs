using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.Versioning;
using UberDisk.Core.Platform.Linux;

namespace UberDisk.Core.Scanning;

/// <summary>
/// Linux reader with <c>du -x</c> semantics: sizes are allocated blocks from <c>statx</c>, folders on another
/// device (mount points, nested btrfs subvolumes) and symlinks are flagged as reparse points so the scanner
/// skips them, and a hard-linked file counts once per reader. Use one instance per scan.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxDirectoryReader : IDirectoryReader
{
    private readonly ConcurrentDictionary<(ulong, ulong), byte> _seenLinks = new();

    // IgnoreInaccessible must stay false: with it, an unreadable folder enumerates as empty instead of throwing.
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    public bool TryRead(string path, List<RawEntry> sink)
    {
        // Follow a symlinked folder: the entries live on the target's device, not the link's.
        if (!LibC.TryStat(path, out var folder, followLinks: true)) return false;
        try
        {
            // IsDirectory follows symlinks on Unix, which tells whether a link points at a folder.
            var e = new FileSystemEnumerable<(string Name, bool IsDirectory)>(path,
                (ref FileSystemEntry fe) => (fe.FileName.ToString(), fe.IsDirectory), Options);
            foreach (var (name, isDir) in e)
            {
                if (!LibC.TryStat(Path.Join(path, name), out var st)) continue;
                switch (st.Kind)
                {
                    case FileKind.Directory:
                        sink.Add(new RawEntry(name, true, 0, st.Dev != folder.Dev));
                        break;
                    case FileKind.Symlink:
                        sink.Add(new RawEntry(name, isDir, isDir ? 0 : st.Blocks * 512, true));
                        break;
                    default:
                        bool counted = st.Nlink <= 1 || _seenLinks.TryAdd((st.Dev, st.Ino), 0);
                        sink.Add(new RawEntry(name, false, counted ? st.Blocks * 512 : 0, false));
                        break;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
