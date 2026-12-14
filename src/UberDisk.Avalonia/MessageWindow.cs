using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace UberDisk.Avalonia;

/// <summary>A message with an OK button, in the app's dark style: Avalonia has no message box.</summary>
public sealed class MessageWindow : Window
{
    public MessageWindow(string title, string message)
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
        var ok = new Button
        {
            Content = "OK",
            IsDefault = true,
            IsCancel = true,
            MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        if (Resource("PrimaryButton") is ControlTheme t) ok.Theme = t;
        ok.Click += (_, _) => Close();
        root.Children.Add(ok);
        Content = root;
    }

    /// <summary>Shows the message over <paramref name="owner"/> and completes when it is closed.</summary>
    public static Task ShowAsync(Window owner, string title, string message) =>
        new MessageWindow(title, message).ShowDialog(owner);

    private static object? Resource(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
}
