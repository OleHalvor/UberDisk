# UberDisk .deb for Ubuntu Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `./build.sh release` builds `dist/uberdisk_<version>_amd64.deb`, a self-contained Ubuntu package with an
app-menu entry. The installed Linux app shows a "new version — Download" banner from GitHub releases.

**Architecture:**
- **Core:** `Updater.Parse` also reads the release's `.deb` asset.
- **Avalonia app:** gets the WPF update banner and version menu, in a notify-only form.
- **Packaging:** a bash `build.sh` stages a Debian tree from `packaging/linux/` plus a self-contained
  `dotnet publish -r linux-x64`, then runs `dpkg-deb --build --root-owner-group`.

**Tech Stack:** .NET 10, Avalonia 12.2.1, xunit, bash, dpkg-deb.

**Spec:** `docs/superpowers/specs/2026-12-15-ubuntu-deb-design.md`

## Global Constraints

- **Package:**
  - name `uberdisk`, file `uberdisk_<version>_amd64.deb`, `Architecture: amd64`.
  - `<version>` = `<Version>` of `src/UberDisk.Avalonia/UberDisk.Avalonia.csproj`.
- **Layout:**
  - app in `/usr/lib/uberdisk/` (folder publish, NOT single-file)
  - `/usr/bin/uberdisk` → symlink to `/usr/lib/uberdisk/UberDisk`
  - `/usr/share/applications/uberdisk.desktop`
  - `/usr/share/icons/hicolor/<N>x<N>/apps/uberdisk.png` for N in 16 24 32 48 64 128 256
  - `/usr/share/doc/uberdisk/copyright`
- **Updates are notify only.** On Linux the Download button opens the `.deb` URL in the browser. Never download,
  run or install anything from the app.
- **Windows behaviour unchanged.** `Updater.Parse` keeps reading `UberDisk.exe` exactly as today, and WPF files
  aren't touched.
- **Download URL rule.** Only `https://github.com/` URLs are accepted for any asset.
- **Demo mode** never checks for updates.
- **Environment:**
  - SDK in `~/.dotnet` (`export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH`).
  - No sudo.
  - Subagents can't write `/tmp`. Scratch goes in `/home/ole/.copilot/session-state/f298649a-fe9a-48c8-bd88-19183c20d523/files/`.
- **Commits:** no Co-authored-by trailer.

## Review Focus

1. **A release with `UberDisk.exe` but no `.deb`** (e.g. v0.4.0): `DebUrl` is null, and the Linux app shows no
   banner. *Test in Task 1 (`Parse` on `Latest`, the existing exe-only fixture).*
2. **Other `.deb` files on the same release** (an arm64 package, or a misnamed one): only
   `uberdisk_*_amd64.deb` is picked. *Test in Task 1.*
3. **Starting through the `/usr/bin/uberdisk` symlink** (menu, terminal): the app finds its files in
   `/usr/lib/uberdisk` and starts. *Check in Task 3: run the symlink in the extracted package.*
4. **WPF and Avalonia csproj versions differ**, so the `.deb` and `.exe` of one release would carry different
   versions: `build.sh release` refuses. *Check in Task 3.*
5. **No network / GitHub down at startup:** the startup check stays silent. "Check now" says it couldn't check,
   and doesn't crash. *Manual check in Task 2, with the check pointed at an unreachable URL in a throwaway build.*

---

### Task 1: Updater reads the `.deb` asset

**Files:**
- Modify: `src/UberDisk.Core/Updates/Updater.cs` (`ReleaseInfo`, `Parse`)
- Test: `tests/UberDisk.Core.Tests/UpdaterTests.cs`

**Interfaces:**
- Produces:
  - `ReleaseInfo` gains trailing members `string? DebUrl = null, long DebSize = 0, string? DebSha256 = null`
    (optional, so existing constructor calls compile).
  - `public const string DebAssetPattern` documents `uberdisk_*_amd64.deb`.
  - `public static bool IsDebAsset(string name)`: case-insensitive, true when the name starts with `uberdisk_`,
    ends with `_amd64.deb`, and has a non-empty middle.

