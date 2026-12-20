# UberDisk on Linux (Avalonia UI) — design

## Intent

Ole uses UberDisk on his Windows PCs and wants the same tool, used the same way, on his Ubuntu machine: see a
disk as a sunburst, find what is big, delete it safely. The Windows app is WPF, which does not run on Linux.

Plan in two steps:

1. **Now (this design):** a second UI, built on Avalonia, next to the WPF app. WPF stays as the Windows app.
2. **Later (not in this design):** once the Avalonia app looks and works as well as WPF, it replaces WPF on Windows
   too, leaving one UI.

Because of step 2, the Avalonia app is cross-platform from day one. Nothing in it may assume Linux. Platform
differences live in Core, behind small interfaces with a Windows and a Linux implementation.

## Goals

- `dotnet run --project src/UberDisk.Avalonia -c Release` on Ubuntu opens UberDisk.
- All projects move to .NET 10.
- Feature parity with the WPF app except the auto-updater:
  - drive rail
  - sunburst with zoom, hover, breadcrumb, back/forward and the footer toggles (colour style, free space, rings,
    scan animation)
  - right-click menu: zoom, open folder, copy path, rescan folder, Delete
  - Rescan/Stop
  - Duplicates
  - demo mode
  - error reporting: crash log, plus a dialog that offers to copy the details and open a GitHub issue
- Delete on Linux moves items to the freedesktop Trash, with every safety recheck that Windows has.
- Sizes match `du` (allocated blocks, hard links counted once) closely enough that the two can be compared.
- The look matches the WPF app (same dark theme, colours and layout), because this UI is meant to replace it later.

## Non-goals

- Auto-updater on Linux. The version label is shown. Clicking it opens the GitHub releases page, and nothing else.
- Packaging: no `build.sh`, `.desktop` file, `.deb`, AppImage or Linux release artifact. Running with `dotnet run`
  is enough for now.
- Replacing WPF on Windows now, or changing how the WPF app behaves.
- macOS.
- Running as root or asking for elevation.

## Anti-goals (failure even if it "works")

- **Any path on Linux that can delete permanently.** If an item can't be moved to the Trash, nothing happens and
  the user is told why. Never copy-then-delete, and never fall back to unlink/rm.
- Any change in Windows behaviour. Core refactors must keep the Windows code paths doing exactly what they do today.
- An Avalonia UI that is clearly worse than the WPF one: it would block step 2.

## Constraints and current state

