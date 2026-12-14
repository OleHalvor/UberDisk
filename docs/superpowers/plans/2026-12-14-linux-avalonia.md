# UberDisk on Linux (Avalonia) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A cross-platform Avalonia UI for UberDisk that runs on Ubuntu with full WPF parity except the updater. The
Linux disk and trash support lives in Core. The WPF app stays as it is.

**Architecture:**
- **Core:** gains Linux implementations next to the existing Windows ones:
  - libc/statx interop
  - mountinfo and sysfs drive listing
  - a statx directory reader with `du -x` semantics
  - a freedesktop Trash recycler
  - Linux delete-safety rules

  The OS is chosen at the existing static entry points (`DriveMeta.List`, `DirectoryReaders.CreateDefault`,
  `DeleteSafety.*`, new `Recyclers.CreateDefault`), with `OperatingSystem.IsLinux()` branches. This replaces the
  spec's "interfaces chosen at startup" idea, because it leaves every Windows line untouched. Linux code goes in
  new files.
- **Rendering:** `SunburstPainter` and `TiledRaster` move into a shared `UberDisk.Render` library.
- **UI:** a new `UberDisk.Avalonia` app ports the WPF UI file by file.

**Tech Stack:** .NET 10, C#, Avalonia 12.2.1 (Desktop + Themes.Fluent), SkiaSharp 3.119.4, xunit, libc P/Invoke
(`statx`, `rename`, `link`, `getuid`).

**Spec:** `docs/superpowers/specs/2026-12-14-linux-avalonia-design.md`

## Global Constraints

- All projects target `net10.0` (WPF: `net10.0-windows`). Avalonia packages `12.2.1`. SkiaSharp `3.119.4`.
- **Never delete permanently on Linux.** The trash move is libc `rename(2)` only, never `File.Move` or
  `Directory.Move` (`File.Move` copies across filesystems), and never copy-then-delete or unlink.
- **Windows behaviour unchanged.** Existing Windows code paths stay textually the same. New behaviour goes behind
  `OperatingSystem.IsLinux()` or into new files. `PathCompare` returns `OrdinalIgnoreCase` on Windows.
- **Linux-only tests** use `[LinuxFact]`, which is skipped off Linux.
- **Fonts and icons:**
  - Inter (SIL OFL) and Fluent UI System Icons (MIT) are bundled in the Avalonia app and used on every OS.
  - WPF keeps Segoe.
  - Licence files go next to the fonts.
- **Paths:** settings in `Environment.SpecialFolder.ApplicationData/UberDisk/settings.ini`, crash log in
  `LocalApplicationData/UberDisk/crash.log` (on Linux, `~/.config/...` and `~/.local/share/...`).
- **Delete on Linux:**
  - Refused on network filesystems and on devices with sysfs `removable=1`.
  - Path limit is 4096.
  - Identity is kind + `dev:ino` + birth time.
  - A folder with any mount point inside is refused (`ContainsLink`).
- **Messages on Linux** say "Trash" and "file manager" instead of "Recycle Bin" and "Explorer".
- **Run command:** `dotnet run --project src/UberDisk.Avalonia -c Release`. The SDK is in `~/.dotnet` (Task 1), so
  prefix commands with `export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH`.
- **No updater, no packaging.** The Avalonia app's version label opens
  `https://github.com/OleHalvor/UberDisk/releases`.
- **Commits:** no Co-authored-by trailer.

## Review Focus