- [ ] **Step 1: Write the failing tests.** Add the fixture `WithDeb`: tag `v0.5.0`, assets in this order:
  - `uberdisk_0.5.0_arm64.deb`
  - `UberDisk.exe`
  - `uberdisk_0.5.0_amd64.deb` (size 52000000, digest `sha256:ABCDEF…` 64 hex)
  - `uberdisk_0.5.0_amd64.deb.sig`

  Tests:
  - `ReadsTheDebAssetOfTheLatestRelease`: `DebUrl` == `.../download/v0.5.0/uberdisk_0.5.0_amd64.deb`,
    `DebSize` == 52000000, `DebSha256` is lower-case, and `ExeUrl` is still `.../UberDisk.exe`.
  - `ExeOnlyReleaseHasNoDeb`: `Parse(Latest).DebUrl` is null (Review Focus 1).
  - `[Theory] IsDebAsset`:
    - true: `uberdisk_0.5.0_amd64.deb`, `UberDisk_1.0.0_AMD64.DEB`
    - false: `uberdisk_0.5.0_arm64.deb`, `uberdisk__amd64.deb`, `uberdisk_0.5.0_amd64.deb.sig`,
      `other_0.5.0_amd64.deb` (Review Focus 2)
  - `DebFromOutsideGitHubIsIgnored`: a `.deb` asset whose `browser_download_url` is `https://evil.example/...`
    gives `DebUrl` null.
- [ ] **Step 2: Run and confirm FAIL.** `dotnet test --filter UpdaterTests` (compile error / failures).
- [ ] **Step 3: Implement.** In `Parse`, scan all assets: the exe match is unchanged; the first uploaded asset
  where `IsDebAsset` is true fills the `Deb*` values, using the same state, digest and GitHub-URL rules as the exe.
  Update the `ReleaseInfo` XML docs.
- [ ] **Step 4: Run `dotnet test -c Release`.** Expected: all pass. Also build `src/UberDisk.App` (WPF uses
  `ReleaseInfo`).
- [ ] **Step 5: Commit** `Updater: read the release's .deb asset`

### Task 2: Update banner and version menu in the Avalonia app

**Files:**
- Create: `src/UberDisk.Avalonia/MainWindow.Update.cs`, ported from `src/UberDisk.App/MainWindow.Update.cs`
  without self-replace.
