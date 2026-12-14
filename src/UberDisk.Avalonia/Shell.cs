using System.Diagnostics;

namespace UberDisk.Avalonia;

/// <summary>Hands things to the desktop: web pages open in the user's browser.</summary>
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
}