- **.NET 10 (Ole's decision).** .NET 8 went out of support in November 2026.
  - All projects move from `net8.0` / `net8.0-windows` to `net10.0` / `net10.0-windows`: Core, tests, tools, WPF
    and the new projects. Do this as its own first commit, before any other change.
  - Keep `RollForward=Major` on the WPF app. Update the README's ".NET 8" wording.
  - The .NET SDK is **not installed** on this machine yet. Ubuntu 24.04 has it in apt:
    `sudo apt install dotnet-sdk-10.0`.
- `UberDisk.Core` is `net8.0` today. Its Windows-only parts are:
  - `Drives/DriveMeta.cs`: `StorageProbe` (kernel32 IOCTL), `CpuInfo` (kernel32), and the drive-letter model
    (`Root` like `C:\`, `Letter` like `C:`).
  - `Scanning/Win32DirectoryReader.cs`. `DirectoryReaders.CreateDefault()` falls back to
    `PortableDirectoryReader`, which estimates size as length rounded up to 4 KiB and does not stop at mount
    boundaries or merge hard links.
  - `Scanning/ParallelScanner.cs`: `ThreadPriority`, already a no-op off Windows.
  - `Deleting/Deleter.cs`: `IRecycler` is already an interface. The only implementation is `SHFileOperation`.
  - `Deleting/DeleteSafety.cs`:
    - `HasRecycleBin` returns true off Windows.
    - `MaxPath` is 259.
    - `Identity` off Windows is times plus length.
    - `IsNameSurrogate` treats every reparse point as a link off Windows.
  - `Drives/ScanCoordinator.cs`: `RecycleBinName = "$Recycle.Bin"` (re-read after a delete).
  - `Duplicates/DuplicateFinder.cs`:
    - skips `$Recycle.Bin` at the root
    - `FileId` (kernel32) is null off Windows, so hard links aren't detected
    - `HashCache` compares paths with `OrdinalIgnoreCase`
- `UberDisk.App` (WPF) holds rendering code that does not depend on WPF: `SunburstPainter.cs` (about 1200 lines,
  SkiaSharp only) and `TiledRaster.cs`. `SkiaCanvas.cs` is the WPF host. It draws into a `WriteableBitmap` back
  buffer through `TiledRaster`.
- SkiaSharp is 3.119.4. **Check that the chosen Avalonia version works with SkiaSharp 3.x** (Avalonia 11.x was
  built against SkiaSharp 2.88). If it doesn't, either move up to an Avalonia release that does, or render with
  SkiaSharp into an Avalonia `WriteableBitmap` the same way `SkiaCanvas` does in WPF. The builder decides after
  checking.
- Fonts: the WPF app uses Segoe UI (also hard-coded in `SunburstPainter`) and Segoe Fluent Icons for glyphs.
  Neither exists on Ubuntu, and neither may be shipped.
- Tests (`tests/UberDisk.Core.Tests`) target `net8.0` today and should run on Linux. The Windows code paths can't be
  tested on this machine, which is one more reason to keep them textually unchanged where possible.

## Approaches considered (UI)

1. **Replace WPF with Avalonia on both platforms now.** One codebase, but it rewrites the working Windows UI
   before the new one is proven.
2. **Keep WPF for Windows and add an Avalonia app (chosen).** Windows is unaffected, and the Avalonia app can grow
   until it is good enough to replace WPF, which gets us to approach 1 later. The cost is two UIs for a while.
3. **Run the WPF app under Wine.** No code changes, but WPF under Wine is unreliable.

Ole picked 2, with 1 as the later goal.

## Decided

- **UI:** new project `src/UberDisk.Avalonia` (`net10.0`, `OutputType` Exe or WinExe, assembly name `UberDisk`),
  added to `UberDisk.sln`.
- **Scope:** full parity except the updater (see Goals).
- **Run:** `dotnet run`. No packaging.
- **Fonts and icons (Ole's decision):** the Avalonia app bundles open-licence fonts as Avalonia resources and uses
  them on every OS, so it looks the same on Windows and Linux:
  - a UI font such as Inter (SIL OFL)
  - an icon font such as Fluent UI System Icons (MIT)

  The builder picks the exact fonts, maps each Segoe Fluent glyph the WPF app uses to its equivalent, and adds
  the font licences to the repo. The painter's typeface becomes a parameter: WPF keeps passing Segoe UI, so its
  output is unchanged, and Avalonia passes the bundled font.
- **Drives on Linux = real mounts:**
  - `/`, `/home`, `/boot/efi`, `/media/...`, `/mnt/...` and so on.
  - Skip pseudo and virtual filesystems (proc, sysfs, tmpfs, devtmpfs, cgroup, overlay, squashfs/snaps,
    autofs, and similar).
  - Each mount in `/proc/self/mountinfo` is its own card, including each mounted btrfs subvolume (for example
    `/` and `/home` on `@` and `@home`).
  - Only true bind mounts are merged: the same major:minor and the same root inside the filesystem. They show as
    one card under the shortest mount path. *(my call)*
- **Scanning on Linux:**
  - Stays on one filesystem: don't descend into a directory whose `st_dev` differs from the scan root's
    (`du -x` semantics).
  - Size = allocated blocks (`st_blocks * 512`).
  - Hard-linked files (nlink > 1) count once per (dev, inode) per scan.
  - Symlinks are never followed and are skipped like reparse points today.
  - Folders that can't be read end up in the existing "Unscanned (system / no access)" slice.
  - Unmounted nested btrfs subvolumes (snapper/docker) have their own `st_dev`. They are skipped like `du -x`
    does, and fall into "Unscanned". *(my call)*
- **Delete on Linux = freedesktop Trash spec:**
  - Item on the same filesystem as `$XDG_DATA_HOME` (default `~/.local/share`): use `$XDG_DATA_HOME/Trash`.
  - Item on another mount: use `$topdir/.Trash/$uid`, but only if `.Trash` is a real directory with the sticky bit
    and not a symlink. Otherwise use `$topdir/.Trash-$uid`, created with mode 0700.
  - Write `info/<name>.trashinfo` first with `O_EXCL`, choosing a unique name. Then `rename(2)` the item into
    `files/<name>`.
  - If the rename fails, remove the `.trashinfo` and report failure.
  - Never copy across filesystems.
  - Delete is refused on network mounts and on devices with `/sys/block/<dev>/removable=1` (flash sticks, card
    readers). This matches Windows, which allows `DriveType.Fixed` only. USB hard disks and SSDs usually report
    Fixed on Windows and `removable=0` on Linux, so delete is allowed on them, through `$topdir/.Trash-$uid`.
  - The kind shown on the card is separate from this rule: a USB SSD may show as "Removable" and still allow
    delete, as on Windows today.
- **Delete safety on Linux** adds or adapts:
  - Identity = kind + `st_dev:st_ino` + birth time (statx) when available.
  - The folder walk also refuses if any entry inside is a mount point (different `st_dev`).
  - Path-length limit is PATH_MAX (4096), not 259.
  - The messages say "Trash" and "file manager" instead of "Recycle Bin" and "Explorer".
  - All other checks stay the same.
- **After a delete on Linux:** the coordinator re-reads the trash folder for that item if it lies inside the
  current card's tree (the equivalent of `$Recycle.Bin`). Duplicates skips trash folders.
- **Open folder:** ask the file manager to select the item via D-Bus `org.freedesktop.FileManager1.ShowItems`. If
  that fails, `xdg-open` the parent folder.
- **Copy path:** Avalonia clipboard.
- **Settings and crash log:** use .NET's special folders, which on Linux are `~/.config/UberDisk/settings.ini` and
  `~/.local/share/UberDisk/crash.log`. They stay `%APPDATA%` and `%LOCALAPPDATA%` on Windows.
- **Path comparisons on Linux are case-sensitive** wherever paths are compared (`HashCache`, `FindChildDir` or
  similar if they apply to paths, etc.).

## My calls (Ole didn't decide these; correct if wrong)

- **Shared rendering library:** move `SunburstPainter.cs` and `TiledRaster.cs` (and other WPF-free UI code, if
  any) into `src/UberDisk.Render` (`net10.0` + SkiaSharp), referenced by both UIs. This is a small, mechanical change
  to the WPF project (files move, namespaces may stay), and it avoids two copies that drift apart. Alternative:
  link the files from the Avalonia project and leave WPF byte-for-byte untouched.
- **Platform services in Core:** small interfaces, each with a Windows and a Linux implementation, chosen once at
  startup:
  - drive listing and kind detection
  - directory reader (already exists)
  - recycler (already exists)
  - file identity
  - trash location for a path
  - CPU core count

  The existing Windows code moves into the Windows implementations unchanged.
- **Media kind on Linux** comes from `/sys/block/<dev>`:
  - `nvme*` → NVMe SSD
  - `queue/rotational=1` → HDD
  - `removable=1` or USB transport → Removable
  - nfs, cifs, smb3, sshfs → Network
  - else SSD

  This keeps the scan thread counts sensible.
- **Drive card label:** filesystem label (`/dev/disk/by-label`) if there is one, else the mount path's last part,
  else "Root" for `/`. The mount path is shown where the letter is today.
- **Drive-letter hotkeys:** on Linux, digits 1–9 pick the nth card instead. Letters stay on Windows.
- **Version label:** click opens the releases page, and the update banner is hidden. On Windows the Avalonia app
  can do the same for now: the updater is ported in step 2, not here.
- **Window chrome:** system title bar and decorations (no dwmapi dark-title-bar call).
- **CPU physical cores on Linux:** from `/sys/devices/system/cpu/*/topology`. Fall back to the logical count.
- **Thread background priority on Linux:** no-op (same as today off Windows).

## Left to the builder

- Avalonia version, and how Skia drawing reaches the screen (see the SkiaSharp constraint).
- The Linux directory reader: `opendir`/`readdir` + `fstatat`/`statx` via P/Invoke (libc), or an alternative. It
  must provide st_dev, st_ino, nlink, st_blocks and file type without following symlinks, and it should be
  reasonably fast. Compare against `du -x` on `/`.
- Parsing `/proc/self/mountinfo`, and the exact skip list of filesystem types.
- How the Avalonia app is split into files (it may mirror the WPF partial classes).
- New unit tests for the Linux pieces:
  - mountinfo parsing on fixture text
  - Trash into a temp `XDG_DATA_HOME`, with `.trashinfo` contents
  - the Linux reader on a temp tree with hard links, symlinks and sparse files
  - identity and mount-point refusal

  Existing tests must pass on Linux.
- A short "Linux" section in `README.md`: install the .NET 10 SDK, `dotnet run`, where settings and logs go, and
  how Trash works.

## Done when

On this Ubuntu machine:

- `dotnet run --project src/UberDisk.Avalonia -c Release` opens UberDisk with the real mounts in the rail.
- Scanning `/` finishes, with a size close to `sudo du -sx /`. Folders you can't read without root go into
  "Unscanned".
- Deleting a file and a folder puts them in the Trash, from `/home` and, if one is attached, from a USB disk. They can be restored from the Files app.
- `dotnet test` passes.
- The WPF project still builds on .NET 10 (`EnableWindowsTargeting`), and its Windows behaviour is unchanged.
