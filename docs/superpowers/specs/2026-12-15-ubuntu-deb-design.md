# UberDisk for Ubuntu as a .deb download — design

## Intent

UberDisk runs natively on Linux now, but only from source with `dotnet run`. Ole wants a proper download on the
GitHub releases page: an Ubuntu package that anyone can install and that shows up in the app menu like any other
app. He also wants the installed app to tell people when a newer release is out.

## Goals

- **The download:** `build.sh release`, run on Ubuntu, produces `dist/uberdisk_<version>_amd64.deb`. Ole uploads
  it to the same GitHub release as `UberDisk.exe`.
- **Installing:** the `.deb` installs with a double-click in Files or with `sudo apt install ./uberdisk_….deb`.
  After that:
  - UberDisk is in the app menu with its icon.
  - The `uberdisk` command starts it.
  - It can be removed with `sudo apt remove uberdisk`.
- **No .NET needed:** the package is self-contained, so users don't install .NET.
- **Update notice:** the installed Linux app checks GitHub at startup, like Windows does.
  - If a newer release has a `.deb`, the drive rail shows a banner with Download, What's new, Skip this version
    and Later. Download opens the `.deb` link in the browser.
  - The user installs the new package themselves.
- **Version label:** clicking it offers "check now" and turning the startup check on or off, as in WPF.

## Non-goals

- Installing updates from inside the app (no `pkexec`, no apt calls from UberDisk).
- CI / GitHub Actions. Releases are still built by hand: `build.cmd release` on Windows, `build.sh release` on
  Ubuntu.
- AppImage, Snap, Flatpak, an apt repository / PPA, arm64 packages, package signing.
- Other distros (Fedora RPM etc.). The `.deb` targets Ubuntu 24.04 and later, and likely Debian 12+.
- Changing the Windows release or the WPF updater.

## Anti-goals

- Windows updating must not change or break. `Updater.Parse` keeps finding `UberDisk.exe` exactly as today.
- No path where the Linux app downloads and runs or installs anything by itself.
- A package that installs but fails to start on a clean Ubuntu 24.04 because a library is missing.

## Constraints and current state

- `build.cmd release` (Windows) runs the tests, then publishes WPF self-contained single-file into
  `dist\UberDisk\` and zips it.
- **Releases:** GitHub releases v0.2.0–v0.4.0 hold `UberDisk.exe` (+ zip). The version is `<Version>` in both app
  csproj files (0.4.0).
- **App:** the Avalonia app is `src/UberDisk.Avalonia` (assembly `UberDisk`, `net10.0`). It runs as WinExe and
  uses SkiaSharp/HarfBuzz native libraries, which publish brings in for linux-x64.
- **Updater (`src/UberDisk.Core/Updates/Updater.cs`):**
  - `Parse(json)` reads the latest release.
  - It records only the asset named `UberDisk.exe` (`ExeUrl`, `ExeSize`, `ExeSha256`).
  - Only `https://github.com/` download URLs are accepted.
  - `GetLatestAsync`, `IsNewer` and `ParseVersion` exist. Tests are in `tests/UberDisk.Core.Tests/UpdaterTests.cs`.
- **WPF update UI (`src/UberDisk.App/MainWindow.Update.cs` + `MainWindow.xaml` `UpdateBanner`):**
  - A startup check runs 3 s after start, only if `AppSettings.CheckUpdates` is on.
  - The banner shows title and detail, Install and restart, Later, What's new and Skip this version.
  - `Version_Click` offers check now / startup check on/off / release notes.
- **Avalonia app today:**
  - It keeps `check-updates` / `skip-version` in `AppSettings` but has no banner.
  - `Version_Click` just opens `/releases`.
  - It has `Shell.OpenUrl` and `MessageWindow`.
- **Icon:** `src/UberDisk.App/Assets/UberDisk.ico` contains 16, 24, 32, 48, 64, 128 and 256 px images. There is
  no ImageMagick on this machine.
- **Tools:** `dpkg-deb` is available. The .NET 10 SDK is in `~/.dotnet` (no passwordless sudo).

## Approaches considered (how the .deb is made)

1. **`dpkg-deb` with a staging folder built by `build.sh` (chosen).** No new tools, and the whole layout is
   readable in one script.
2. **`dotnet deb` (Packaging.Targets).** Less script, but a lightly maintained third-party tool with less
   control over the layout.
3. **`fpm`.** Needs Ruby plus a gem just for this.

Other decisions:

- Format: `.deb` (Ole) over AppImage (needs libfuse2 on 24.04, no menu entry).
- Release process: local `build.sh release` (Ole) over GitHub Actions.
- Updates: notify only (Ole) over in-app install via pkexec.

## Decided

- **`build.sh`** (repo root, executable, bash, `set -euo pipefail`), mirroring `build.cmd`:
  - `./build.sh`: publish the Avalonia app (Release) into `./publish` and start it.
  - `./build.sh release`:
    - `dotnet test -c Release`
    - wipe `dist/`
    - `dotnet publish src/UberDisk.Avalonia -c Release -r linux-x64 --self-contained -p:UberDiskRelease=true` into a
      staging tree
    - `dpkg-deb --build --root-owner-group` → `dist/uberdisk_<version>_amd64.deb`
    - print the path
  - `<version>` is read from the Avalonia csproj `<Version>`.
  - It fails clearly if `dotnet` or `dpkg-deb` is missing.
