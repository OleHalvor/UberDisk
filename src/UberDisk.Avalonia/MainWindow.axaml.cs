using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using UberDisk.Core.Drives;
using UberDisk.Core.Model;
using UberDisk.Core.Platform;
using UberDisk.Core.Viz;
using UberDisk.Render;

namespace UberDisk.Avalonia;

public partial class MainWindow : Window
{
    private readonly ScanCoordinator _scans = Demo.NewCoordinator();
    private readonly ObservableCollection<DriveCard> _cards = new();
    private readonly Dictionary<string, Navigator> _nav = new(PathCompare.Comparer);
    private readonly DispatcherTimer _tick;
    private string? _active;
    private DirNode? _shownTree;
    private bool _wasScanning;

    public MainWindow()
    {
        InitializeComponent();
        if (Demo.ShotsDir != null) ShowActivated = false; // don't take the keyboard from whoever is at the PC
        DriveList.ItemsSource = _cards;

        Chart.SegmentClicked += OnSegmentClicked;
        Chart.CenterClicked += () => Nav?.Up();
        Chart.HoverChanged += OnHoverChanged;
        VersionText.Text = $"UberDisk {App.Version}";
        ApplyViewSettings();

        // Scan events arrive on worker threads; just poke the UI.
        _scans.Changed += _ => Dispatcher.UIThread.Post(UpdateAll, DispatcherPriority.Background);

        // While anything scans, refresh the cards and the live chart a few times a second.
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => OnTick());

