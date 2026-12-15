using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace UberDisk.Avalonia;

/// <summary>Tells the user about an error, with the details to copy and a link to report it on GitHub.</summary>
public sealed class ErrorWindow : Window
{
    private readonly string _details;

    /// <param name="message">What happened, for the user.</param>
    /// <param name="details">The full report (version, OS, stack trace) for Copy details.</param>
    public ErrorWindow(string message, string details)
    {
        _details = details;
        Title = "UberDisk hit an error";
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
        root.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
            Spacing = 10,
        };
        var copy = MakeButton("Copy details", "OutlineButton");
        copy.Click += async (_, _) => await CopyDetailsAsync();
        var issue = MakeButton("Open issue", "OutlineButton");
        ToolTip.SetTip(issue, "Copies the details and opens a new issue on GitHub");
        issue.Click += async (_, _) =>
        {
            await CopyDetailsAsync();
            Shell.OpenUrl(App.RepoUrl + "/issues/new");
        };
        var close = MakeButton("Close", "PrimaryButton");
        close.IsDefault = true;
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        buttons.Children.Add(copy);
        buttons.Children.Add(issue);
        buttons.Children.Add(close);
        root.Children.Add(buttons);
        Content = root;
    }

    private async Task CopyDetailsAsync()
    {
        try
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(_details);
                await clipboard.FlushAsync(); // keep it after the app closes, where the platform can
            }
        }
        catch { /* clipboard busy */ }
    }

    private static Button MakeButton(string text, string theme)
    {
        var b = new Button { Content = text };
        if (Resource(theme) is ControlTheme t) b.Theme = t;
        return b;
    }

    private static object? Resource(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
}
