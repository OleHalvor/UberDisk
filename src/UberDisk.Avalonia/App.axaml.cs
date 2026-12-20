using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using UberDisk.Render;

namespace UberDisk.Avalonia;

public partial class App : Application
{
    public const string RepoUrl = "https://github.com/OleHalvor/UberDisk";

    /// <summary>The product version, such as 0.2.0, without the build metadata the SDK appends.</summary>
    public static string Version { get; } =
        (typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    private static readonly string CrashLog = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UberDisk", "crash.log");

    private static int _reporting;
    private static bool _exiting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // UI thread: report and keep running.
        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            Report(args.Exception, fatal: false);
            args.Handled = true;
        };
        // Scan and duplicate threads: .NET ends the process after this, so log and tell the user first.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Report(ex, fatal: args.IsTerminating);
        };
        // Faulted tasks nobody awaited: log only, they don't stop the app.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception, "unobserved task");
            args.SetObserved();
        };

        SunburstPainter.NoFiles = Demo.On;
        Fonts.Load();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) => _exiting = true;
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static string Details(Exception ex, string kind) =>
        $"UberDisk {Version} ({kind})\r\n{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n" +
        $"{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}\r\n\r\n{ex}\r\n";

    /// <summary>Appends to %LOCALAPPDATA%\UberDisk\crash.log (~/.local/share on Linux), keeping the file small.</summary>
    private static void Log(Exception ex, string kind)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLog)!);
            if (File.Exists(CrashLog) && new FileInfo(CrashLog).Length > 256 * 1024) File.Delete(CrashLog);
            File.AppendAllText(CrashLog, Details(ex, kind) + new string('-', 60) + "\r\n", Encoding.UTF8);
        }
        catch { /* nowhere left to report to */ }
    }

    /// <summary>Appends a plain note to the crash log, for a problem that has no window left to be shown in.</summary>
    internal static void LogNote(string note)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLog)!);
            File.AppendAllText(CrashLog, $"UberDisk {Version}\r\n{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n\r\n{note}\r\n" + new string('-', 60) + "\r\n", Encoding.UTF8);
        }
        catch { /* nowhere left to report to */ }
    }

    private static void Report(Exception ex, bool fatal)
    {
        string kind = fatal ? "crash" : "error";
        Log(ex, kind);
        if (Demo.ShotsDir != null) return; // unattended
        if (Interlocked.Exchange(ref _reporting, 1) == 1) return; // one dialog at a time

        string text = (fatal ? "UberDisk hit an error it can't recover from and has to close." : "UberDisk hit an error.") +
                      $"\n\n{ex.GetType().Name}: {ex.Message}\n\nThe details are saved in {CrashLog}." +
                      "\n\nTo report it, copy the details and open an issue on GitHub.";
        string details = Details(ex, kind);

        // On the UI thread; completes when the dialog is closed.
        Task Show()
        {
            var closed = new TaskCompletionSource();
            try
            {
                var dlg = new ErrorWindow(text, details);
                dlg.Closed += (_, _) => closed.TrySetResult();
                var owner = (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                if (owner is { IsVisible: true }) _ = dlg.ShowDialog(owner);
                else
                {
                    dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    dlg.Show();
                }
            }
            catch { closed.TrySetResult(); }
            return closed.Task.ContinueWith(_ => Interlocked.Exchange(ref _reporting, 0), TaskContinuationOptions.ExecuteSynchronously);
        }

        try
        {
            var ui = Dispatcher.UIThread;
            if (_exiting || Current == null) Interlocked.Exchange(ref _reporting, 0);
            else if (ui.CheckAccess())
            {
                var shown = Show();
                if (fatal)
                {
                    // The process ends when this returns: keep the dialog up until it is closed.
                    var cts = new CancellationTokenSource();
                    shown.ContinueWith(_ => cts.Cancel(), TaskContinuationOptions.ExecuteSynchronously);
                    if (!shown.IsCompleted) ui.MainLoop(cts.Token);
                }
            }
            else
            {
                // From a worker thread: show it on the UI thread and wait, so the process doesn't end under the dialog.
                ui.InvokeAsync(Show).Wait(TimeSpan.FromMinutes(10));
            }
        }
        catch { Interlocked.Exchange(ref _reporting, 0); }
    }
}