        Opened += async (_, _) => await StartAsync();
        Footer.SizeChanged += (_, _) => FitFooter();
    }

    private Navigator? Nav => _active != null && _nav.TryGetValue(_active, out var n) ? n : null;
    private DriveSession? ActiveSession => _active != null ? _scans.Sessions.FirstOrDefault(s => string.Equals(s.Meta.Root, _active, PathCompare.Comparison)) : null;

    // ======================= Startup and drives =======================

    private async Task StartAsync()
    {
        var drives = await Task.Run(Demo.ListDrives);
        _scans.UpdateDrives(drives);
        SyncCards();

        // Open the system drive (or the first ready fixed drive), then queue the rest in the background.
        string sys = Demo.On ? "C:\\" : OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\" : "/";
        var first = drives.FirstOrDefault(d => d.IsReady && string.Equals(d.Root, sys, PathCompare.Comparison))
                    ?? drives.FirstOrDefault(d => d.IsReady && d.AutoScan)
                    ?? drives.FirstOrDefault(d => d.IsReady);
        if (first != null) Activate(first.Root);
        _scans.QueueAllInBackground();
        _tick.Start();
        UpdateAll();
        if (Demo.ShotsDir is { } shots) await TakeDemoShotsAsync(shots);
    }

    private void SyncCards()
    {
        var roots = _scans.Sessions.Select(s => s.Meta.Root).OrderBy(r => r, PathCompare.Comparer).ToList();
        foreach (var gone in _cards.Where(c => !roots.Contains(c.Root, PathCompare.Comparer)).ToList())
            _cards.Remove(gone);
        for (int i = 0; i < roots.Count; i++)
        {
            int at = _cards.ToList().FindIndex(c => string.Equals(c.Root, roots[i], PathCompare.Comparison));
            if (at < 0) _cards.Insert(i, new DriveCard(roots[i]));
            else if (at != i) _cards.Move(at, i);
        }
    }

    private void Activate(string root)
    {
        var s = _scans.Sessions.FirstOrDefault(x => string.Equals(x.Meta.Root, root, PathCompare.Comparison));
        if (s == null || !s.Meta.IsReady) return;
        _active = s.Meta.Root;
        if (!_nav.ContainsKey(_active))
        {
            var nav = new Navigator();
            nav.Changed += () => { if (Nav == nav) UpdateView(); };
            _nav[_active] = nav;
        }
        _scans.Activate(_active);
        HideHoverCard();
        UpdateAll();
    }

    // ======================= Refresh =======================

    /// <summary>How far round the circle a running scan has got: its progress (time-based on a rescan),
    /// held below a full turn until the scan really finishes.</summary>
    private static double ScanFill(DriveSession s) => Math.Clamp(s.Progress, 0.02, 0.99);

    private void OnTick()
    {
        bool anyScanning = _scans.Sessions.Any(s => s.State == ScanState.Scanning);
        if (anyScanning || _wasScanning) UpdateAll();
        else UpdateCards(); // keeps "scanned 2 min ago" current
        _wasScanning = anyScanning;
    }

    private void UpdateAll()
    {
        UpdateCards();
        UpdateView();
    }

    private void UpdateCards()
    {
        var now = DateTime.Now;
        foreach (var c in _cards)
        {
            var s = _scans.Sessions.FirstOrDefault(x => string.Equals(x.Meta.Root, c.Root, PathCompare.Comparison));
            if (s != null) c.Update(s, string.Equals(c.Root, _active, PathCompare.Comparison), now);
        }
        int queued = _scans.Sessions.Count(s => s.State == ScanState.Queued);
        var bg = _scans.Sessions.FirstOrDefault(s => s.State == ScanState.Scanning && !string.Equals(s.Meta.Root, _active, PathCompare.Comparison));
        RailStatus.Text = bg != null
            ? $"Scanning {bg.Meta.Letter} in the background{(queued > 0 ? $", {queued} more queued" : "")}."
            : queued > 0 ? $"{queued} drive{(queued == 1 ? "" : "s")} queued." : "";
    }

    /// <summary>Syncs the chart, centre text, breadcrumb, nav buttons and Rescan/Stop with the active drive.</summary>
    private void UpdateView()
    {
        var s = ActiveSession;
        var nav = Nav;
        if (s == null || nav == null)
        {
            Chart.Show(null, null);
            Chart.CenterText = null;
            EmptyText.Text = "No drive selected";
            EmptyText.IsVisible = true;
            return;
        }

        var tree = s.Tree;
        bool scanning = s.State == ScanState.Scanning;
        EmptyText.IsVisible = tree == null;
        EmptyText.Text = s.State == ScanState.Stopped ? "Scan stopped. Press Rescan to scan this drive." : "";

        var center = tree != null ? nav.Resolve(tree) : null;
        // Smooth styles, during a rescan: reveal the last finished result instead of the half-built new tree,
        // whose folders turn up in whatever order the scan reaches them. The new result glides in when the scan
        // ends (usually only small changes). Drive view: the reveal follows the scan's progress. Zoomed in: it
        // follows how much of that folder has been read again, by size (the zoomed folder is scanned first).
        var liveCenter = center;
        double fill = 1;
        if (scanning && Chart.Smooth && center != null && s.PreviousTree is { } previous)
        {
            var prevCenter = nav.Resolve(previous);
            if (center == tree)
            {
                tree = center = previous;
                fill = ScanFill(s);
            }
            else if (Navigator.PathOf(prevCenter).Length == Navigator.PathOf(center).Length && prevCenter.Size > 0)
            {
                fill = Math.Clamp((double)center.Size / prevCenter.Size, 0.02, 0.99);
                tree = previous;
                center = prevCenter;
            }
        }
        else if (scanning && center != null && center == tree)
        {
            fill = ScanFill(s); // first scan, or Quick
        }
        bool treeChanged = tree != _shownTree;
        _shownTree = tree;
        Chart.Live = scanning;
        Chart.Fill = fill;
        var meta = s.Meta;
        Chart.FreeFraction = ShowFree && meta.TotalBytes > 0 ? (double)meta.FreeBytes / meta.TotalBytes : 0;
        // Centre counts up from the live scan even while the previous result is drawn.
        Chart.CenterText = CenterFor(s, liveCenter);
        if (treeChanged || center != Chart.CenterNode) Chart.Show(tree, center);
        // Always re-read the tree: when a scan finishes the tree object is the same, but its children are
        // re-sorted and final, and the unscanned-space slice is added.
        else Chart.Refresh(relayout: true);

        // Breadcrumb. Rebuilt only when the path changes: rebuilding it on every refresh tick during a scan
        // replaced the buttons between mouse down and up, so clicks on it got lost.
        var shownPath = center != null ? Navigator.PathOf(center) : Array.Empty<string>();
        string crumbKey = s.Meta.Root + "|" + string.Join("|", shownPath);
        if (crumbKey != _crumbKey)
        {
            _crumbKey = crumbKey;
            BuildCrumbs(s, nav, shownPath);
        }

        BackBtn.IsEnabled = nav.CanGoBack;
        ForwardBtn.IsEnabled = nav.CanGoForward;
        UpBtn.IsEnabled = center?.Parent != null;

        // Rescan becomes Stop while the active drive scans.
        if (scanning)
        {
            RescanBtn.Tag = "stop";
            RescanIcon.Text = Icons.Stop;
            RescanText.Text = "Stop";
            ProgressBox.IsVisible = true;
            ProgressFill.Width = Math.Round(ProgressBox.Width * s.Progress);
        }
        else
        {
            RescanBtn.Tag = null;
            RescanIcon.Text = Icons.Rescan;
            RescanText.Text = $"Rescan {s.Meta.Letter}";
            ProgressBox.IsVisible = false;
        }

        ScanInfo.Text = s.State switch
        {
            ScanState.Done when tree != null =>
                $"{s.Meta.Letter} scanned in {Format.Duration(s.LastScanDuration)} · {Format.Count(tree.FileCount)} files · {Format.Count(tree.DirCount)} folders",
            ScanState.Scanning when s.Job is { } j =>
                $"{Format.Count(j.FoldersRead)} folders read · {Format.Duration(j.Elapsed)}",
            _ => "",
        };
        FitFooter();
    }

    private string? _crumbKey;

    private void BuildCrumbs(DriveSession s, Navigator nav, string[] shownPath)
    {
        Crumbs.Children.Clear();
        var parts = new List<(string text, string[] path)> { (s.Meta.Root, Array.Empty<string>()) };
        for (int i = 0; i < shownPath.Length; i++) parts.Add((shownPath[i], shownPath[..(i + 1)]));
        // Collapse the middle of very deep paths.
        int skipFrom = parts.Count > 7 ? 2 : int.MaxValue, skipTo = parts.Count - 4;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i >= skipFrom && i <= skipTo)
            {
                if (i == skipFrom) Crumbs.Children.Add(Sep("…"));
                continue;
            }
            if (i > 0) Crumbs.Children.Add(Sep("›"));
            var (text, path) = parts[i];
            var b = new Button
            {
                Content = text.Length > 40 ? text[..38] + "…" : text,
                Theme = (ControlTheme)Resource("CrumbButton"),
                Tag = i == parts.Count - 1 ? "current" : null,
            };
            ToolTip.SetTip(b, text);
            b.Click += (_, _) => nav.Go(path);
            Crumbs.Children.Add(b);
        }
    }

    private static TextBlock Sep(string t) => new()
    {
        Text = t,
        Margin = new Thickness(4, 0, 4, 0),
        Foreground = (IBrush)Resource("TextFaint"),
        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
    };

    private static object Resource(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) && value != null
            ? value
            : throw new KeyNotFoundException("No resource " + key);

    private static CenterText? CenterFor(DriveSession s, DirNode? center)
    {
        var m = s.Meta;
        if (center == null) return null;
        if (s.State == ScanState.Scanning && center.Parent == null)
        {
            var left = s.Remaining is { } r ? " · " + Format.Remaining(r) : "";
            string waiting = s.Job?.IsPaused == true ? " · waiting" : "";
            return new CenterText(null, $"Scanning {m.Letter}",
                $"{Format.Bytes(center.Size)} · {Format.Count(center.FileCount)} files",
                $"{s.Progress * 100:0} %{left}{waiting}");
        }
        if (center.Parent == null)
        {
            return new CenterText(null, m.Letter,
                $"{Format.Bytes(m.UsedBytes)} used",
                $"of {Format.Bytes(m.TotalBytes)} · {Format.Bytes(m.FreeBytes)} free");
        }
        string parentName = center.Parent.Parent == null ? m.Letter : center.Parent.Name;
        double ofDrive = m.UsedBytes > 0 ? (double)center.Size / m.UsedBytes : 0;
        return new CenterText($"↑ Up to {parentName}", center.Name, Format.Bytes(center.Size),
            $"{Format.Percent(ofDrive)} of {m.Letter}");
    }

    // ======================= Chart interaction =======================

    private void OnSegmentClicked(Segment seg)
    {
        switch (seg.Node)
        {
            case DirNode { IsSynthetic: true }:
                return;
            case DirNode d:
                Nav?.ZoomTo(d);
                break;
            case FileNode f when f.Parent != null && f.Parent != Chart.CenterNode:
                Nav?.ZoomTo(f.Parent);
                break;
        }
    }

    private void OnHoverChanged(Segment? seg, Point p)
    {
        if (seg is { } s)
        {
            HcName.Text = s.Node.Name;
            HcSize.Text = Format.Bytes(s.Node.Size);
        }
        else if (Chart.HoverFree && ActiveSession is { } fs)
        {
            HcName.Text = "Free space";
            HcSize.Text = $"{Format.Bytes(fs.Meta.FreeBytes)} · {Format.Percent(fs.Meta.TotalBytes > 0 ? (double)fs.Meta.FreeBytes / fs.Meta.TotalBytes : 0)} of {fs.Meta.Letter}";
        }
        else { HideHoverCard(); return; }

        HoverCard.IsVisible = true;
        HoverCard.Measure(Size.Infinity);
        double w = HoverCard.DesiredSize.Width, h = HoverCard.DesiredSize.Height;
        double hostW = ChartHost.Bounds.Width, hostH = ChartHost.Bounds.Height;
        // Centred right under the cursor, so the name sits where the eyes already are.
        // Only pushed aside where the window edge would cut it off.
        double x = p.X - w / 2;
        double y = p.Y + 24;
        if (y + h > hostH - 8) y = p.Y - h - 12;
        x = Math.Min(x, hostW - w - 8);
        Canvas.SetLeft(HoverCard, Math.Max(8, x));
        Canvas.SetTop(HoverCard, Math.Max(8, y));
    }

    private void HideHoverCard() => HoverCard.IsVisible = false;

    // ======================= Commands =======================

    private void Back_Click(object? sender, RoutedEventArgs e) => Nav?.Back();
    private void Forward_Click(object? sender, RoutedEventArgs e) => Nav?.Forward();
    private void Up_Click(object? sender, RoutedEventArgs e) => Nav?.Up();

    // ======================= View settings =======================

    /// <summary>Free space shown as an empty arc in the drive view (the WPF app's default).</summary>
    private bool ShowFree { get; } = true;

    /// <summary>Applies the chart's look (the WPF app's defaults) and labels the footer toggles to match.</summary>
    private void ApplyViewSettings()
    {
        Chart.AnimationStyle = ScanAnimation.Spiral;
        AnimToggle.Content = $"Animation: {Chart.AnimationStyle.ToString().ToLowerInvariant()}";
        Chart.Colors = SizeStyle.Ember;
        ColorToggle.Content = $"Colour: {Chart.Colors.ToString().ToLowerInvariant()}";
        Chart.RingStyle = RingStyle.Thinning;
        RingToggle.Content = Chart.RingStyle == RingStyle.Even ? "Rings: even" : "Rings: thin";
        FreeToggle.Content = ShowFree ? "Free space: shown" : "Free space: hidden";
        FitFooter();
    }

    /// <summary>Hides the shortcut hints when the window is too narrow for them and the scan info together.</summary>
    private void FitFooter()
    {
        var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
        Hints.Measure(any);
        ScanInfo.Measure(any);
        Toggles.Measure(any);
        bool fits = Hints.DesiredSize.Width + ScanInfo.DesiredSize.Width + Toggles.DesiredSize.Width + 48 <= Footer.Bounds.Width;
        // Opacity, not IsVisible: a hidden control measures as zero, and the next fit check needs its width.
        Hints.Opacity = fits ? 1 : 0;
    }
}
