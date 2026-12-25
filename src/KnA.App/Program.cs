using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using KnA.App.Platform;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The command line of KnA-server (--encode, --check-hardware…), for the packages without the server edition.
        if (CommandLine.Handles(args)) return RunCommandLine(args);

        // Send To with many files / a second double click: hand the files to the window already open.
        if (SingleInstance.TryForward(args)) return 0;

        AppUpdater.CleanupOldFiles();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) TryCrashLog(ex, "unhandled");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { TryCrashLog(e.Exception, "task"); e.SetObserved(); };
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            TryCrashLog(ex, "main");
            throw;
        }
    }

    private static int RunCommandLine(string[] args)
    {
        // A Windows GUI program has no console: use the one it was started from (output sent to a file or a pipe stays there).
        if (OperatingSystem.IsWindows() && !HasOutput()) AttachConsole(AttachParentProcess);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try { return CommandLine.RunAsync(args, output, stop.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { return 1; }
    }

    private const int AttachParentProcess = -1, StdOutputHandle = -11;

    [SupportedOSPlatform("windows")]
    private static bool HasOutput() => GetStdHandle(StdOutputHandle) is not (0 or -1);

    [SupportedOSPlatform("windows"), DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    [SupportedOSPlatform("windows"), DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int handle);

    private static void TryCrashLog(Exception ex, string where)
    {
        try { new SettingsStore().WriteCrashLog(ex, where); }
        catch (Exception) { /* nothing left to do */ }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
