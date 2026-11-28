using System.Diagnostics;
using System.Text;

namespace KnA.App.Platform;

/// <summary>
/// The system's own notifications (e.g. a result back home from the KnA server), with what every system already has:
/// Windows: a toast through Windows PowerShell's WinRT access; macOS: Notification Center through osascript;
/// Linux: the freedesktop Notifications service over D-Bus through gdbus (GLib), notify-send otherwise. Best effort:
/// a system without them only misses the pop-up, the message stays in the main window.
/// </summary>
public static class DesktopNotifications
{
    public static void Show(string title, string text)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows()) Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", WindowsScript(title, text)]);
                else if (OperatingSystem.IsMacOS()) Run("/usr/bin/osascript", ["-e", $"display notification {AppleString(text)} with title {AppleString(title)}"]);
                else if (OperatingSystem.IsLinux() && !Run(Find("gdbus"), LinuxArguments(title, text))) Run(Find("notify-send"), ["-a", "KnA", "-i", Icon ?? "video-x-generic", title, text]);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        });
    }

    private static string? Icon => Path.Combine(AppContext.BaseDirectory, "kna.png") is var p && File.Exists(p) ? p : null;

    private static bool Run(string? exe, IReadOnlyList<string> args)
    {
        if (exe is null) return false;
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        if (p is null) return false;
        if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (InvalidOperationException) { } return false; }
        return p.ExitCode == 0;
    }

    private static string? Find(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);

    /// <summary>org.freedesktop.Notifications.Notify(app, replaces, icon, summary, body, actions, hints, timeout) as gdbus arguments.</summary>
    internal static IReadOnlyList<string> LinuxArguments(string title, string text) =>
    [
        "call", "--session", "--dest", "org.freedesktop.Notifications", "--object-path", "/org/freedesktop/Notifications",
        "--method", "org.freedesktop.Notifications.Notify",
        GVariantString("KnA"), "0", GVariantString(Icon ?? "video-x-generic"), GVariantString(title), GVariantString(text), "[]", "{}", "8000",
    ];

    /// <summary>A GVariant text-format string literal: single quotes, with backslash and quote escaped.</summary>
    public static string GVariantString(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n") + "'";

    /// <summary>An AppleScript string literal.</summary>
    public static string AppleString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>A toast through WinRT (Windows 10/11): the texts travel as Base64, never inside the script's quotes.</summary>
    internal static string WindowsScript(string title, string text)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        var script = $$"""
            $t = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{B64(title)}}'))
            $b = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{B64(text)}}'))
            [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
            [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
            $x = New-Object Windows.Data.Xml.Dom.XmlDocument
            $x.LoadXml('<toast><visual><binding template="ToastGeneric"><text></text><text></text></binding></visual></toast>')
            $n = $x.GetElementsByTagName('text')
            $n.Item(0).AppendChild($x.CreateTextNode($t)) | Out-Null
            $n.Item(1).AppendChild($x.CreateTextNode($b)) | Out-Null
            $id = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
            [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($id).Show([Windows.UI.Notifications.ToastNotification]::new($x))
            """;
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }
}
