using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using UberDisk.Core.Updates;

namespace UberDisk.Avalonia;

/// <summary>
/// Updates from GitHub releases: a quiet check at startup (can be turned off) and a banner in the drive rail when a
/// newer release is out. On Windows the one-file download offers "Install and restart", which swaps in the release's
/// UberDisk.exe and starts it. On Linux, Download opens the release's .deb in the browser; a build that can't replace
/// itself opens the release page. Nothing is downloaded or installed without that click.
/// </summary>
public partial class MainWindow
{
    private const string Repo = "OleHalvor/UberDisk";
    private ReleaseInfo? _update;
    private bool _checking, _installing;

    /// <summary>The running exe, if this is the one-file Windows download that can replace itself (not a dev build).</summary>
    private static string? SelfExe
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            var exe = Environment.ProcessPath;
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            // A dev or framework-dependent build has UberDisk.dll beside the exe; swapping only the exe would break it.
            return File.Exists(Path.Combine(AppContext.BaseDirectory, "UberDisk.dll")) ? null : exe;
        }
    }

    private void StartUpdateCheck()
    {
        if (Demo.On) return;
        if (SelfExe is { } exe)
        {
            _ = Updater.CleanupAsync(exe); // UberDisk.exe.old from the last update
            if (OperatingSystem.IsWindows()) SyncInstalledVersion(exe);
        }
        if (!AppSettings.CheckUpdates) return;
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3)); // let the first scan get going
            await CheckForUpdateAsync(manual: false);
        });
    }

    /// <summary>Whether this release has something this OS can download: the .deb on Linux, the page elsewhere.</summary>
    private static bool Offers(ReleaseInfo release) => !OperatingSystem.IsLinux() || release.DebUrl != null;

    private async Task CheckForUpdateAsync(bool manual)
    {
        if (_checking || _installing) return;
        _checking = true;
        try
        {
            ReleaseInfo? latest;
            try
            {
                using var http = Updater.NewClient(App.Version);
                latest = await Updater.GetLatestAsync(http, Repo, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (manual) await MessageWindow.ShowAsync(this, "UberDisk", $"UberDisk couldn't check for updates: {ex.Message}");
                return;
            }
            if (latest == null || !Updater.IsNewer(latest, App.Version) || !Offers(latest))
            {
                if (manual) await MessageWindow.ShowAsync(this, "UberDisk", $"You have the latest version, UberDisk {App.Version}.");
                return;
            }
            if (!manual && string.Equals(AppSettings.SkipVersion, latest.Tag, StringComparison.OrdinalIgnoreCase)) return;
            ShowUpdate(latest);
        }
        finally
        {
            _checking = false;
        }
    }

    private void ShowUpdate(ReleaseInfo release)
    {
        _update = release;
        string v = release.Tag.TrimStart('v', 'V');
        UpdateTitle.Text = $"UberDisk {v} is available";
        bool deb = OperatingSystem.IsLinux();
        bool self = SelfExe != null && release.ExeUrl != null;
        UpdateDetail.Text = self
            ? $"You have {App.Version}. It downloads " + (release.ExeSize > 0 ? Core.Viz.Format.Bytes(release.ExeSize) + " " : "") +
              "from GitHub, then restarts UberDisk."
            : deb ? $"You have {App.Version}. Download the new .deb and open it to install."
            : $"You have {App.Version}.";
        UpdateDownloadBtn.Content = self ? "Install and restart" : "Download";
        ToolTip.SetTip(UpdateDownloadBtn, self ? "Replace this UberDisk.exe with the new one and restart"
            : deb ? $"Download uberdisk_{v}_amd64.deb from GitHub" : "Open the release on GitHub");
        UpdateButtons.IsVisible = UpdateLinks.IsVisible = true;
        UpdateProgress.IsVisible = false;
        UpdateBanner.IsVisible = true;
    }

    private async void UpdateDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (_update is not { } release || _installing) return;
        string? exe = SelfExe;
        if (exe == null || release.ExeUrl == null)
        {
            Shell.OpenUrl(OperatingSystem.IsLinux() && release.DebUrl is { } deb ? deb : release.PageUrl);
            return;
        }

        _installing = true;
        UpdateButtons.IsVisible = UpdateLinks.IsVisible = false;
        UpdateProgress.IsVisible = true;
        UpdateProgressFill.Width = 0;
        UpdateDetail.Text = "Downloading…";
        string download = exe + Updater.DownloadSuffix;
        try
        {
            // Created on the UI thread, so the reports arrive there.
            var progress = new Progress<double>(p =>
            {
                UpdateProgressFill.Width = Math.Max(0, UpdateProgress.Bounds.Width * p);
                UpdateDetail.Text = $"Downloading… {p * 100:0} %";
            });
            using (var http = Updater.NewClient(App.Version))
                await Updater.DownloadAsync(http, release, download, progress, CancellationToken.None);

            UpdateDetail.Text = "Restarting…";
            Updater.Swap(exe, download);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _installing = false;
            try { File.Delete(download); } catch { /* cleaned up next start */ }
            ShowUpdate(release);
            string why = ex is UnauthorizedAccessException
                ? $"UberDisk isn't allowed to replace itself in {Path.GetDirectoryName(exe)}."
                : $"The update didn't install: {ex.Message}";
            if (await MessageWindow.AskAsync(this, "UberDisk", why + "\n\nOpen the release on GitHub to download it by hand?", "Open GitHub", "Not now"))
                Shell.OpenUrl(release.PageUrl);
            return;
        }

        // The new exe is in place. Start it only once this window has closed, so settings and window place are saved first.
        string version = release.Tag.TrimStart('v', 'V');
        Closed += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
            }
            catch (Exception ex)
            {
                // No window is left to tell the user in; the crash log has the reason.
                App.LogNote($"UberDisk {version} is installed, but didn't start: {ex.Message}. Start it again from {exe}.");
            }
        };
        Close();
    }

    /// <summary>The uninstall entry UberDisk-Setup.exe writes (Inno Setup: AppId from installer\UberDisk.iss + "_is1").</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{C58BCDC3-D240-45E9-9853-868DAF129E2A}_is1";

    /// <summary>
    /// An installed copy updates itself by swapping its exe, like the portable one, so the version that Settings &gt;
    /// Apps shows would stay at the installed one. When this exe is the installed one, bring that entry up to date.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void SyncInstalledVersion(string exe)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            if (key?.GetValue("InstallLocation") is not string dir) return;
            if (!string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetDirectoryName(exe), StringComparison.OrdinalIgnoreCase)) return;
            if (key.GetValue("DisplayVersion") as string != App.Version) key.SetValue("DisplayVersion", App.Version);
        }
        catch { /* only cosmetic */ }
    }

    private void UpdateLater_Click(object? sender, RoutedEventArgs e) => UpdateBanner.IsVisible = false;

    private void UpdateNotes_Click(object? sender, RoutedEventArgs e)
    {
        if (_update != null) Shell.OpenUrl(_update.PageUrl);
    }

    private void UpdateSkip_Click(object? sender, RoutedEventArgs e)
    {
        if (_update == null) return;
        AppSettings.SkipVersion = _update.Tag;
        AppSettings.Save();
        UpdateBanner.IsVisible = false;
    }

    /// <summary>The version button in the rail: check now, the startup-check switch, and the releases page.</summary>
    private void Version_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Top };
        if (!Demo.On)
        {
            menu.Items.Add(Item(Icons.Sync, "Check for updates now", null, () => _ = CheckForUpdateAsync(manual: true)));
            menu.Items.Add(Item(AppSettings.CheckUpdates ? Icons.Check : "", "Check for updates at startup", null, () =>
            {
                AppSettings.CheckUpdates = !AppSettings.CheckUpdates;
                AppSettings.Save();
            }));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item(Icons.OpenLink, "Releases on GitHub", null, () => Shell.OpenUrl(App.RepoUrl + "/releases")));
        menu.Open(VersionButton);
    }
}
