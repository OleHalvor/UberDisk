using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UberDisk.Core.Drives;
using UberDisk.Core.Duplicates;
using UberDisk.Core.Model;
using UberDisk.Core.Platform;
using UberDisk.Core.Viz;
using UberDisk.Render;

namespace UberDisk.Avalonia;

/// <summary>
/// Duplicate finder: the Duplicates toggle in the top bar, the groups side panel, and what the chart shows.
/// Read-only. Runs on demand for the drive being looked at, in the background, waiting while any drive scans.
/// </summary>
public partial class MainWindow
{
    private sealed class DupState
    {
        public DirNode? Tree;
        public long MinSize;
        public DuplicateFinder? Running;
        public DuplicateResult? Result;
        public string? Error;
    }

    private static readonly long[] DupMinSizes = { 100L << 20, 500L << 20, 1L << 30 };
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private bool _dupOn;
    private readonly Dictionary<string, DupState> _dups = new(PathCompare.Comparer);
    private readonly HashCache _hashCache = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UberDisk", "hashes.tsv"));
    private object? _dupListFor;

    private DupState? ActiveDup => _active != null && _dups.TryGetValue(_active, out var d) ? d : null;

    private void Dup_Click(object? sender, RoutedEventArgs e) => SetDuplicateMode(!_dupOn);
    private void DupClose_Click(object? sender, RoutedEventArgs e) => SetDuplicateMode(false);

    private void SetDuplicateMode(bool on)
    {
        _dupOn = on;
        if (!on) Chart.SelectedGroup = null;
        EnsureDuplicates();
        UpdateDuplicateUi();
        UpdateView();
    }

    private void DupMin_Click(object? sender, RoutedEventArgs e)
    {
        int i = Array.IndexOf(DupMinSizes, AppSettings.DuplicateMinSize);
        AppSettings.DuplicateMinSize = DupMinSizes[(i + 1) % DupMinSizes.Length];
        AppSettings.Save();
        Chart.SelectedGroup = null;
        EnsureDuplicates();
        UpdateDuplicateUi();
    }

    /// <summary>Starts a search for the active drive when its tree or the minimum size changed. Cheap to call often.</summary>
    private void EnsureDuplicates()
    {
        // Runs after every finished scan, also with the Duplicates view off, so hovering a file shows its copies.
        // Cheap after the first time: unchanged files come from the hash cache.
        if (ActiveSession is not { } s || s.Tree is not { } tree || s.State != ScanState.Done) return;
        if (!_dups.TryGetValue(s.Meta.Root, out var st)) _dups[s.Meta.Root] = st = new DupState();
        long min = AppSettings.DuplicateMinSize;
        if (st.Tree == tree && st.MinSize == min && (st.Running != null || st.Result != null || st.Error != null)) return;

        // Only this drive's older search is stopped. Another drive's search goes on: stopping it threw away the file
        // it was halfway through, and it started over from that file when its drive was picked again. Each search is
        // one background-priority thread reading its own drive.
        st.Running?.Cancel();
        st.Running = null;
        if (st.MinSize != min) st.Result = null; // a different minimum size: old groups would mislead
        st.Tree = tree;
        st.MinSize = min;
        st.Error = null;
        if (Demo.On)
        {
            st.Result = UberDisk.Core.Demo.DemoDisk.FindDuplicates(tree, min); // the demo files have no content to read
            return;
        }
        var finder = new DuplicateFinder(tree, new DuplicateOptions
        {
            MinSize = min,
            Cache = _hashCache,
            // Runs on the search's thread: AnyScanning takes the coordinator's lock, so it never reads the drive list
            // while the UI thread changes it (a drive plugged in or removed).
            Busy = () => _scans.AnyScanning,
        });
        st.Running = finder;
        finder.RunAsync().ContinueWith(t =>
        {
            // Finished, stopped or failed: keep the hashes made so far (the cache also saves itself every 30 s).
            _hashCache.Save();
            Dispatcher.UIThread.Post(() => OnDuplicatesDone(st, finder, t));
        });
    }

