using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>The desktop app on a KnA server (client mode).</summary>
public class ClientModeTests(KnaServer server) : IClassFixture<KnaServer>
{
    private static async Task Pump(Func<bool> until, int timeoutMs = 20000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!until() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var dir = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task An_unreachable_server_leaves_this_computers_queue_in_place()
    {
        var data = Directory.CreateTempSubdirectory("kna-client-").FullName;
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var window = new MainWindow { DataContext = vm };
        vm.Dialogs = window;
        window.Show();
        var ex = await Assert.ThrowsAsync<RemoteException>(() => vm.ConnectAsync(new RemoteServerSettings { Url = "127.0.0.1:1", User = "a" }, "b"));
        Assert.Contains("127.0.0.1:1", ex.Message);
        Assert.False(vm.IsRemote);
        Assert.Same(queue, vm.Engine);

        // The settings page of the connection opens on its tab.
        var settings = new SettingsWindow(queue, "server", vm.Watch, vm);
        settings.Show();
        await Pump(() => settings.GetVisualDescendants().OfType<ServerPage>().Any());
        Assert.NotNull(settings.GetVisualDescendants().OfType<ServerPage>().FirstOrDefault());
        Shot(settings, "settings-server.png");
        settings.Close();
        window.Close();
    }

    /// <summary>Against a real server started here: its queue in the main window, then back.</summary>
    [AvaloniaFfmpegFact]
    public async Task The_main_window_shows_the_servers_queue_and_switches_back()
    {
        var film = Path.Combine(server.Media, "On the server.mkv");
        var made = await KnA.Core.Processing.ProcessRunner.RunAsync(KnA.Core.Tools.FfmpegLocator.Locate(null, Path.GetTempPath())!.Ffmpeg,
            ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=5", "-f", "lavfi", "-i", "sine=duration=5", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", film]);
        Assert.True(made.ExitCode == 0, made.StdErr);
        using var client = server.Client();
        var ids = await client.AddServerPathsAsync([film], new KnA.Core.Encoding.JobSettings());
        var data = Directory.CreateTempSubdirectory("kna-client-").FullName;
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var window = new MainWindow { DataContext = vm, Width = 1300, Height = 800 };
        vm.Dialogs = window;
        window.Show();
        await vm.ConnectAsync(new RemoteServerSettings { Url = server.Url, User = server.User, Enabled = true }, server.Password);
        Assert.True(vm.IsRemote);
        await Pump(() => vm.Jobs.Count > 0, 5000);
        Assert.Contains("🌐", vm.EngineLabel);
        Shot(window, "main-on-server.png");

        // The same editor on a server's file: analysis, previews and parameter pages through the API.
        Assert.True(vm.Editor.IsRemote);
        var job = vm.Jobs.Select(j => j.Job).First(j => vm.Remote!.OnServer(j));
        foreach (var tab in new[] { "video", "audio", "preview" })
        {
            var editor = new JobEditorWindow(vm.Editor, job, tab) { Width = 1280, Height = 860 };
            editor.Show();
            await Pump(() => job.Media is not null && !editor.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == KnA.Core.Localization.L.T("Loading…")), 20000);
            await Pump(() => false, 2500);
            Assert.DoesNotContain(editor.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("✖") == true);
            Shot(editor, $"editor-on-server-{tab}.png");
            editor.Close();
        }
        await vm.DisconnectAsync();
        Assert.False(vm.IsRemote);
        Assert.Contains(queue.Settings.Remote.Enabled ? "x" : "🖥", vm.EngineLabel);
        window.Close();
        await client.RemoveAsync(ids);
    }

    /// <summary>
    /// Against a real server (KNA_TEST_SERVER) whose account has a Subsonic library: browsed, converted there, the
    /// album back in this computer's folder; the server's automatic rules in the settings.
    /// </summary>
    [AvaloniaFact]
    public async Task The_servers_subsonic_library_is_converted_for_this_computer()
    {
        if (Environment.GetEnvironmentVariable("KNA_TEST_SERVER")?.Split('|') is not [var url, var user, var password]) return;
        var data = Directory.CreateTempSubdirectory("kna-client-").FullName;
        var output = Path.Combine(data, "home");
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        await vm.ConnectAsync(new RemoteServerSettings { Url = url, User = user, Enabled = true }, password);
        var source = await ServerSubsonicSource.OpenAsync(vm.Remote!, output);
        if (source.Accounts.Count == 0) return;
        Assert.All(source.Accounts, a => Assert.Null(a.Secret));

        var browser = new SubsonicBrowserWindow(source, new KnA.Core.Music.MusicSettings { Format = KnA.Core.Music.MusicFormat.Opus });
        browser.Show();
        Button? Link() => browser.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("link"));
        await Pump(() => Link() is not null);
        Shot(browser, "subsonic-on-server.png");
        var artist = (string)Link()!.Content!;
        Link()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Pump(() => Link() is { } l && (string)l.Content! != artist);
        browser.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
        browser.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, KnA.Core.Localization.L.T("Convert selected")))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Pump(() => browser.Queued);
        Assert.True(browser.Queued);
        await vm.Remote!.Client.StartAsync();
        await Pump(() => Directory.Exists(output) && Directory.EnumerateFiles(output, "*.opus", SearchOption.AllDirectories).Any()
                         && !vm.Remote.Jobs.Any(vm.Remote.OnServer), 60000);
        Assert.NotEmpty(Directory.EnumerateFiles(output, "*.opus", SearchOption.AllDirectories));

        // a playlist named from a template: its songs and the .m3u8 come home together
        var library = source.Accounts[0];
        if ((await source.BrowseAsync(library, "playlists", null)).Playlists is [var playlist, ..])
        {
            Assert.Equal(1, await source.ConvertAsync(library, "playlist", [playlist.Id],
                new KnA.Core.Music.MusicSettings { Format = KnA.Core.Music.MusicFormat.Flac, NameTemplate = "{artist}/{title}" }, KnA.Core.Music.SubsonicDelivery.Download));
            await vm.Remote.Client.StartAsync();
            await Pump(() => Directory.EnumerateFiles(output, "*.m3u8", SearchOption.AllDirectories).Any() && !vm.Remote.Jobs.Any(vm.Remote.OnServer), 60000);
            var m3u = Assert.Single(Directory.EnumerateFiles(output, "*.m3u8", SearchOption.AllDirectories));
            Assert.All(File.ReadAllLines(m3u).Where(l => !l.StartsWith('#')), l => Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(m3u)!, l)), l));
        }

        // the rules the server runs: tried, saved there, shown in the settings
        var rules = new ServerSubsonicRules(vm.Remote.Client);
        // the rules run on the server: its music presets are the ones they can name
        var gym = await vm.Remote.Client.SendJsonAsync<KnA.Core.Music.MusicPreset>(HttpMethod.Post, "api/music/presets", new { name = "Gym", settings = new { format = "Opus" } }, CancellationToken.None);
        await rules.RefreshAsync();
        Assert.Equal("Gym", rules.Destinations.Single(d => d.Id == gym.Id).DisplayName);
        var before = rules.Rules;
        var rule = new KnA.Core.Music.SubsonicRule { Name = "From the desktop", AccountId = library.Id, IncludeExisting = true };
        Assert.Null(rules.Problem(rule));
        Assert.NotEmpty((await rules.TryAsync(rule)).Albums);
        await Assert.ThrowsAsync<RemoteException>(() => rules.TryAsync(rule with { IntervalMinutes = 1 }));   // refused by the server, said
        await rules.SaveAsync([.. before, rule]);
        Assert.Empty(queue.Settings.SubsonicRules);
        var settings = new SettingsWindow(queue, "subsonic", vm: vm);
        settings.Show();
        await Pump(() => settings.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == rule.Name), 5000);
        Assert.Contains(settings.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == rule.Name);
        Shot(settings, "settings-subsonic-on-server.png");
        settings.Close();
        await rules.SaveAsync(before);
        await vm.DisconnectAsync();
    }

    /// <summary>Against a real server started here: two tracks of a CUE album sent from foobar2000, their image uploaded with the sheet.</summary>
    [AvaloniaFfmpegFact]
    public async Task Picked_tracks_of_a_cue_album_are_converted_on_the_server()
    {
        var data = Directory.CreateTempSubdirectory("kna-client-").FullName;
        var album = Directory.CreateDirectory(Path.Combine(data, "Album")).FullName;
        const int seconds = 9, rate = 8000;
        using (var w = new BinaryWriter(File.Create(Path.Combine(album, "image.wav"))))
        {
            w.Write("RIFF"u8); w.Write(36 + seconds * rate * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(seconds * rate * 2);
            for (int i = 0; i < seconds * rate; i++) w.Write((short)(Math.Sin(i * 0.3) * 8000));
        }
        var cue = Path.Combine(album, "image.cue");
        File.WriteAllText(cue, "FILE \"image.wav\" WAVE\n" + string.Concat(Enumerable.Range(0, 3).Select(n => $"  TRACK {n + 1:00} AUDIO\n    TITLE \"T{n + 1}\"\n    INDEX 01 00:0{n * 3}:00\n")));
        var output = Path.Combine(data, "home");
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        queue.Settings.OutputDirectory = output;
        var vm = new MainViewModel(queue);
        await vm.ConnectAsync(new RemoteServerSettings { Url = server.Url, User = server.User, Enabled = true }, server.Password);
        await vm.AddLaunchedAsync(KnA.App.Platform.LaunchArgs.Parse(["--music=car", cue, "--tracks=1,3"]));
        await Pump(() => vm.Remote!.Jobs.Any(vm.Remote.OnServer));
        await vm.Remote!.Client.StartAsync();
        await Pump(() => Directory.Exists(output) && !vm.Remote.Jobs.Any(vm.Remote.OnServer), 60000);
        Assert.Equal(["T1", "T3"], Directory.EnumerateFiles(output, "*.mp3", SearchOption.AllDirectories).Order()
            .Select(f => Path.GetFileNameWithoutExtension(f)[^2..]));
        await vm.DisconnectAsync();
    }

    [Fact]
    public void Notification_texts_cannot_break_out_of_their_quotes()
    {
        Assert.Equal("\"say \\\"hi\\\"\"", KnA.App.Platform.DesktopNotifications.AppleString("say \"hi\""));
    }
}