- Modify:
  - `src/UberDisk.Avalonia/MainWindow.axaml`: the `UpdateBanner` block, ported from WPF `MainWindow.xaml` (the
    rail's bottom dock, above `RailStatus`), without the progress bar.
  - `src/UberDisk.Avalonia/MainWindow.axaml.cs`: replace `Version_Click` (`:576`), and call `StartUpdateCheck()`
    where WPF does.

**Interfaces:**
- Consumes: `Updater.GetLatestAsync`, `Updater.IsNewer`, `Updater.NewClient`, `ReleaseInfo.DebUrl`/`PageUrl`/`Tag`
  (Task 1); `AppSettings.CheckUpdates`/`SkipVersion`/`Save()`; `Shell.OpenUrl`; `MessageWindow`; `Demo.On`.
- Behaviour:
  - **Startup check:** runs 3 s after start, unless demo mode or `CheckUpdates` is off. If the latest release is
    newer and its `Tag` isn't `SkipVersion`, call `ShowUpdate`.
  - **Linux banner:**
    - Shown only when `DebUrl != null`.
    - Title `UberDisk {v} is available`.
    - Detail `You have {App.Version}. Download the new .deb and open it to install.`
    - Primary button `Download` (tooltip `Download uberdisk_{v}_amd64.deb from GitHub`) → `Shell.OpenUrl(DebUrl)`.
  - **Other OS banner:** the same banner, but Download → `Shell.OpenUrl(PageUrl)`, detail
    `You have {App.Version}.`
  - **Banner links:** Later hides it. What's new → `PageUrl`. Skip this version → saves `SkipVersion` and hides.
  - **Manual check:**
    - No newer release (or on Linux, newer but without a `.deb`): `MessageWindow`
      "You have the latest version, UberDisk {App.Version}."
    - Failure (network etc.): `MessageWindow` "UberDisk couldn't check for updates: {message}".
    - The startup check swallows failures silently.
  - **Version menu** (as WPF, a `ContextMenu` placed on top of the button):
    - "Check for updates now"
    - "Check for updates at startup" with a check glyph when on; toggles and saves
    - separator
    - "Releases on GitHub"
    - Demo mode shows only the last item.

- [ ] **Step 1: Implement** (UI port; there's no UI test project).
- [ ] **Step 2: Build.** `dotnet build src/UberDisk.Avalonia -c Release`, expecting 0 warnings. Then run
  `dotnet test -c Release`.
- [ ] **Step 3: Banner screenshot.** Make a throwaway change (NOT committed) that feeds `ShowUpdate` a fake
  `ReleaseInfo` with a `DebUrl`. Run on `DISPLAY=:1` and capture the window (xwd or a `RenderTargetBitmap` shot)
  into the session files folder. View it: the banner should match the WPF look in the rail. Then revert.
- [ ] **Step 4: Offline check (Review Focus 5).** In a throwaway build that points `GetLatestAsync` at an
  unreachable host:
  - the startup check writes nothing to `crash.log` and shows no dialog;
  - the manual check path shows the "couldn't check" message (verify by reading the code path or the screenshot).

  Revert, and report what was exercised.
- [ ] **Step 5: Commit** `Avalonia app: update banner (download the .deb) and version menu`

### Task 3: `build.sh` and the Debian package

**Files:**
- Create:
  - `build.sh` (mode 100755 in git)
  - `packaging/linux/uberdisk.desktop`
  - `packaging/linux/control.in`
  - `packaging/linux/copyright`
  - `packaging/linux/icons/<N>.png` for N in 16 24 32 48 64 128 256
  - `packaging/linux/extract-icons.py` (one-off: reads the `.ico`, writes the PNGs; kept for re-runs)
- Modify:
  - `src/UberDisk.Avalonia/UberDisk.Avalonia.csproj`: a `Condition="'$(UberDiskRelease)' == 'true'"` group that
    drops `.pdb` from publish (copy the WPF `DropPdbsFromRelease` target), and sets the Linux window class if
    needed for `StartupWMClass`.
  - `.gitignore`: `dist/` is already there. Add the staging folder if it's outside `dist/`.

**Interfaces:** `build.sh` (bash, `set -euo pipefail`, `cd "$(dirname "$0")"`):
- **Prerequisites:** fails with a clear message if `dotnet` or `dpkg-deb` is missing. Also try `~/.dotnet/dotnet`
  when `dotnet` isn't on PATH.
- **`./build.sh` (no args):** `dotnet publish src/UberDisk.Avalonia -c Release -o publish`, then start
  `publish/UberDisk` unless the argument is `--no-run`.
- **`./build.sh release`:**
  1. Read `<Version>` from the Avalonia and WPF csproj files. Fail with
     `Versions differ: Avalonia X, WPF Y` when they don't match (Review Focus 4).
  2. `dotnet test -c Release`.
  3. `rm -rf dist`.
  4. Publish into `dist/deb/usr/lib/uberdisk`:
     `dotnet publish src/UberDisk.Avalonia -c Release -r linux-x64 --self-contained -p:UberDiskRelease=true`.
  5. Stage the symlink, `.desktop`, icons and `copyright`.
  6. Fill `control.in` (`@VERSION@`, `@INSTALLED_SIZE@` = `du -sk` of the tree) into `dist/deb/DEBIAN/control`.
  7. Normalise permissions: dirs 755, files 644, `UberDisk` and `*.so` 755.
  8. `dpkg-deb --build --root-owner-group dist/deb dist/uberdisk_${VERSION}_amd64.deb`.
  9. Print the path and size.
- **`uberdisk.desktop`:** `Type=Application`, `Name=UberDisk`, `GenericName=Disk Usage Analyzer`,
  `Comment=See what takes up the space on your drives`, `Exec=uberdisk`, `Icon=uberdisk`, `Terminal=false`,
  `Categories=Utility;System;Filesystem;`, `Keywords=disk;space;usage;storage;sunburst;`, and `StartupWMClass` =
  the WM_CLASS the running window actually reports (check with `xprop WM_CLASS`).
- **`control.in`:**
  - `Package: uberdisk`, `Version: @VERSION@`, `Architecture: amd64`, `Section: utils`, `Priority: optional`
  - `Maintainer: OleHalvor <https://github.com/OleHalvor>`
  - `Homepage: https://github.com/OleHalvor/UberDisk`
  - `Installed-Size: @INSTALLED_SIZE@`
  - `Depends`: start from `libc6, libgcc-s1, libstdc++6, libssl3t64 | libssl3, libicu74 | libicu72 | libicu70 | libicu-dev, zlib1g, libfontconfig1, libx11-6, libice6, libsm6`.
    Adjust after checking: run `ldd` on every published `*.so` and the `UberDisk` host, map each needed system
    library to its Ubuntu 24.04 package with `dpkg -S`, and list what you added or removed in the report.
    InvariantGlobalization stays OFF.
  - `Description: Disk space viewer that shows a drive as a sunburst`, plus 2–3 lines of long description.
- **`copyright`:** DEP-5 format with three stanzas:
  - UberDisk: MIT, text from `LICENSE`
  - `usr/lib/uberdisk/Assets/Fonts`-equivalent notice for Inter: SIL OFL 1.1
  - Fluent UI System Icons: MIT

  Use the licence files in `src/UberDisk.Avalonia/Assets/Fonts/`.

- [ ] **Step 1: Extract the icons.** Run `python3 packaging/linux/extract-icons.py`. Expected: 7 PNGs whose sizes
  are confirmed with `file packaging/linux/icons/*.png`.
- [ ] **Step 2: Write the packaging files and `build.sh`.** Then `chmod +x build.sh` and
  `git update-index --chmod=+x build.sh` after adding.
- [ ] **Step 3: Build the package.** Run `./build.sh release`. Expected: tests pass, and
  `dist/uberdisk_0.4.0_amd64.deb` exists.
- [ ] **Step 4: Inspect the package.** Run `dpkg-deb --info` and `dpkg-deb -c`. Expected: the layout from the
  Global Constraints exists, `usr/bin/uberdisk -> ../lib/uberdisk/UberDisk`, there are no `.pdb` files, and the
  owner is root/root. Paste the output into the report.
- [ ] **Step 5: Run from the extracted package (Review Focus 3).**
  - Extract with `dpkg-deb -x` into the session files folder.
  - Run `DISPLAY=:1 <x>/usr/bin/uberdisk` for 15 s. Before that, re-point the absolute symlink to the extracted
    lib folder, or run the host through a relative symlink that copies the packaged one.
  - Expected: the window opens with no exception and no `crash.log` entry.
  - Check `xprop WM_CLASS` against `StartupWMClass`.
  - Close the app by PID.
- [ ] **Step 6: Lint.** If `lintian` is installed, run it and fix errors (warnings in the report). Otherwise, say
  it's not installed.
- [ ] **Step 7: Check the version guard.** Change the WPF `<Version>` temporarily. `./build.sh release` must stop
  with "Versions differ". Revert.
- [ ] **Step 8: Commit** `build.sh: build the Ubuntu .deb`

### Task 4: README

**Files:**
- Modify: `README.md`
  - At the top of the "Linux (preview)" section, add "Install": download `uberdisk_<version>_amd64.deb` from the
    latest release and open it (or `sudo apt install ./uberdisk_<version>_amd64.deb`). Start UberDisk from the app
    menu or with `uberdisk`. Remove it with `sudo apt remove uberdisk`.
  - Updates: the app tells you when a new version is out; Download gets the new `.deb`. You can turn the check off
    from the version label.
  - "Build and run": add `./build.sh` / `./build.sh release` next to `build.cmd`.
  - Release steps: both files go on the same GitHub release.

- [ ] **Step 1: Edit the README.** Keep the existing tone: short, second person.
- [ ] **Step 2: Commit** `README: install UberDisk on Ubuntu from the .deb`