    private void OnDuplicatesDone(DupState st, DuplicateFinder finder, Task<DuplicateResult> t)
    {
        if (st.Running != finder) return; // superseded
        st.Running = null;
        if (t.IsCompletedSuccessfully)
        {
            st.Result = t.Result;
            // The panel's selection only belongs to the drive on screen.
            if (_active != null && _dups.TryGetValue(_active, out var shown) && shown == st) Chart.SelectedGroup = null;
        }
        else if (!t.IsCanceled) st.Error = t.Exception?.GetBaseException().Message;
        UpdateDuplicateUi();
        UpdateView();
    }

    /// <summary>On close: stop the searches and keep the hashes made so far.</summary>
    private void StopDuplicatesAndSave()
    {
        foreach (var d in _dups.Values) d.Running?.Cancel();
        if (!Demo.On) _hashCache.Save();
    }

    /// <summary>Badge, panel and chart state. Called on every refresh tick.</summary>
    private void UpdateDuplicateUi()
    {
        var st = ActiveDup;
        var s = ActiveSession;

        DupBtn.BorderBrush = _dupOn ? new SolidColorBrush(Color.FromRgb(0x2E, 0x8F, 0xA3)) : (IBrush)Resource("CardBorder");
        if (st?.Running is { } r)
        {
            DupBadge.IsVisible = true;
            DupBadgeText.Text = $"{r.Progress * 100:0} %";
        }
        else if (st?.Result is { } res && st.MinSize == AppSettings.DuplicateMinSize)
        {
            DupBadge.IsVisible = true;
            DupBadgeText.Text = res.Groups.Count == 0 ? "none" : Format.Bytes(res.Wasted);
        }
        else DupBadge.IsVisible = false;

        DupPanel.IsVisible = _dupOn;
        Chart.DuplicateMode = _dupOn;
        Chart.Duplicates = st?.Result;
        if (!_dupOn || s == null) return;

        DupTitle.Text = $"Duplicates on {s.Meta.Letter}";
        DupMinText.Text = Format.Bytes(AppSettings.DuplicateMinSize);
        if (st?.Error != null) DupSummary.Text = "Couldn't finish: " + st.Error;
        else if (st?.Running is { } run)
            DupSummary.Text = s.State == ScanState.Scanning || _scans.Sessions.Any(x => x.State == ScanState.Scanning)
                ? $"Checking, waiting for the scan to finish… {run.Progress * 100:0} %"
                : $"Checking files of {Format.Bytes(AppSettings.DuplicateMinSize)} and up… {run.Progress * 100:0} %";
        else if (st?.Result is { } res2)
            DupSummary.Text = res2.Groups.Count == 0
                ? $"No identical files of {Format.Bytes(res2.MinSize)} or more."
                : $"{res2.Groups.Count} groups · {res2.Files} files · {Format.Bytes(res2.Wasted)} reclaimable";
        else DupSummary.Text = s.State == ScanState.Done ? "" : "Starts when the drive scan is done.";

        var key = (st?.Result, Chart.SelectedGroup);
        if (!Equals(_dupListFor, key))
        {
            _dupListFor = key;
            BuildDuplicateList(st?.Result);
        }
    }

    private void BuildDuplicateList(DuplicateResult? result)
    {
        DupList.Children.Clear();
        if (result == null) return;
        foreach (var g in result.Groups)
            DupList.Children.Add(GroupCard(g, g == Chart.SelectedGroup));
    }

    private Control GroupCard(DuplicateGroup g, bool selected)
    {
        var sk = SunburstPainter.GroupColor(g.Index);
        var swatch = new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Color.FromRgb(sk.Red, sk.Green, sk.Blue)), Margin = new Thickness(0, 4, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        var name = new TextBlock { Text = g.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, g.Name);
        var wasted = new TextBlock { Text = Format.Bytes(g.Wasted), FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 0, 0, 0) };
        ToolTip.SetTip(wasted, "Space freed by keeping one copy");
        var sub = new TextBlock { Text = $"{g.Paths.Count} copies × {Format.Bytes(g.Length)}", FontSize = 12, Foreground = (IBrush)Resource("TextDim"), Margin = new Thickness(0, 2, 0, 0) };