1. **A mount with no usable trash** (e.g. root-owned `/boot/efi`, where `.Trash-$uid` can't be created): delete is
   refused with a message and the item stays where it was. *Test in Task 6.*
2. **Odd file names** (space, `%`, non-ASCII, newline): `.trashinfo` `Path=` is percent-encoded, and the Files app
   can restore the item to the right place. *Test in Task 6.*
3. **The same name trashed twice:** the second gets a unique name, and nothing in the trash is overwritten.
   *Test in Task 6.*
4. **A folder the user can't read** (mode 000) during a scan: the node is marked inaccessible, and the scan
   finishes without throwing. *Test in Task 4.*
5. **Mount points with escaped characters** in mountinfo (`\040` for a space, e.g. `/media/ole/My Disk`): decoded
   correctly, and the card and scan path work. *Test in Task 5.*

---

### Task 1: Toolchain and .NET 10 retarget

**Files:**
- Modify: every `*.csproj` (`src/UberDisk.App`, `src/UberDisk.Core`, `tests/UberDisk.Core.Tests`, `tools/Bench`,
  `tools/Preview`): `TargetFramework` net8.0 → net10.0 (WPF → `net10.0-windows`)
- Modify: `README.md` (".NET 8 SDK" → ".NET 10 SDK", "targets .NET 8" → "targets .NET 10")
- Modify: `src/UberDisk.App/UberDisk.App.csproj` comment "Runs on .NET 8 or any newer runtime" → .NET 10

- [ ] **Step 1: Install the SDK without sudo.** There's no passwordless sudo here.

  Run: `curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0 --install-dir ~/.dotnet`.

  Expected: `~/.dotnet/dotnet --version` prints `10.0.x`.
- [ ] **Step 2: Retarget the csproj files and README wording.** If the old test SDK packages fail on net10.0,
  bump `Microsoft.NET.Test.Sdk`, `xunit` and `xunit.runner.visualstudio` to their latest 2.x-compatible versions.
- [ ] **Step 3: Build and test.**

  Run: `dotnet build UberDisk.sln -c Release && dotnet test -c Release`.

  Expected: build succeeds, WPF included via `EnableWindowsTargeting`. Note any existing test that fails on
  Linux, with the reason. Failures caused by path case get fixed in Task 2; report any others before going on.
- [ ] **Step 4: Commit** `Retarget all projects to .NET 10`

### Task 2: Path comparison and the LinuxFact test attribute

**Files:**
- Create: `src/UberDisk.Core/Platform/PathCompare.cs`
- Create: `tests/UberDisk.Core.Tests/LinuxFactAttribute.cs`
- Modify:
  - `src/UberDisk.Core/Model/Node.cs:131` (`FindChildDir`)
  - `src/UberDisk.Core/Scanning/ParallelScanner.cs:229`
  - `src/UberDisk.Core/Viz/Navigator.cs:49`
  - `src/UberDisk.Core/Viz/SunburstLayout.cs:147`
  - `src/UberDisk.Core/Drives/ScanCoordinator.cs:83,124,199`
  - `src/UberDisk.Core/Duplicates/DuplicateFinder.cs:56,173,206,250,364`

  Leave alone: `DemoDisk`, `Updater`, and the `Node.cs:196` sort tie-break.
- Test: `tests/UberDisk.Core.Tests/PathCompareTests.cs`

**Interfaces:**
- Produces:
  - `public static class PathCompare { public static StringComparer Comparer { get; } public static StringComparison Comparison { get; } }`.
    `OrdinalIgnoreCase` on Windows, `Ordinal` elsewhere.
  - `public sealed class LinuxFactAttribute : FactAttribute`. It sets `Skip = "Linux only"` when
    `!OperatingSystem.IsLinux()`.

- [ ] **Step 1: Write the failing tests**

```csharp
[LinuxFact] public void FindChildDir_is_case_sensitive_on_linux() {
    var root = new DirNode("/r", null); var a = new DirNode("Photos", root); var b = new DirNode("photos", root);
    root.PublishChildren(new Node[] { a, b });
    Assert.Same(b, root.FindChildDir("photos")); Assert.Same(a, root.FindChildDir("Photos")); }
[LinuxFact] public void HashCache_keeps_paths_differing_only_in_case_apart() {
    var c = new HashCache(); c.Put("/x/A", 1, 1, "q", null); c.Put("/x/a", 1, 1, "Q", null);
    Assert.Equal("q", c.Get("/x/A", 1, 1)!.Quick); Assert.Equal("Q", c.Get("/x/a", 1, 1)!.Quick); }
```

- [ ] **Step 2: Run and confirm FAIL.** Run: `dotnet test --filter PathCompareTests`. Expected: both fail.
- [ ] **Step 3: Implement `PathCompare` and swap each listed `OrdinalIgnoreCase` for it.**
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Commit** `Core: case-sensitive path comparison off Windows`

### Task 3: libc interop (statx, rename, link, getuid)

**Files:**
- Create: `src/UberDisk.Core/Platform/Linux/LibC.cs`
- Test: `tests/UberDisk.Core.Tests/LibCTests.cs`

**Interfaces:**
- Produces (namespace `UberDisk.Core.Platform.Linux`, `[SupportedOSPlatform("linux")]`):
  - `public enum FileKind { Other, File, Directory, Symlink }`
  - `public readonly record struct FileStat(ulong Dev, ulong Ino, uint Nlink, long Blocks, FileKind Kind, long Size, long BirthTicks)`.
    `Dev = makedev(stx_dev_major, stx_dev_minor)`. `BirthTicks` is 0 when `STATX_BTIME` isn't returned.
  - `public static class LibC`:
    - `bool TryStat(string path, out FileStat st)`: `statx(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, STATX_BASIC_STATS|STATX_BTIME, &buf)`.
    - `void Rename(string from, string to)`: `rename(2)`. On failure throws `IOException` with the errno text, and
      for `EXDEV` the message "is on another drive".
    - `void Link(string existing, string newPath)`: `link(2)`, for tests.
    - `uint GetUid()`

  `statx` struct layout is the same on all Linux architectures. Use `[LibraryImport("libc", SetLastError = true)]`
  and UTF-8 marshalling.

- [ ] **Step 1: Write the failing tests** (`[LinuxFact]`)
  - `TryStat_file`: a 10 000-byte file gives `Kind == File`, `Size == 10000`, `Blocks*512 >= 10000`,
    `Nlink == 1`, `Ino != 0`.
  - `TryStat_hardlink`: after `LibC.Link(a, b)`, both report `Nlink == 2` and the same `(Dev, Ino)`.
  - `TryStat_symlink_not_followed`: `File.CreateSymbolicLink(l, dir)` gives `Kind == Symlink`.
  - `TryStat_sparse`: `FileStream.SetLength(1 GiB)` gives `Blocks*512 < 1 MiB`.
  - `Rename_moves_and_missing_source_throws_IOException`
  - `TryStat_missing` returns false.
- [ ] **Step 2: Run and confirm FAIL** (doesn't compile).
- [ ] **Step 3: Implement `LibC`.**
- [ ] **Step 4: Run `dotnet test --filter LibCTests`.** Expected: PASS.
- [ ] **Step 5: Commit** `Core: libc statx/rename interop for Linux`

### Task 4: Linux directory reader

**Files:**
- Create: `src/UberDisk.Core/Scanning/LinuxDirectoryReader.cs`
- Modify: `src/UberDisk.Core/Scanning/IDirectoryReader.cs:53-54`. `CreateDefault()` becomes
  `IsWindows ? Win32 : IsLinux ? new LinuxDirectoryReader() : Portable`, and the doc comment is updated.
- Test: `tests/UberDisk.Core.Tests/LinuxReaderTests.cs`

**Interfaces:**
- Consumes: `LibC.TryStat`, `FileStat` (Task 3).
- Produces: `public sealed class LinuxDirectoryReader : IDirectoryReader`. Thread-safe, with one instance per scan
  job (`ScanJob` already calls `CreateDefault()` per job when `Reader` is null). Rules:
  - Enumerate names with `FileSystemEnumerable` (as `PortableDirectoryReader` does), then `TryStat` each
    `Path.Join(path, name)`. A failed stat skips the entry.
  - `AllocatedSize = Blocks * 512`. Directories get 0, matching the Win32 reader.
  - Symlinks get `IsReparsePoint = true`, and `IsDirectory = true` only if the link target is a directory, so the
    scanner skips it. Symlinks to files are files with their own blocks.
  - A subdirectory whose `Dev` differs from the listed folder's `Dev` (a mount point, or an unmounted nested btrfs
    subvolume) gets `IsReparsePoint = true` (`du -x`).
  - Files with `Nlink > 1`: the first `(Dev, Ino)` seen in this reader instance counts its blocks, later ones get
    `AllocatedSize = 0`. Use a `ConcurrentDictionary<(ulong, ulong), byte>`.
  - Returns false when the folder can't be opened.

- [ ] **Step 1: Write the failing tests** (`[LinuxFact]`, temp tree)
  - `Sizes_are_allocated_blocks`: entry size == `stat.Blocks*512`.
  - `Hardlinks_counted_once`: `a/f` (1 MiB) and hard link `b/f`. `ScanJob.ScanNow(tmp, options: new() { Reader = new LinuxDirectoryReader() })`
    gives root size == one copy's blocks.
  - `Symlinked_dir_skipped`: the tree has no node for the link.
  - `Mount_points_flagged`: `TryRead("/", sink)` marks `proc` and `sys` with `IsReparsePoint`, and `usr` without.
  - **Review Focus 4**, `Unreadable_folder_marks_inaccessible`: a subfolder chmod 000
    (`File.SetUnixFileMode(p, 0)`, restored in `finally`, test returns early when `LibC.GetUid() == 0`) gives a
    node with `Inaccessible == true`, and the scan completes.
- [ ] **Step 2: Run and confirm FAIL.**
- [ ] **Step 3: Implement the reader and the `CreateDefault` change.**
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Compare with du.** In a throwaway test with output, scan `$HOME` with `ScanNow` and print size and
  time. Compare with `du -sxB1 $HOME`. Expected: within 1 % (`du` also counts directory blocks). Note the timing in
  the commit message, and delete the throwaway test.
- [ ] **Step 6: Commit** `Core: statx directory reader for Linux (du -x semantics, hard links once)`

### Task 5: Mounts, drive kinds, CPU cores

**Files:**
- Create: `src/UberDisk.Core/Platform/Linux/MountInfo.cs`
- Create: `src/UberDisk.Core/Platform/Linux/LinuxDrives.cs`
- Modify: `src/UberDisk.Core/Drives/DriveMeta.cs`:
  - `List()` returns `LinuxDrives.List()` when `OperatingSystem.IsLinux()`.
  - `CpuInfo.Count()` uses `LinuxDrives.PhysicalCores()` when Linux.

  The Windows lines are unchanged.
- Test: `tests/UberDisk.Core.Tests/LinuxDrivesTests.cs`, with fixture text inline.

**Interfaces:**
- Produces:
  - `public sealed record MountEntry(int Id, int ParentId, uint Major, uint Minor, string Root, string MountPoint, string FsType, string Source)`
  - `public static class MountInfo`:
    - `IReadOnlyList<MountEntry> Parse(string text)`: decodes `\040 \011 \012 \134`, and reads fields after the
      ` - ` separator.
    - `IReadOnlyList<MountEntry> Read()`: reads `/proc/self/mountinfo`.
    - `IReadOnlyList<MountEntry> Real(IReadOnlyList<MountEntry> all)`
    - `MountEntry? Of(string path, IReadOnlyList<MountEntry> mounts)`: longest mount-point prefix on a path
      boundary.
    - `bool IsNetwork(string fsType)`
  - `Real` rules:
    - Keep entries whose `FsType` is in {ext2, ext3, ext4, btrfs, xfs, f2fs, zfs, vfat, exfat, ntfs, ntfs3,
      fuseblk, hfsplus, iso9660, udf} or is a network type {nfs, nfs4, cifs, smb3, fuse.sshfs, 9p}.
    - Drop everything under `/proc`, `/sys`, `/dev`, `/run`, `/snap`.
    - Merge entries with the same `(Major, Minor, Root)`: keep the shortest `MountPoint`.
  - `public static class LinuxDrives`:
    - `IReadOnlyList<DriveMeta> List()`
    - `MediaKind KindOf(MountEntry m, string sysRoot = "/sys")`
    - `bool IsRemovable(MountEntry m, string sysRoot = "/sys")`
    - `bool CanTrash(string path)`: false if the path's mount is a network type, or its device has
      `removable == 1`.
    - `string LabelOf(MountEntry m, string devRoot = "/dev")`
    - `int PhysicalCores(string sysRoot = "/sys")`
  - `DriveMeta` on Linux: `Root = Letter = MountPoint`. Sizes come from `new DriveInfo(MountPoint)`.
  - Device resolution: `{sysRoot}/dev/block/{Major}:{Minor}` → realpath. If it contains a `partition` file, use
    its parent. If the name starts with `dm-`, follow the first entry of `slaves/` recursively.
  - Kind:
    - name starts `nvme` → `NvmeSsd`
    - `removable == 1` or the resolved path contains `/usb` → `Removable`
    - `queue/rotational == 1` → `Hdd`
    - network fs → `Network`
    - else `Ssd`

    The kind is for display. `CanTrash` checks only `removable == 1` and network, so a USB SSD shows as
    "Removable" but still allows delete.
  - Label: the name in `{devRoot}/disk/by-label/` whose link resolves to `Source`. Otherwise `"Root"` for `/`,
    else `Path.GetFileName(MountPoint)`. Unescape `\x20` in by-label names.
  - Cores: count distinct `cpu*/topology/core_cpus_list` (fallback `thread_siblings_list`) contents. Fall back to
    `Environment.ProcessorCount`.

- [ ] **Step 1: Write the failing tests.** Fixture mountinfo includes:
  - `/` ext4 on 253:0
  - `/home` btrfs subvol `/@home` on 0:45
  - a bind mount of `/@home` at `/srv/home` (same 0:45)
  - `/proc`
  - `/snap/x/1` squashfs
  - tmpfs `/run/user/1000`
  - `/media/ole/My\040Disk` exfat on 8:17
  - `nas:/v` nfs4 at `/mnt/nas`

  Assert:
  - `Real()` mount points == `["/", "/home", "/media/ole/My Disk", "/mnt/nas"]`.
  - `Of("/home/ole/x")` is `/home`. `Of("/homework")` is `/`.
  - Fake sysfs under a temp dir: `dev/block/259:2 → devices/.../nvme0n1/nvme0n1p2` (with `partition`) gives
    `NvmeSsd`. `8:17`, whose parent has `removable=1`, gives `Removable`, and `CanTrash` is false. `8:1`, with
    `rotational=1`, gives `Hdd`. A `dm-0` whose `slaves/` holds `nvme0n1p3` gives `NvmeSsd`.
  - `PhysicalCores` on fake `cpu0..3` with core lists `0-1,0-1,2-3,2-3` == 2.
  - **Review Focus 5:** the `My\040Disk` decode is covered by the `Real()` assertion.
- [ ] **Step 2: Run and confirm FAIL.**
- [ ] **Step 3: Implement.** `CanTrash(path)` uses the real mounts and `/sys`. Expose an internal overload taking
  `(path, mounts, sysRoot)` for tests.
- [ ] **Step 4: Run `dotnet test`.** Then a smoke run: in a throwaway test, print `DriveMeta.List()`. Expected: `/`
  is listed as NVMe SSD or SSD (this box is LVM on `dm-0`), and there are no snap entries. Delete the throwaway
  test.
- [ ] **Step 5: Commit** `Core: list Linux mounts as drives`

### Task 6: Freedesktop Trash recycler

**Files:**
- Create: `src/UberDisk.Core/Deleting/FreedesktopTrash.cs`
- Create: `src/UberDisk.Core/Deleting/Recyclers.cs`
- Test: `tests/UberDisk.Core.Tests/TrashTests.cs`

**Interfaces:**
- Consumes: `LibC.Rename`, `LibC.TryStat`, `LibC.GetUid`, `MountInfo` (Tasks 3, 5).
- Produces:
  - `public sealed class FreedesktopTrash : IRecycler`:
    - `public FreedesktopTrash()`: data home = `$XDG_DATA_HOME` or `~/.local/share`. Real uid. `topDirOf` =
      mount point via `MountInfo`. `devOf` = `TryStat().Dev`.
    - `internal FreedesktopTrash(string dataHome, uint uid, Func<string, string> topDirOf, Func<string, ulong> devOf)`
    - `public void Recycle(string path, bool isDirectory)`
    - `public string TrashRootFor(string path)`: the folder holding `files/` and `info/`. Throws `IOException`
      when no usable trash exists.
    - `public IReadOnlyList<string> TrashRootsUnder(string mountPoint)`: the existing roots that lie inside
      `mountPoint`.
    - `public bool IsTrashFolder(string fullPath)`: true for `{dataHome}/Trash`, `{top}/.Trash-{uid}` and
      `{top}/.Trash`.
  - `public static class Recyclers { public static IRecycler CreateDefault(IntPtr ownerWindow) }`. Windows →
    `ShellRecycler`, Linux → `FreedesktopTrash`, else throws `PlatformNotSupportedException`.
- Rules (spec):
  - `Recycle` first refuses (throws `ArgumentException`) paths that aren't fully qualified or that fail
    `DeleteSafety.CheckPath(path, topDirOf(path))`.
  - If `devOf(path) == devOf(dataHome)`, use `{dataHome}/Trash`.
  - Otherwise, with `top = topDirOf(path)`: use `{top}/.Trash/{uid}` if `{top}/.Trash` is a real directory, not a
    symlink, and has the sticky bit. Else use `{top}/.Trash-{uid}`, created with mode 0700.
  - Create `files/` and `info/` (0700) when missing.
  - Pick `name`, `name.2`, `name.3`, … until `info/<n>.trashinfo` can be created with `FileMode.CreateNew`.
    Write:

    ```
    [Trash Info]
    Path=<p>
    DeletionDate=yyyy-MM-ddTHH:mm:ss
    ```

    `p` is the absolute path for the home trash, or relative to `top` otherwise. Percent-encode the UTF-8 bytes,
    keeping `/` and RFC 3986 unreserved characters.
  - Then `LibC.Rename(path, files/<n>)`. On any exception, delete that `.trashinfo` and rethrow.

- [ ] **Step 1: Write the failing tests** (`[LinuxFact]`). Use a temp `dataHome` and item in the same temp root,
  through the internal ctor.
  - `Moves_file_into_home_trash_and_writes_info`: the file is gone, it is in `Trash/files/name`, and the info file
    has `Path=` the absolute path and a `DeletionDate` within 1 minute of now.
  - `Moves_folder_with_contents`
  - **Review Focus 3**, `Same_name_twice_gets_unique_names`: `files/a.txt` and `files/a.txt.2`, both info files
    present.
  - **Review Focus 2**, `Odd_names_are_percent_encoded`: `"a b%cü.txt"` gives `Path=.../a%20b%25c%C3%BC.txt`.
    Note that a newline in the name is refused by `CheckPath` (control character), so assert that `Recycle` throws
    and the item stays.
  - `Other_filesystem_uses_topdir_trash`: `devOf` returns different values, and `topDirOf` returns a temp `top`.
    Expect `{top}/.Trash-{uid}/files/x` with mode 0700, and a relative `Path=`.
  - `Sticky_dot_Trash_is_preferred`: create `{top}/.Trash` with mode 01777 (`UnixFileMode.StickyBit | All`).
    Expect `{top}/.Trash/{uid}`.
  - **Review Focus 1**, `Unwritable_topdir_refuses_and_leaves_item`: `top` is chmod 0555, and the item lives in a
    writable subfolder. `Recycle` throws, the item still exists, and no `.trashinfo` is left anywhere. Return early
    when uid 0.
  - `Failed_rename_removes_info`: recycle a path that doesn't exist. It throws, and `info/` is empty.
- [ ] **Step 2: Run and confirm FAIL.**
- [ ] **Step 3: Implement `FreedesktopTrash` and `Recyclers`.**
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Commit** `Core: freedesktop Trash recycler (rename only, never deletes)`

### Task 7: Delete safety on Linux

**Files:**
- Modify: `src/UberDisk.Core/Deleting/DeleteSafety.cs` (add Linux branches only):
  - `Explain`
  - `HasRecycleBin`: Linux → `LinuxDrives.CanTrash`
  - `CheckPath` length limit: Linux 4096
  - `Identity`: Linux → `$"{kind}:{st.Dev}:{st.Ino}:{st.BirthTicks}"` via `TryStat`, null if stat fails
  - `CheckContents`: on Linux, any entry whose `Dev` differs from its folder's `Dev` gives `ContainsLink`
- Modify: `src/UberDisk.Core/Deleting/Deleter.cs`. `DeleteResult.Message` on Linux says "Moved to the Trash."
- Test: add to `tests/UberDisk.Core.Tests/DeleteTests.cs`

**Interfaces:**
- Produces: `public static int MaxPathLength => OperatingSystem.IsLinux() ? 4096 : MaxPath;`. Keep `const MaxPath = 259`.
- Linux `Explain` texts:
  - Windows text with "Recycle Bin" → "Trash", "in Explorer" → "in the file manager", "junction or symbolic link"
    → "symbolic link".
  - Plus these overrides:
    - `UnsafePath`: "The path has characters or parts that could be read as a different item. Delete it in the file manager."
    - `PathTooLong`: "The path is longer than 4096 characters. Delete it in the file manager."
    - `ContainsLink`: "The folder has a symbolic link or another mounted drive inside. Delete it in the file manager."
    - `NoRecycleBin`: "This is a network or removable drive, where the Trash may not work. Delete it in the file manager."

- [ ] **Step 1: Write the failing tests** (`[LinuxFact]`)
  - `Identity_changes_when_file_is_recreated`: delete and recreate the same path with the same length and
    `File.SetLastWriteTimeUtc`. The identity differs.
  - `Long_path_allowed_up_to_4096`: a 300-char path under the root gives `CheckPath == None`.
  - `Messages_say_Trash`: no `Explain` value contains "Recycle Bin", "Explorer" or "Windows".
  - `Plan_and_Execute_with_FreedesktopTrash_end_to_end`: scan a temp tree, `Plan`, then
    `new Deleter(<FreedesktopTrash on temp dataHome>).Execute`. Expect `Deleted`, the item in the trash, and the
    node detached.
- [ ] **Step 2: Run and confirm FAIL.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass, including the existing `DeleteTests`.
- [ ] **Step 5: Commit** `Core: Linux delete safety (identity, mount points, Trash wording)`

### Task 8: After-delete trash re-read, duplicates on Linux

**Files:**
- Modify: `src/UberDisk.Core/Model/Node.cs`. Add `public void AddChild(Node child)`, mirroring `RemoveChild`
  (`:175`): it publishes the new array and adds size and counts up the parents.
- Modify: `src/UberDisk.Core/Drives/ScanCoordinator.cs`:
  - Add the optional ctor param `Func<string, IReadOnlyList<string>>? trashRootsUnder = null`. On Linux the
    default is `new FreedesktopTrash().TrashRootsUnder`.
  - `AfterDeleteAsync` (`:229-268`) on Windows: unchanged (`$Recycle.Bin`).
  - `AfterDeleteAsync` on Linux: for each root in `trashRootsUnder(root)`, find its node by walking path parts from
    the tree root.
    - Found: re-scan it and `ReplaceChild`.
    - Missing, but its parent node exists: scan it and `AddChild`.
- Modify: `src/UberDisk.Core/Duplicates/DuplicateFinder.cs`:
  - `:160`: on Linux, skip a dir when `IsTrashFolder(sub.FullPath)` on one `FreedesktopTrash` per run.
  - `:326` `FileId`: on Linux return `$"{Dev}:{Ino}"` from `TryStat`.
- Test: `tests/UberDisk.Core.Tests/AfterDeleteTests.cs`, `DuplicateTests.cs`

- [ ] **Step 1: Write the failing tests**
  - `AddChild_updates_sizes_up_the_tree`. This one is a plain `[Fact]`.
  - `Duplicates_ignores_hardlinks_on_linux` (`[LinuxFact]`): two hard links to one file over `MinSize` make no
    duplicate group.
  - `Duplicates_skips_trash_folder` (`[LinuxFact]`): a copy inside `{root}/.Trash-{uid}/files` isn't reported.
  - `AfterDelete_counts_trashed_item_on_linux` (`[LinuxFact]`):
    - Set up a coordinator over a temp "drive" with `trashRootsUnder` returning `{drive}/share/Trash`.
    - Delete a 1 MiB file through a `FreedesktopTrash` whose `dataHome` is `{drive}/share`.
    - Expect: after `AfterDeleteAsync`, the tree's total size is within 64 KiB of before, and the `Trash` node
      exists.
- [ ] **Step 2: Run and confirm FAIL.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Commit** `Core: count trashed items and find duplicates correctly on Linux`

### Task 9: Shared rendering library

**Files:**
- Create: `src/UberDisk.Render/UberDisk.Render.csproj` (`net10.0`, `Nullable`, `ImplicitUsings`,
  `AllowUnsafeBlocks`, SkiaSharp 3.119.4, ref Core), added to `UberDisk.sln`
- Move: `src/UberDisk.App/SunburstPainter.cs` → `src/UberDisk.Render/SunburstPainter.cs` (`git mv`; namespace
  `UberDisk.Render`)
- Move: `src/UberDisk.App/TiledRaster.cs` → `src/UberDisk.Render/TiledRaster.cs` (`git mv`; namespace
  `UberDisk.Render`)
- Modify: WPF `UberDisk.App.csproj` (ref Render). Add `using UberDisk.Render;` where needed.
- Modify: `App.xaml.cs` `OnStartup`: `SunburstPainter.NoFiles = Demo.On;`
- Modify: `tools/Preview/Preview.csproj`: drop the `Compile Include` link, add ref Render, and set
  `SunburstPainter.NoFiles = true` in `Program.cs`. Delete the `namespace UberDisk.App { Demo }` stub and update
  `using UberDisk.App;`.

**Interfaces:**
- Produces:
  - `public static bool SunburstPainter.NoFiles { get; set; }`. It replaces both `Demo.On` reads (`:235`, `:254`).
  - `public static void SunburstPainter.SetTypefaces(SKTypeface regular, SKTypeface semibold, SKTypeface bold)`.
    The `UiFace`/`UiSemi`/`UiBold` fields become non-readonly statics with today's Segoe defaults.
  - `TiledRaster.Draw(...)` keeps its signature.

- [ ] **Step 1: Make the changes.**
- [ ] **Step 2: Build and test.**

  Run: `dotnet build UberDisk.sln -c Release && dotnet test -c Release`. Then `dotnet run --project tools/Preview
  -c Release` with its usual arguments (see the top of `Program.cs`).

  Expected: all succeed, and the preview PNG shows the demo drive sunburst.
- [ ] **Step 3: Commit** `Move sunburst rendering into UberDisk.Render`

### Task 10: Avalonia app skeleton: theme, fonts, chart, demo

**Files:**
- Create in `src/UberDisk.Avalonia/` (assembly `UberDisk`, `OutputType WinExe`, `net10.0`; refs Core and Render;
  packages `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent` 12.2.1; window icon from the WPF
  `Assets/UberDisk.ico`, linked):
  - `Program.cs`: `AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args)`
  - `App.axaml` / `App.axaml.cs`: port the resources and styles from `src/UberDisk.App/App.xaml` (colours,
    brushes, `CrumbButton`, `PrimaryButton` …). `UiFont` = bundled Inter; `IconFont` = bundled Fluent icons.
  - `Assets/Fonts/`: `Inter-Regular.ttf`, `Inter-SemiBold.ttf`, `Inter-Bold.ttf`, `OFL.txt` (from the rsms/inter
    release); `FluentSystemIcons-Regular.ttf` and `LICENSE` (from microsoft/fluentui-system-icons `fonts/`)
  - `Icons.cs`: constants for the 11 glyphs. Look up each code point in `FluentSystemIcons-Regular.json`:

    | Segoe | Fluent name | Use |
    |---|---|---|
    | E711 | `dismiss_20_regular` | close |
    | E71A | `stop_20_regular` | stop |
    | E71E | `zoom_in_20_regular` | zoom |
    | E72A | `arrow_right_20_regular` | forward |
    | E72B | `arrow_left_20_regular` | back |
    | E72C | `arrow_clockwise_20_regular` | rescan |
    | E74A | `arrow_up_20_regular` | up |
    | E74D | `delete_20_regular` | delete |
    | E838 | `folder_open_20_regular` | open folder |
    | E895 | `arrow_sync_20_regular` | sync |
    | E8C8 | `copy_20_regular` | copy |
  - `SkiaCanvas.cs`: an Avalonia `Control`. It renders through `TiledRaster.Draw` into a `WriteableBitmap`
    (`PixelFormat.Bgra8888`, `AlphaFormat.Premul`) sized by `TopLevel.RenderScaling`, then calls
    `context.DrawImage`. Same contract as the WPF one:
    `protected abstract void OnPaint(SKCanvas canvas, SKImageInfo info, float scale)`.
  - `SunburstView.cs`: port of `src/UberDisk.App/SunburstView.cs` to Avalonia pointer events.
  - `Fonts.cs`: loads the three Inter TTFs via `AssetLoader.Open(new Uri("avares://UberDisk/Assets/Fonts/..."))`
    and calls `SunburstPainter.SetTypefaces(...)` in `App.OnFrameworkInitializationCompleted`, before any window
    opens.
  - `MainWindow.axaml` / `.axaml.cs` and `MainWindow.Demo.cs`: the layout of `src/UberDisk.App/MainWindow.xaml`
    (rail column 250, chart, footer, breadcrumb), with the `Demo` class ported from `MainWindow.Demo.cs`
    (`--demo`, `--shots <dir>`; shots via `RenderTargetBitmap`). Set `SunburstPainter.NoFiles = Demo.On` at
    startup. In this task only the demo drives have to show; real drives come in Task 11.
- Modify: `UberDisk.sln` (add the project)

- [ ] **Step 1: Create the project and files.**
- [ ] **Step 2: Build.** Run: `dotnet build src/UberDisk.Avalonia -c Release`. Expected: 0 errors, 0 warnings
  from the new project.
- [ ] **Step 3: Take demo screenshots.**

  Run: `dotnet run --project src/UberDisk.Avalonia -c Release -- --demo --shots /tmp/ud-shots`.

  Expected: the app writes PNGs and closes. View them next to `docs/screenshots/drive.png` and `zoom.png`. Layout,
  colours, fonts and icons should match closely.
- [ ] **Step 4: Commit** `Avalonia app: theme, fonts, sunburst, demo mode`

### Task 11: Avalonia main window: drives, scanning, navigation, settings, errors

**Files:**
- Create/modify in `src/UberDisk.Avalonia/`:
  - `DriveCard.cs`: port of WPF `DriveCard.cs`
  - `AppSettings.cs`: copy of WPF `AppSettings.cs`. Window place uses Avalonia `Position` (pixels),
    `Width`/`Height` and `WindowState`.
  - `MainWindow.axaml.cs`: port of WPF `MainWindow.xaml.cs`:
    - drive rail with `Demo.ListDrives()` refreshed every 15 s
    - `Demo.NewCoordinator()`
    - card click / rescan / Stop / F5
    - breadcrumb
    - hover text
    - back/forward (Alt+←/→, mouse side buttons, Backspace)
    - footer toggles persisted via `AppSettings`
  - `App.axaml.cs`: crash reporting ported from WPF `App.xaml.cs` (`Dispatcher.UIThread.UnhandledException`,
    `AppDomain`, `TaskScheduler`; same log path code). The error dialog offers Copy details and Open issue.
  - `Shell.cs`: `public static void OpenUrl(string url)` (Windows `UseShellExecute`, Linux `xdg-open` via
    `ArgumentList`)
- Rules:
  - **Drive hotkeys:** on Windows, letters as in WPF. On Linux, `D1`–`D9` pick the nth card.
  - **Version label:** shows `App.Version`; click → `Shell.OpenUrl("https://github.com/OleHalvor/UberDisk/releases")`.
    No update banner.
  - **Window chrome:** system decorations.

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Build and run.** Run: `dotnet run --project src/UberDisk.Avalonia -c Release`. Expected:
  - The rail shows `/` (and any other real mounts), with label, kind and fill bar.
  - `/` scans with live growth. Folders root can't read go into "Unscanned".
  - The scanned plus unscanned total is close to `df` used, and the scanned part is close to `sudo du -sxB1 /` if
    Ole runs it.
  - Zoom, breadcrumb, back/forward, F5 and Stop work.
  - Toggles and window place survive a restart (`~/.config/UberDisk/settings.ini`).
- [ ] **Step 3: Check crash reporting.** Temporarily throw from a button handler. Expected: the dialog appears and
  `~/.local/share/UberDisk/crash.log` gets an entry. Remove the throw.
- [ ] **Step 4: Commit** `Avalonia app: drives, scanning, navigation, settings, crash log`

### Task 12: Avalonia context menu, open folder, delete

**Files:**
- Modify: `src/UberDisk.Avalonia/MainWindow.axaml.cs`. Add the right-click `ContextMenu`: Zoom into folder, Open
  folder (Ctrl+E), Copy path (Ctrl+C via `TopLevel.Clipboard`), Rescan this folder only, Delete. Same enablement
  rules as WPF (`DeleteSafety.CheckTree`).
- Create: `src/UberDisk.Avalonia/ConfirmDeleteWindow.cs`, a port of WPF `ConfirmDeleteWindow.cs`. Cancel is the
  default, and both Enter and Esc cancel.
- Modify: `src/UberDisk.Avalonia/Shell.cs`. Add `public static void ShowInFileManager(string path, bool select)`:
  - **Windows:** the same `explorer.exe` calls as WPF `MainWindow.xaml.cs:523-527`.
  - **Linux, select:** run `gdbus call --session --dest org.freedesktop.FileManager1 --object-path /org/freedesktop/FileManager1 --method org.freedesktop.FileManager1.ShowItems "['<file-uri>']" ""`.
    Build the URI with `new Uri(path).AbsoluteUri`. Pass arguments via `ProcessStartInfo.ArgumentList`, never a
    shell string.
  - **Linux, fallback (non-zero exit) or folder:** `xdg-open <folder>`.
- Delete flow:
  `new Deleter(Recyclers.CreateDefault(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero)).Execute(...)`, then
  `coordinator.AfterDeleteAsync(root)`, as in WPF `MainWindow.xaml.cs:~474`. Demo mode never deletes or opens,
  as in WPF.

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Manual check.** Run the app, then:
  - Create `~/ud-test/a.bin` (50 MB) and `~/ud-test/dir/` with files, and rescan.
  - Delete both from the chart. Expected: both are in the Files app's Trash and can be restored to `~/ud-test`.
    The chart's total stays steady, and the items show under `.local/share/Trash`.
  - If a USB disk is attached, repeat on it. Expected: the item lands in `<mount>/.Trash-1000`.
  - Open folder highlights the item in Files.
  - Delete is not offered on the root, "Unscanned", or the bundle.
- [ ] **Step 3: Commit** `Avalonia app: context menu, file manager, delete to Trash`

### Task 13: Avalonia duplicates

**Files:**
- Create: `src/UberDisk.Avalonia/MainWindow.Duplicates.cs`, a port of WPF `MainWindow.Duplicates.cs`. Its
  `explorer.exe /select` call becomes `Shell.ShowInFileManager(path, select: true)`. The hash cache stays in the
  same `LocalApplicationData` path.
- Modify: `MainWindow.axaml` (the duplicates panel and controls, matching WPF `MainWindow.xaml`)

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Manual check.** Put two copies of a 600 MB file in `~/ud-test`, rescan, and run Duplicates.
  Expected: one group with both paths, shown on the chart as in WPF. A hard link to a third file is not reported.
  Also run `--demo --shots` and compare with `docs/screenshots/duplicates.png`.
- [ ] **Step 3: Commit** `Avalonia app: duplicate finder`

### Task 14: README and final verification

**Files:**
- Modify: `README.md`. Add a "Linux (preview)" section:
  - install: `sudo apt install dotnet-sdk-10.0`
  - run: `dotnet run --project src/UberDisk.Avalonia -c Release`
  - mounts as drives
  - settings in `~/.config/UberDisk/settings.ini`, crash log in `~/.local/share/UberDisk/crash.log`
  - Delete moves items to the Trash, and is refused on network and removable drives
  - keys 1–9 pick a card
  - no auto-update

- [ ] **Step 1: Write the README section.**
- [ ] **Step 2: Full verification.** Run: `dotnet build UberDisk.sln -c Release && dotnet test -c Release`.
  Expected: all pass, WPF included.
- [ ] **Step 3: Check the spec's "Done when" list,** item by item, on this machine. Ole confirms the Trash restore
  and the look.
- [ ] **Step 4: Commit** `README: running UberDisk on Linux`
