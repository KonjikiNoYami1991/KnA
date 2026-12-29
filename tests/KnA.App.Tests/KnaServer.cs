using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using KnA.App.ViewModels;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;
using KnA.Core.Tools;
using System.Runtime.CompilerServices;
using Avalonia.Headless.XUnit;
using Xunit.v3;

namespace KnA.App.Tests;

/// <summary>A window test that needs the machine's FFmpeg: without it the run says "skipped", never "passed".</summary>
[AttributeUsage(AttributeTargets.Method)]
[XunitTestCaseDiscoverer(typeof(AvaloniaFactDiscoverer))]
public sealed class AvaloniaFfmpegFactAttribute : FactAttribute
{
    private static readonly bool Found = FfmpegLocator.Locate(null, Path.GetTempPath()) is not null;

    public AvaloniaFfmpegFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = -1) : base(file, line)
    {
        if (!Found) Skip = "FFmpeg is not installed here.";
    }
}

/// <summary>
/// A real kna-server of this build, started on this machine for the tests of a class: its own data folder and account, one
/// media folder (<see cref="Media"/>), a free port of the loopback address.
/// </summary>
public sealed class KnaServer : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-server-").FullName;
    private readonly System.Text.StringBuilder _log = new();
    private Process? _process;

    public string Url { get; private set; } = "";
    public string User => "tester";
    public string Password => "a long test password";
    /// <summary>The only folder of this machine the server may read and write, besides its own uploads.</summary>
    public string Media => Path.Combine(_dir, "media");
    public string Uploads => Path.Combine(_dir, "data", "uploads");
    public string Log { get { lock (_log) return _log.ToString(); } }

    /// <summary>kna-server.dll as the solution built it, in the same configuration as these tests.</summary>
    private static string Program()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);   // tests/KnA.App.Tests/bin/<configuration>/<framework>
        var root = output.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(root, "src", "KnA.Server", "bin", output.Parent.Name, output.Name, "kna-server.dll");
    }

    private static int FreePort(SocketType type, ProtocolType protocol)
    {
        using var s = new Socket(AddressFamily.InterNetwork, type, protocol);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Media);
        var data = Path.Combine(_dir, "data");
        new SettingsStore(data).Save(new AppSettings { CheckUpdatesOnStart = false, AutoInstallUpdates = false });
        Url = $"http://127.0.0.1:{FreePort(SocketType.Stream, ProtocolType.Tcp)}";
        var psi = ProcessRunner.CreateStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet", [Program()]);
        foreach (var (k, v) in new Dictionary<string, string>
        {
            ["KNA_DATA_DIR"] = data, ["KNA_URLS"] = Url, ["KNA_MEDIA_ROOTS"] = Media, ["KNA_ADMIN_USER"] = User, ["KNA_PASSWORD"] = Password,
            ["KNA_DISCOVERY_PORT"] = FreePort(SocketType.Dgram, ProtocolType.Udp).ToString(),
        }) psi.Environment[k] = v;
        foreach (var k in new[] { "ASPNETCORE_URLS", "KNA_AUTH", "KNA_UPLOAD_DIR", "KNA_READONLY_ROOTS" }) psi.Environment.Remove(k);
        _process = new Process { StartInfo = psi };
        void Keep(object _, DataReceivedEventArgs e) { if (e.Data is { } l) lock (_log) _log.AppendLine(l); }
        _process.OutputDataReceived += Keep;
        _process.ErrorDataReceived += Keep;
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        using var client = Client();
        for (var end = DateTime.UtcNow.AddSeconds(60); ; await Task.Delay(200))
        {
            try { await client.VersionAsync(); return; }
            catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException)
            {
                if (_process.HasExited || DateTime.UtcNow > end) throw new InvalidOperationException("kna-server did not start: " + ex.Message + "\n" + Log);
            }
        }
    }

    public KnaClient Client() => new(Url, User, Password);

    /// <summary>The desktop app with settings of its own, encoding on this server; results come home into <paramref name="home"/>.</summary>
    public async Task<MainViewModel> DesktopAsync(string data, string home)
    {
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        queue.Settings.OutputDirectory = home;
        queue.Settings.Remote = queue.Settings.Remote with { Notifications = false };
        var vm = new MainViewModel(queue);
        await vm.ConnectAsync(new RemoteServerSettings { Url = Url, User = User, Enabled = true }, Password);
        return vm;
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is { } p)
        {
            if (!p.HasExited) { ProcessControl.KillTree(p); await p.WaitForExitAsync(); }
            p.Dispose();
        }
        try { Directory.Delete(_dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
