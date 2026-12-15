# UberDisk

A modern, trimmed-down take on OverDisk v0.11 (2005) for Windows 10/11 with SSDs. It does one thing:
it shows a drive as a sunburst ("layered cake") so you can find what to delete. A [Linux preview](#linux-preview)
runs from source.

![UberDisk showing a drive as a sunburst, hovering the biggest folder](docs/screenshots/drive.png)

## Download

The [latest release](../../releases/latest) has two downloads of the same program for Windows 10/11 x64. Neither
needs admin rights or a .NET install.

- **`UberDisk-Setup.exe`, the installer.** Installs for your Windows user only, into
  `%LOCALAPPDATA%\Programs\UberDisk`, adds UberDisk to the Start menu (and, if you tick it, the desktop), and can be
  removed again under Settings > Apps.
- **`UberDisk.exe`, the portable version.** One self-contained file you run from anywhere; there is nothing to
  install. To remove it, delete the file.

The builds are not code-signed, so Windows SmartScreen may warn the first time: choose "More info" then "Run anyway".

On Ubuntu, get `uberdisk_<version>_amd64.deb` from the same release instead; see [Linux](#linux-preview).

**Updates:** at startup UberDisk asks GitHub whether there is a newer release. If there is, a note in the drive rail
offers **Install and restart**: it downloads the new `UberDisk.exe`, checks it against the SHA-256 GitHub lists for
it, puts it in place of the old one and restarts, the same way for the installed and the portable copy. Nothing
installs without that click. Click the version number at the bottom left to check now or to turn the startup check
off.

Settings and the window's size and position are kept in `%APPDATA%\UberDisk\settings.ini`. If UberDisk hits an error,
the details go to `%LOCALAPPDATA%\UberDisk\crash.log`, and the error message offers to copy them and open a GitHub
issue.

## Build and run

You need the .NET 10 SDK or newer (`dotnet --version`). The app targets .NET 10 and also runs on newer runtimes.

```
build.cmd            :: builds Release into .\publish and starts UberDisk.exe
build.cmd release    :: runs the tests, then builds the downloads into .\dist (UberDisk\UberDisk.exe, UberDisk-Setup.exe)
build.cmd new        :: builds the new (Avalonia) UI into .\publish-new and starts it
build.cmd release-new :: the same two downloads built from the new UI, into .\dist\new, for testing
```

On Ubuntu, `./build.sh release` runs the tests and builds the Linux download, `dist/uberdisk_<version>_amd64.deb`
(it needs `dpkg-deb`, which Ubuntu has). The version comes from `<Version>` in `Directory.Build.props`, for every build; put the `.deb` on the same
GitHub release as `UberDisk.exe`.

or by hand:

```
dotnet run --project src\UberDisk.App -c Release
dotnet test                                    :: core unit tests
```

No admin rights are needed. Run as administrator only if you want the "Unscanned (system / no access)" slice to shrink.

## Linux (preview)

UberDisk also runs on Linux (tested on Ubuntu 24.04).

**Install:** get `uberdisk_<version>_amd64.deb` from the [latest release](../../releases/latest) and open it (Files
offers to install it), or run `sudo apt install ./uberdisk_<version>_amd64.deb`. Start UberDisk from the app menu or
with `uberdisk`. It brings its own .NET, so there is nothing else to install. Remove it with `sudo apt remove uberdisk`.

**Updates:** at startup UberDisk asks GitHub whether there is a newer release. If there is, a note in the drive rail
offers **Download**, which gets the new `.deb` in your browser; open it to install over the old one. Nothing is
downloaded or installed without that click. Click the version number at the bottom left to check now or to turn the
startup check off.

**From source:** install the .NET 10 SDK with `sudo apt install dotnet-sdk-10.0` (Ubuntu 24.04 and newer) or with
Microsoft's [dotnet-install script](https://learn.microsoft.com/dotnet/core/install/linux-scripted-manual), then run:

```
./build.sh                                                          # builds into ./publish and starts it
dotnet run --project src/UberDisk.Avalonia -c Release
dotnet run --project src/UberDisk.Avalonia -c Release -- --demo    # made-up drives, nothing read from disk
```

What is different from Windows:

- **Drives** are your real mounts: `/`, `/home`, `/boot/efi`, USB disks under `/media` or `/run/media`. Snaps, tmpfs
  and bind mounts are hidden. A scan stays on one filesystem (like `du -x`), counts allocated blocks, and counts a
  hard-linked file once. Folders you can't read without root go into "Unscanned". Press **1–9** to pick a drive card
  (there are no drive letters); the other shortcuts are as on Windows.
- **Delete** moves the item to the desktop Trash (for your home: `~/.local/share/Trash`; on other disks:
  `<mount>/.Trash-<uid>`, or `<mount>/.Trash/<uid>` when the disk has a shared `.Trash` folder), so you can restore
  it from the Files app. The move is a single rename that never replaces anything, so nothing is ever deleted
  permanently. That needs a file system that can rename without replacing and records when files were created, such
  as ext4, btrfs, XFS or exFAT. Delete is refused on network shares, on removable flash media, and on NTFS disks
  mounted through ntfs-3g (Ubuntu's default for NTFS) or other FUSE file systems; delete those in the file manager.
  USB hard disks with a file system like the ones above are fine. Delete is also refused for folders with a symbolic
  link or another mount inside, and for items already in the Trash.
- **Open in file manager** (Ctrl+E) asks your file manager to highlight the item (Files, Dolphin, Nemo, …); if that
  doesn't work, it opens the folder.
- **Settings** are kept in `~/.config/UberDisk/settings.ini`, the **crash log** in `~/.local/share/UberDisk/crash.log`.

The Linux app is built with Avalonia and looks the same on Windows (the same `dotnet run` works there too). It will
later replace the WPF app. It brings its own fonts, Inter and Fluent UI System Icons, both under open licences (see
`src/UberDisk.Avalonia/Assets/Fonts`).

## How to use it

- **Drive rail (left):** every drive with label, type (NVMe SSD / SSD / HDD / USB …), fill bar, used and free space,
  and scan state. Click a card to switch; the active card has a rescan icon. Or press the drive letter.
- **Chart:** click a folder to zoom in, click the centre disc (or Backspace) to go up. Back/forward with Alt+←/→ or the
  mouse side buttons. The breadcrumb is clickable.
- **Hover** shows size on disk, % of parent, % of drive, and file/folder counts. **Right-click**: Zoom into folder,
  Open in Explorer (Ctrl+E), Copy path (Ctrl+C), Rescan this folder only, and **Delete**.
- **Delete** moves the right-clicked file or folder to the Recycle Bin after a confirmation that shows the full path,
  size and file count (Cancel is the default; Enter and Esc cancel). It is never offered for the drive root, the
  "Unscanned" segment, the "N smaller files" bundle, empty space or the free-space arc, or while a scan runs. Right
  before the Recycle Bin call every check runs again: same path as confirmed, still in the chart, same item on disk
  (not replaced), not a junction or symbolic link, and no link anywhere inside a folder. If anything changed, nothing
  is deleted. Paths over 259 characters are refused (the Recycle Bin can't take them).
  Network and removable drives are refused too (Windows may delete for good there). Afterwards the chart counts the
  item in the drive's $Recycle.Bin folder, where it still takes up space until the Recycle Bin is emptied.
- **Rescan / F5** rescans the current drive and turns into **Stop** while it runs. Stopping a rescan brings back the
  previous result.
- **Footer toggles:** *Colour* (colour always shows size, the biggest item in each folder strongest; the toggle picks the style: ember, ocean, aurora or sunset), *Free space*
  (shown: the circle is the whole disk, with free space as a dark arc), *Rings* (thin: deeper rings get thinner so each
  ring has the same area; even) and the scan animation.
- **Duplicates:** after each scan UberDisk looks for identical large files (same length and same SHA-256 of the whole
  content). Hovering a file that has copies draws lines to them; the **Duplicates** button highlights every group on
  the chart.

## What's inside

```
src/UberDisk.Core         no UI; unit-tested on any OS
  Scanning/Win32DirectoryReader.cs   one GetFileInformationByHandleEx(FileFullDirectoryInfo) call per 128 KB of
                                     entries, real allocated size from NTFS, \\?\ long paths, Unicode
  Scanning/ParallelScanner.cs        N worker threads share a folder stack; sizes roll up live so the chart can
                                     fill in while scanning; junctions/symlinks skipped; the 48 largest files per
                                     folder kept by name, the rest grouped into "N smaller files"
  Drives/DriveMeta.cs                drive list, NVMe/SSD/HDD detection (seek penalty + bus type, no admin)
  Drives/ScanCoordinator.cs          per-drive cache + scan queue (see below)
  Viz/SunburstLayout.cs              OverDisk's pie geometry: 12 o'clock start, clockwise, by size, 3 px threshold
  Viz/Palette.cs                     mockup A palette: hue per top-level folder, lighter with depth, files greyer
  Viz/Navigator.cs                   zoom path + back/forward history, kept as names so it survives rescans
  Updates/Updater.cs                 latest GitHub release, download + SHA-256 check, swap the running exe
  Scanning/LinuxDirectoryReader.cs   Linux reader: statx per entry, allocated blocks, stays on one filesystem
  Platform/Linux/                    mounts as drives (mountinfo, sysfs), libc calls
  Deleting/FreedesktopTrash.cs       move to the desktop Trash with rename(2), never deletes
src/UberDisk.Render       SkiaSharp renderer, no UI framework (shared by both apps and tools/Preview)
  SunburstPainter.cs                 all drawing; TiledRaster.cs draws a frame on several cores
src/UberDisk.App          WPF shell (layout B)
  SunburstView.cs                    mouse handling
  MainWindow.xaml(.cs)               drive rail, top bar, breadcrumb, hover card, context menu, keys
  MainWindow.Update.cs               update check at startup, the update note in the rail, install and restart
src/UberDisk.Avalonia     Avalonia shell for Linux (and Windows), same layout; will replace the WPF shell
tests/UberDisk.Core.Tests xUnit tests for scanner, layout, queue, palette
installer/                UberDisk.iss (Inno Setup, per-user, no admin) and UberDisk.Setup.proj, which fetches
                          the Inno Setup compiler from NuGet and builds dist\UberDisk-Setup.exe
tools/Preview             renders the chart to PNG headless (used to check the drawing without Windows)
```

### Performance

| OverDisk annoyance | What UberDisk does |
|---|---|
| GUI locks while scanning | Scans run on their own threads. The UI refreshes 4× a second from the live tree. |
| Switching drives rescans | Each drive's tree is kept for the session. Switching shows it instantly; only Rescan scans again. |
| No scan queue | On start the system drive scans first (foreground, full speed). All other fixed and USB drives then scan one after another in the background, with Windows background CPU/IO priority, and pause while a foreground scan runs. Switching to a drive that is mid-scan promotes it. |

SSDs get one and a half threads per physical core (4–16); HDDs get 2 threads, since parallel reads only make them seek.

### Not done yet

- **Incremental rescan** (USN journal) and **MFT reading** for WizTree-class speed. Both need admin rights; planned
  as an optional fast path, with today's scanner as the fallback.
- On Windows, hard links (WinSxS) are counted once per link, like Explorer does.

## Licence

MIT, see [LICENSE](LICENSE). UberDisk is an independent C# program inspired by OverDisk. It follows OverDisk's look and some of its layout rules (ring sizes, colouring by size), but contains no code or files from OverDisk.