- **Package layout:**
  - `/usr/lib/uberdisk/` holds the published app: a normal folder publish, not single-file, so nothing unpacks to
    a temp folder at start.
  - `/usr/bin/uberdisk` is a symlink to `/usr/lib/uberdisk/UberDisk`.
  - `/usr/share/applications/uberdisk.desktop` sets Name UberDisk, GenericName "Disk usage analyzer", a Comment,
    `Exec=uberdisk`, `Icon=uberdisk`, Categories `Utility;System;Filesystem;` and `StartupWMClass` matching the
    window.
  - `/usr/share/icons/hicolor/<N>x<N>/apps/uberdisk.png` is installed for each size in the `.ico`.
  - `/usr/share/doc/uberdisk/copyright` contains the MIT licence plus the Inter (OFL) and Fluent icons (MIT)
    notices.
- **`DEBIAN/control`:**
  - `Package: uberdisk`, `Version`, `Architecture: amd64`, `Section: utils`, `Priority: optional`
  - `Maintainer` (OleHalvor + GitHub URL), `Homepage`, `Installed-Size`
  - `Description` short + long
  - `Depends`: the libraries a self-contained .NET + Avalonia X11 app loads on Ubuntu 24.04:
    - libc6, libgcc-s1, libstdc++6
    - libicu (any version: `libicu74 | libicu72 | libicu70 | …`), or none if the builder chooses
      InvariantGlobalization (see Left to the builder)
    - libssl3 (HTTPS update check)
    - libfontconfig1, libx11-6, libice6, libsm6
    - zlib1g
    - Anything else the builder finds missing on a clean system.
- **Update check (Core):**
  - `ReleaseInfo` gains the `.deb` asset: `DebUrl`, `DebSize`, `DebSha256`, matched by the name pattern
    `uberdisk_*_amd64.deb`.
  - The same GitHub-URL rule applies.
  - Exe parsing is unchanged. New `UpdaterTests` cover the `.deb` cases.
- **Update UI (Avalonia):**
  - Port the WPF banner and `Version_Click` from `MainWindow.Update.cs` / `MainWindow.xaml` into
    `src/UberDisk.Avalonia/MainWindow.Update.cs` + `MainWindow.axaml`, with the same timing, settings and wording.
  - On Linux the primary button is **Download** (opens `DebUrl`; the banner shows only if the release has a
    `.deb`). There is no install.
  - When the Avalonia app runs on Windows: the banner offers "Download" of the release page (no self-replace
    yet; that's for the later WPF replacement).
  - The demo mode never checks.

## My calls (Ole didn't decide these; correct if wrong)

- **Package name and paths:** package name `uberdisk` (lower case, Debian rules); install under `/usr/lib/uberdisk`
  (`/opt` is for third-party add-ons; `/usr/lib` is the usual place for a packaged app's private files).
- **Icons:** extract the PNGs from the `.ico` once and commit them under `packaging/linux/icons/` (with a small
  script or one-off Python, no ImageMagick needed), rather than converting at every build.
- **Packaging files:** packaging files live in `packaging/linux/` (`uberdisk.desktop`, `control` template,
  `copyright`, icons).
- **README:** the Linux section gains "Install: download `uberdisk_<version>_amd64.deb` from Releases and open it",
  keeping the build-from-source instructions below.
- **Release notes:** a release note line for Ole's release text isn't part of this work.
- **Source builds:** a source build (`dotnet run`) on Linux checks for updates exactly like the installed package
  (one code path; the startup check can be turned off from the version label).

## Left to the builder

- The exact `Depends` list. Verify with `ldd` on the published native libraries and by installing the `.deb` in a
  clean `ubuntu:24.04` container if Docker/Podman is available. Otherwise reason from the published files and say
  so.
- Whether to set `InvariantGlobalization=true` to drop the ICU dependency (check what number/date formatting the
  UI relies on first).
- Whether to trim (`PublishTrimmed`). Default: no, since Avalonia and reflection make trimming risky.
- Checking the package with `lintian` if available (not required), and `dpkg-deb --info/--contents` output in the
  report.

## Done when

- `./build.sh release` on this machine produces `dist/uberdisk_0.4.0_amd64.deb` (or the current version).
- `sudo apt install ./dist/uberdisk_….deb` installs it. Ole runs this step; the agent has no sudo, so it checks
  the contents with `dpkg-deb -c`, and by running `/usr/lib/uberdisk/UberDisk` from an extracted copy.
- UberDisk shows in the app menu with its icon and starts. `sudo apt remove uberdisk` removes it.
- With a release JSON that has a newer version and a `.deb` asset, the Linux app shows the banner, and Download
  opens the `.deb` URL. This is covered by unit tests on `Updater.Parse` plus a manual check.
- `dotnet test` passes. The Windows `UberDisk.exe` update path is unchanged (existing tests pass).
