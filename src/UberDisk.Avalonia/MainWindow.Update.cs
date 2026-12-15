using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using UberDisk.Core.Updates;

namespace UberDisk.Avalonia;

/// <summary>
/// Updates from GitHub releases, notify only: a quiet check at startup (can be turned off) and a banner in the drive
/// rail when a newer release is out. On Linux, Download opens the release's .deb in the browser; elsewhere it opens
/// the release page. UberDisk never downloads or installs anything itself.
/// </summary>
public partial class MainWindow
{
    private const string Repo = "OleHalvor/UberDisk";
    private ReleaseInfo? _update;
    private bool _checking;

    private void StartUpdateCheck()
    {
        if (Demo.On || !AppSettings.CheckUpdates) return;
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
        if (_checking) return;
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
        UpdateDetail.Text = deb
            ? $"You have {App.Version}. Download the new .deb and open it to install."
            : $"You have {App.Version}.";
        ToolTip.SetTip(UpdateDownloadBtn, deb ? $"Download uberdisk_{v}_amd64.deb from GitHub" : "Open the release on GitHub");
        UpdateBanner.IsVisible = true;
    }

    private void UpdateDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (_update is not { } release) return;
        Shell.OpenUrl(OperatingSystem.IsLinux() && release.DebUrl is { } deb ? deb : release.PageUrl);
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