        var head = new DockPanel();
        DockPanel.SetDock(swatch, Dock.Left);
        DockPanel.SetDock(wasted, Dock.Right);
        head.Children.Add(swatch);
        head.Children.Add(wasted);
        var text = new StackPanel();
        text.Children.Add(name);
        text.Children.Add(sub);
        head.Children.Add(text);

        var body = new StackPanel();
        body.Children.Add(head);
        if (selected)
        {
            body.Children.Add(new Border { Height = 8 });
            foreach (var path in g.Paths) body.Children.Add(CopyRow(path));
        }

        var card = new Border
        {
            Child = body,
            Padding = new Thickness(12, 9, 8, 10),
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Background = (IBrush)Resource(selected ? "CardHover" : "CardBg"),
            BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6C)) : (IBrush)Resource("CardBorder"),
            Cursor = HandCursor,
        };
        if (!selected) ToolTip.SetTip(card, "Click to light up the copies in the chart");
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null) return;
            // The pointer is captured on press: only a release over the card counts as a click.
            if (!new Rect(card.Bounds.Size).Contains(e.GetPosition(card))) return;
            Chart.SelectedGroup = Chart.SelectedGroup == g ? null : g;
            UpdateDuplicateUi();
        };
        return card;
    }

    private Control CopyRow(string path)
    {
        string folder = System.IO.Path.GetDirectoryName(path) ?? path;
        var row = new DockPanel { Margin = new Thickness(19, 2, 0, 0) };
        var open = new Button { Theme = (ControlTheme)Resource("IconButton"), Width = 28, Height = 28, FontSize = 16, Content = Icons.OpenFolder };
        ToolTip.SetTip(open, OperatingSystem.IsWindows() ? "Open in Explorer (selects the file)" : "Open in file manager (selects the file)");
        open.Click += (_, _) =>
        {
            if (Demo.On) return;
            try { Shell.ShowInFileManager(path, select: true); }
            catch (Exception) { /* no file manager: nothing useful to do */ }
        };
        var copy = new Button { Theme = (ControlTheme)Resource("IconButton"), Width = 28, Height = 28, FontSize = 16, Content = Icons.Copy };
        ToolTip.SetTip(copy, "Copy path");
        copy.Click += (_, _) => CopyPath(path);
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(open, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(open);
        var label = new TextBlock
        {
            Text = folder, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(label, path);
        row.Children.Add(label);
        return row;
    }

    /// <summary>Centre text while the Duplicates view is on and the drive itself is shown.</summary>
    private CenterText? DuplicateCenter(DriveSession s, DirNode? center)
    {
        if (!_dupOn || center == null || center.Parent != null || s.State == ScanState.Scanning) return null;
        var st = ActiveDup;
        if (st?.Running is { } r) return new CenterText(null, s.Meta.Letter, "Checking duplicates", $"{r.Progress * 100:0} %");
        if (st?.Result is { } res)
            return res.Groups.Count == 0
                ? new CenterText(null, s.Meta.Letter, "No duplicates", $"of {Format.Bytes(res.MinSize)} or more")
                : new CenterText(null, s.Meta.Letter, $"{Format.Bytes(res.Wasted)} in duplicates", $"{res.Groups.Count} groups · {res.Files} files");
        return null;
    }

    /// <summary>Extra hover-card line for a duplicate.</summary>
    private string? DuplicateHoverLine(Node node)
    {
        if (Chart.GroupOf(node) is { } g) return $"{g.Paths.Count} identical copies · {Format.Bytes(g.Wasted)} reclaimable";
        if (_dupOn && Chart.ShownGroup(node) is { } inside) return $"Holds a copy of {inside.Name} · {inside.Paths.Count} copies · {Format.Bytes(inside.Wasted)} reclaimable";
        return null;
    }
}
