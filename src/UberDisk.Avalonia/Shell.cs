using System.Diagnostics;

namespace UberDisk.Avalonia;

/// <summary>Hands things to the desktop: web pages open in the user's browser, files and folders in the file manager.</summary>
internal static class Shell
{
    /// <summary>Opens <paramref name="url"/> in the default browser. Does nothing if there is none.</summary>
    public static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            else
            {
                var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
                Process.Start(psi)?.Dispose();
            }
        }
        catch { /* no browser */ }
    }

    /// <summary>
    /// Shows <paramref name="path"/> in Explorer or the Linux file manager: with <paramref name="select"/> its
    /// folder opens with it highlighted, otherwise the folder itself opens. Throws if nothing could be started.
    /// </summary>
    public static void ShowInFileManager(string path, bool select)
    {
        if (OperatingSystem.IsWindows())
        {
            if (select)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            return;
        }

        if (!select)
        {
            XdgOpen(path);
            return;
        }

        // The freedesktop FileManager1 interface highlights the item (Files, Dolphin, Nemo, ...). Without it,
        // or if the call fails, the item's folder opens instead.
        string folder = Path.GetDirectoryName(path) ?? path;
        var psi = new ProcessStartInfo("gdbus")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
                 {
                     "call", "--session", "--dest", "org.freedesktop.FileManager1",
                     "--object-path", "/org/freedesktop/FileManager1",
                     "--method", "org.freedesktop.FileManager1.ShowItems",
                     // A quote would end the GVariant string; %27 is the same character in a URI.
                     $"['{new Uri(path).AbsoluteUri.Replace("'", "%27")}']", "",
                 })
            psi.ArgumentList.Add(a);

        Process? gdbus;
        try { gdbus = Process.Start(psi); }
        catch (Exception) { gdbus = null; }
        if (gdbus == null)
        {
            XdgOpen(folder);
            return;
        }

        // Wait off the UI thread. Still running after the timeout: the file manager is starting up, leave it be.
        Task.Run(() =>
        {
            using (gdbus)
            {
                try
                {
                    if (gdbus.WaitForExit(3000) && gdbus.ExitCode != 0) XdgOpen(folder);
                }
                catch { /* nothing more to try */ }
            }
        });
    }

    private static void XdgOpen(string folder)
    {
        var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
        psi.ArgumentList.Add(folder);
        Process.Start(psi)?.Dispose();
    }
}
