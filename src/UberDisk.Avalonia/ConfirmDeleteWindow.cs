using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using UberDisk.Core.Deleting;
using UberDisk.Core.Viz;

namespace UberDisk.Avalonia;

/// <summary>
/// "Are you sure?" for Delete. Shows the full path, kind and size. Cancel has the focus and is what Enter and Esc
/// do, so only a deliberate click on "Move to Recycle Bin" ("Move to Trash" on Linux) confirms.
/// Shown with <c>ShowDialog&lt;bool&gt;</c>: true when confirmed.
/// </summary>
public sealed class ConfirmDeleteWindow : Window
{
    private readonly SelectableTextBlock _path;

    /// <summary>The path that was on screen when the user confirmed. The delete is refused unless it equals the plan's path.</summary>
    public string? ConfirmedPath { get; private set; }

    public ConfirmDeleteWindow(DeletePlan plan)
    {
        bool linux = OperatingSystem.IsLinux();
        string bin = linux ? "the Trash" : "the Recycle Bin";
        Title = "Delete";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (Resource("Bg") is IBrush bg) Background = bg;
        if (Resource("Text") is IBrush fg) Foreground = fg;
        if (Resource("UiFont") is FontFamily font) FontFamily = font;
        FontSize = 13.5;

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock
        {
            Text = plan.IsDirectory ? $"Move this folder to {bin}?" : $"Move this file to {bin}?",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
        });

        _path = new SelectableTextBlock
        {
            Text = plan.Path,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 13,
        };
        root.Children.Add(new Border
        {
            Child = _path,
            Background = Resource("CardBg") as IBrush,
            BorderBrush = Resource("CardBorder") as IBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
        });

        string what = plan.IsDirectory
            ? $"Folder · {Format.Bytes(plan.Size)} · {plan.FileCount:N0} files in {plan.DirCount:N0} folders"
            : $"File · {Format.Bytes(plan.Size)}";
        root.Children.Add(new TextBlock { Text = what, Margin = new Thickness(0, 10, 0, 0) });
        root.Children.Add(new TextBlock
        {
            Text = linux
                ? "You can restore it from the Trash."
                : "You can restore it from the Recycle Bin. If it's too big for the Recycle Bin, Windows asks before deleting it for good.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Resource("TextDim") as IBrush,
            Margin = new Thickness(0, 6, 0, 0),
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
            Spacing = 10,
        };
        var delete = OutlineButton(linux ? "Move to Trash" : "Move to Recycle Bin");
        delete.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
        delete.BorderBrush = Resource("BarRed") as IBrush;
        var cancel = OutlineButton("Cancel");
        cancel.IsDefault = true;
        cancel.IsCancel = true;
        cancel.MinWidth = 90;
        delete.Click += (_, _) => { ConfirmedPath = _path.Text; Close(true); };
        cancel.Click += (_, _) => Close(false);
        buttons.Children.Add(delete);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        Opened += (_, _) => cancel.Focus();
    }

    private static Button OutlineButton(string text)
    {
        var b = new Button { Content = text };
        if (Resource("OutlineButton") is ControlTheme t) b.Theme = t;
        b.Focusable = true; // the theme turns focus off; here the keyboard must be able to reach both buttons
        return b;
    }

    private static object? Resource(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
}
