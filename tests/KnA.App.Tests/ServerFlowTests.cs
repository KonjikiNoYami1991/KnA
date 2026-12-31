using System.Text;
using Avalonia.Threading;
using KnA.App.ViewModels;
using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Tools;

namespace KnA.App.Tests;

/// <summary>Whole jobs of the desktop app on a KnA server started on this machine: from the file here to the checked result here.</summary>
public sealed class ServerFlowTests(KnaServer server) : IClassFixture<KnaServer>, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-server-flow-").FullName;
    private readonly FfmpegTools _tools = FfmpegLocator.Locate(null, Path.GetTempPath())!;
    private static readonly JobSettings Light = new()
    {
        Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Backend = EncoderBackend.Software, TenBit = false, Quality = QualityLevel.Draft, Subtitles = SubtitleMode.Softsub,
    };

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task Pump(Func<bool> until, string what, int seconds = 90)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !until() && DateTime.UtcNow < end; await Task.Delay(30)) Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();
        Assert.True(until(), what + "\n" + server.Log);
    }

    private async Task Ffmpeg(params string[] args)
    {
        var r = await ProcessRunner.RunAsync(_tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        Assert.True(r.ExitCode == 0, r.StdErr);
    }

    /// <summary>Three seconds with two languages and a subtitle.</summary>
    private async Task<string> FilmAsync(string folder, string name = "Film.mkv")
    {
        Directory.CreateDirectory(folder);
        var srt = Path.Combine(_dir, "s.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:01,000 --> 00:00:02,000\nCiao\n");
        var film = Path.Combine(folder, name);
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=3", "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-f", "lavfi", "-i", "sine=frequency=880:duration=3", "-i", srt,
            "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-c:s", "srt",
            "-metadata:s:a:0", "language=ita", "-metadata:s:a:1", "language=eng", "-metadata:s:s:0", "language=ita", film);
        return film;
    }

    private async Task CheckFilmAsync(string result)
    {
        var m = await new MediaProber(_tools.Ffprobe).ProbeAsync(result);
        Assert.Equal("h264", m.PrimaryVideo!.CodecName);
        Assert.Equal((640, 360), (m.PrimaryVideo.Width, m.PrimaryVideo.Height));
        Assert.Equal(["ita", "eng"], m.Audio.Select(a => a.Language));
        Assert.Equal(["ita"], m.Subtitles.Select(s => s.Language));
        var frames = await ProcessRunner.RunAsync(_tools.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-count_frames", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", result]);
        Assert.Equal("72", frames.StdOut.Trim().TrimEnd(','));
    }

    private static string[] Files(string folder) => Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [];

    /// <summary>Added in the app, sent, started with the app's button, back here; the server keeps nothing.</summary>
    [AvaloniaFfmpegFact]
    public async Task A_film_of_this_computer_is_encoded_there_and_comes_home()
    {
        string home = Path.Combine(_dir, "home"), film = await FilmAsync(Path.Combine(_dir, "films"));
        var original = File.ReadAllBytes(film);
        var vm = await server.DesktopAsync(Path.Combine(_dir, "app"), home);
        vm.FormSettings = Light;
        vm.AddPaths([film]);
        await Pump(() => vm.Remote!.Jobs.Any(vm.Remote.OnServer), "not sent");
        await vm.StartStopCommand.ExecuteAsync(null);
        await Pump(() => Files(home).Length > 0 && !vm.Remote!.Jobs.Any(vm.Remote.OnServer), "not home");
        await CheckFilmAsync(Assert.Single(Files(home)));
        var shown = Assert.Single(vm.Jobs).Job;
        Assert.True(shown.Status is JobStatus.Done or JobStatus.Warning, shown.Message);
        Assert.Equal(original, File.ReadAllBytes(film));
        Assert.Empty(vm.Queue.Jobs);                       // nothing was encoded by this computer
        await ForgottenAsync();
        await vm.DisconnectAsync();
    }

    /// <summary>The server has no job left and no file of ours.</summary>
    private async Task ForgottenAsync()
    {
        using var c = server.Client();
        var jobs = -1;
        for (int i = 0; i < 100 && (jobs != 0 || Files(server.Uploads).Length > 0); i++) { jobs = (await c.StateAsync()).Jobs.Count; await Task.Delay(100); }
        Assert.Equal(0, jobs);
        Assert.Empty(Files(server.Uploads));
    }

    /// <summary>A folder both can read: nothing is sent, the result still ends where this computer wants it.</summary>
    [AvaloniaFfmpegFact]
    public async Task A_film_in_a_folder_the_server_reads_too_is_not_sent()
    {
        string home = Path.Combine(_dir, "home"), shared = Path.Combine(server.Media, "Shared films"), film = await FilmAsync(shared);
        var vm = await server.DesktopAsync(Path.Combine(_dir, "app"), home);
        vm.FormSettings = Light;
        vm.AddPaths([film]);
        // the "being sent" line leaves the list a moment after the server's job is in it
        await Pump(() => vm.Remote!.Jobs is [var only] && vm.Remote.OnServer(only), "not queued, or queued twice");
        Assert.Equal(film, Assert.Single(vm.Remote!.Jobs).SourcePath);
        Assert.Empty(Files(server.Uploads));
        await vm.StartStopCommand.ExecuteAsync(null);
        await Pump(() => Files(home).Length > 0 && !vm.Remote.Jobs.Any(vm.Remote.OnServer), "not home");
        await CheckFilmAsync(Assert.Single(Files(home)));
        Assert.True(File.Exists(film));
        await vm.DisconnectAsync();
        Directory.Delete(shared, true);
    }

    /// <summary>Sent, then the app closed: the server goes on alone and the result comes at the next start.</summary>
    [AvaloniaFfmpegFact]
    public async Task The_result_waits_for_an_app_that_was_closed()
    {
        string data = Path.Combine(_dir, "app"), home = Path.Combine(_dir, "home"), film = await FilmAsync(Path.Combine(_dir, "films"));
        var vm = await server.DesktopAsync(data, home);
        vm.FormSettings = Light;
        vm.AddPaths([film]);
        await Pump(() => vm.Remote!.Jobs.Any(vm.Remote.OnServer), "not sent");
        await vm.DisconnectAsync();
        vm.Queue.Dispose();

        using var c = server.Client();
        await c.StartAsync();
        JobStatus? status = null;
        for (int i = 0; i < 300 && status is not (JobStatus.Done or JobStatus.Warning or JobStatus.Error); i++) { status = (await c.StateAsync()).Jobs.Single().Status; await Task.Delay(200); }
        Assert.True(status is JobStatus.Done or JobStatus.Warning, status + "\n" + server.Log);
        Assert.Empty(Files(home));

        var again = await server.DesktopAsync(data, home);
        await Pump(() => Files(home).Length > 0 && !again.Remote!.Jobs.Any(again.Remote.OnServer), "not home");
        await CheckFilmAsync(Assert.Single(Files(home)));
        await ForgottenAsync();
        await again.DisconnectAsync();
    }

    /// <summary>The app closed (or the line cut) after the server queued the file, before its answer: asked again, no second job.</summary>
    [AvaloniaFfmpegFact]
    public async Task An_upload_whose_answer_was_lost_is_not_queued_twice()
    {
        string film = await FilmAsync(Path.Combine(_dir, "films")), upload = "";
        using var c = server.Client();
        var first = await c.UploadAsync(film, Light, id => upload = id, null);
        Assert.NotNull(first);
        Assert.Equal(first, await c.UploadAsync(film, Light, _ => Assert.Fail("sent again"), upload));
        Assert.Equal(first, Assert.Single((await c.StateAsync()).Jobs).Id);
        // Removed there meanwhile: the file is sent again.
        await c.RemoveAsync([first.Value]);
        var second = await c.UploadAsync(film, Light, id => upload = id, upload);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        await c.RemoveAsync([second.Value]);
        foreach (var f in Files(server.Uploads)) File.Delete(f);
    }

    /// <summary>The same for a film and an album the server reads where they are; asked for anew, they are queued anew.</summary>
    [AvaloniaFfmpegFact]
    public async Task A_shared_file_or_album_whose_answer_was_lost_is_not_queued_twice()
    {
        string shared = Path.Combine(server.Media, "Lost answers"), film = await FilmAsync(shared), album = Directory.CreateDirectory(Path.Combine(shared, "Album")).FullName;
        await Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-c:a", "flac", Path.Combine(album, "01.flac"));
        using var c = server.Client();
        var asks = new Func<Guid, Task<IReadOnlyList<Guid>>>[]
        {
            r => c.AddServerPathsAsync([film], Light, forClient: true, request: r),
            r => c.AddMusicAsync([Path.Combine(album, "01.flac")], new MusicSettings { Format = MusicFormat.Opus }, request: r),
        };
        foreach (var ask in asks)
        {
            var request = Guid.NewGuid();
            var first = Assert.Single(await ask(request));
            Assert.Equal(first, Assert.Single(await ask(request)));
            Assert.Equal(first, Assert.Single((await c.StateAsync()).Jobs).Id);
            await c.RemoveAsync([first]);
            var second = Assert.Single(await ask(request));   // removed there meanwhile
            Assert.NotEqual(first, second);
            await c.RemoveAsync([second]);
            // asked at the same moment (the first answer late, not lost)
            request = Guid.NewGuid();
            var both = await Task.WhenAll(ask(request), ask(request));
            Assert.Equal(Assert.Single(both[0]), Assert.Single(both[1]));
            await c.RemoveAsync(both[0]);
            var other = Assert.Single(await ask(Guid.NewGuid()));
            await c.RemoveAsync([other]);
        }
        Directory.Delete(shared, true);
    }

    /// <summary>A ripped album whose sheet names a file that is not there: sent with its sheet and cover, home as tagged tracks.</summary>
    [AvaloniaFfmpegFact]
    public async Task An_album_with_a_wrong_cue_sheet_comes_home_as_tracks()
    {
        string home = Path.Combine(_dir, "home"), album = Directory.CreateDirectory(Path.Combine(_dir, "music", "Älbum")).FullName;
        await Ffmpeg("-f", "lavfi", "-i", "aevalsrc=0.3*sin(440*2*PI*t)|0.3*sin(660*2*PI*t):s=44100:d=9", "-c:a", "flac", Path.Combine(album, "Album.flac"));
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=300x300", "-frames:v", "1", Path.Combine(album, "cover.png"));
        string[] titles = ["Café", "Naïve", "Über"];
        File.WriteAllBytes(Path.Combine(album, "Album.cue"), CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(
            "PERFORMER \"Bänd\"\r\nTITLE \"Älbum\"\r\nFILE \"C:\\Rips\\CDImage.wav\" WAVE\r\n"
            + string.Concat(titles.Select((t, i) => $"  TRACK {i + 1:00} AUDIO\r\n    TITLE \"{t}\"\r\n    INDEX 01 00:0{i * 3}:00\r\n"))));
        var vm = await server.DesktopAsync(Path.Combine(_dir, "app"), home);
        Assert.Equal(1, vm.AddMusic([album], new MusicSettings { Format = MusicFormat.Opus, ReplayGain = MusicGain.Compute }));
        await Pump(() => vm.Remote!.Jobs.Any(vm.Remote.OnServer), "not sent");
        await vm.StartStopCommand.ExecuteAsync(null);
        await Pump(() => Files(home).Length > 0 && !vm.Remote!.Jobs.Any(vm.Remote.OnServer), "not home");
        var tracks = Files(home).Where(f => f.EndsWith(".opus", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(titles.Select((t, i) => $"0{i + 1} - {t}.opus"), tracks.Select(Path.GetFileName));
        for (int i = 0; i < titles.Length; i++)
        {
            var m = await MusicProbe.ProbeAsync(_tools.Ffprobe, tracks[i]);
            Assert.Equal((titles[i], "Älbum", "Bänd"), (m.Tag("title"), m.Tag("album"), m.Tag("artist")));
            Assert.Equal(3, m.Duration.TotalSeconds, 1);
            Assert.NotNull(m.PictureIndex);
            Assert.NotNull(m.Tag("r128_track_gain"));
            Assert.NotNull(m.Tag("r128_album_gain"));
        }
        await ForgottenAsync();
        await vm.DisconnectAsync();
    }

    /// <summary>Start pressed while the files are still on their way (or added after it): the server encodes each as it arrives.</summary>
    [AvaloniaFfmpegFact]
    public async Task Start_pressed_before_the_files_are_sent_is_not_forgotten()
    {
        string home = Path.Combine(_dir, "home"), film = await FilmAsync(Path.Combine(_dir, "films")), album = Directory.CreateDirectory(Path.Combine(_dir, "music", "Album")).FullName;
        await Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-c:a", "flac", Path.Combine(album, "01.flac"));
        using var c = server.Client();
        var vm = await server.DesktopAsync(Path.Combine(_dir, "app"), home);
        vm.FormSettings = Light;
        vm.AddPaths([film]);
        vm.Remote!.Start();
        Assert.True(vm.Remote.StartsWhenSent && vm.Remote.IsRunning);
        Assert.Equal(1, vm.AddMusic([album], new MusicSettings { Format = MusicFormat.Opus }));
        await Pump(() => Files(home).Length > 1 && !vm.Remote.Jobs.Any(vm.Remote.OnServer), "not home");
        Assert.Equal([".mkv", ".opus"], Files(home).Select(Path.GetExtension).Order());
        Assert.False(vm.Remote.StartsWhenSent);

        // Stop takes it back.
        await Pump(() => !vm.Remote.IsRunning, "still running");
        vm.AddPaths([await FilmAsync(Path.Combine(_dir, "films"), "Second.mkv")]);
        vm.Remote.Start();
        vm.Remote.Stop();
        Assert.False(vm.Remote.StartsWhenSent);
        await vm.DisconnectAsync();
        await Task.Delay(500);
        await c.StopAsync();
        await c.RemoveAsync((await c.StateAsync()).Jobs.Select(j => j.Id));
        foreach (var f in Files(server.Uploads)) File.Delete(f);
    }

    /// <summary>A folder the server watches, set through its API as the web page does.</summary>
    [AvaloniaFfmpegFact]
    public async Task A_film_put_into_a_folder_the_server_watches_is_converted()
    {
        string watched = Directory.CreateDirectory(Path.Combine(server.Media, "Watched")).FullName, results = Path.Combine(server.Media, "Results");
        using var c = server.Client();
        await c.SignInAsync();
        var entry = new WatchFolder { Path = watched, OutputFolder = results, Settings = Light, AfterSuccess = WatchAfterSuccess.MoveToDoneFolder, IntervalSeconds = 5, SettleSeconds = 1 };
        await c.SendJsonAsync<System.Text.Json.JsonElement>(HttpMethod.Put, "api/watch", new[] { entry }, CancellationToken.None);
        File.Move(await FilmAsync(Path.Combine(_dir, "films")), Path.Combine(watched, "Film.mkv"));
        var away = Path.Combine(watched, WatchFolderService.DoneFolderName, "Film.mkv");
        await Pump(() => File.Exists(away), "not converted");
        await CheckFilmAsync(Assert.Single(Files(results)));
        Assert.Equal([away], Files(watched));
        await c.SendJsonAsync<System.Text.Json.JsonElement>(HttpMethod.Put, "api/watch", Array.Empty<WatchFolder>(), CancellationToken.None);
        await c.RemoveAsync((await c.StateAsync()).Jobs.Select(j => j.Id));
    }

    /// <summary>What the web page's overview asks: the disks for everybody, the machine's load for administrators only.</summary>
    [Fact]
    public async Task The_overview_says_disks_and_load()
    {
        using var admin = server.Client();
        var o = await admin.GetAsync<System.Text.Json.JsonElement>("api/overview", default);
        Assert.Contains(o.GetProperty("disks").EnumerateArray(), d => d.GetProperty("folders").EnumerateArray().Any(f => f.GetString() == server.Media));
        Assert.True((await admin.GetAsync<System.Text.Json.JsonElement>("api/machine", default)).GetProperty("memoryTotal").GetInt64() > 0);
        using var nobody = new KnA.Core.Remote.KnaClient(server.Url, null, null);
        await Assert.ThrowsAnyAsync<Exception>(() => nobody.GetAsync<System.Text.Json.JsonElement>("api/overview", default));
    }
}
