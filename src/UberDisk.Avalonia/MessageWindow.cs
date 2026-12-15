using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace UberDisk.Avalonia;

/// <summary>A message with an OK button (or a yes and a no button), in the app's dark style: Avalonia has no message box.</summary>
public sealed class MessageWindow : Window
{
    public MessageWindow(string title, string message, string? yes = null, string? no = null)
    {
        Title = title;
        Width = 460;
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
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
        };
        var ok = new Button { Content = yes ?? "OK", IsDefault = true, IsCancel = no == null, MinWidth = 90 };
        if (Resource("PrimaryButton") is ControlTheme t) ok.Theme = t;
        ok.Click += (_, _) => Close(true);
        buttons.Children.Add(ok);
        if (no != null)
        {
            var cancel = new Button { Content = no, IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }
        root.Children.Add(buttons);
        Content = root;
    }

    /// <summary>Shows the message over <paramref name="owner"/> and completes when it is closed.</summary>
    public static Task ShowAsync(Window owner, string title, string message) =>
        new MessageWindow(title, message).ShowDialog(owner);

    /// <summary>Asks a yes/no question over <paramref name="owner"/>; true for <paramref name="yes"/>, false for no or closing.</summary>
    public static async Task<bool> AskAsync(Window owner, string title, string message, string yes, string no) =>
        await new MessageWindow(title, message, yes, no).ShowDialog<bool?>(owner) == true;

    private static object? Resource(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
}
