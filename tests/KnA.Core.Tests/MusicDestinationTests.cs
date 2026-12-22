using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

public sealed class MusicDestinationUnitTests
{
    [Fact]
    public void The_shipped_catalogue_has_the_four_audio_destinations()
    {
        var ids = QuickMode.BuiltIn.Music.Select(m => m.Id).ToList();
        Assert.Equal(["phone", "car", "archive", "streaming"], ids);
        var car = QuickMode.BuiltIn.Music.Single(m => m.Id == "car").Settings;
        Assert.Equal(MusicFormat.Mp3, car.Format);
        Assert.Null(car.Mp3Vbr);
        Assert.Equal(320, car.Kbps);
        Assert.Equal(44100, car.MaxSampleRate);
        Assert.Equal(2, car.Channels);
        Assert.Equal(500, car.CoverMaxSize);
        Assert.Equal(MusicFormat.Flac, QuickMode.BuiltIn.Music.Single(m => m.Id == "archive").Settings.Format);
        Assert.All(QuickMode.BuiltIn.Music, m => Assert.False(string.IsNullOrWhiteSpace(m.Source)));
    }

    [Fact]
    public void A_destination_keeps_the_output_folder_and_is_recognised_until_a_field_changes()
    {
        var mine = new MusicSettings { Format = MusicFormat.Wav, OutputFolder = "/music/out", Overwrite = true };
        Assert.Null(MusicPresets.Match(QuickMode.MusicDestinations, mine));
        var phone = QuickMode.MusicDestinations.Single(m => m.Id == "phone");
        var s = phone.Apply(mine);
        Assert.Equal(MusicFormat.Aac, s.Format);
        Assert.Equal("/music/out", s.OutputFolder);
        Assert.True(s.Overwrite);
        Assert.Equal("phone", MusicPresets.Match(QuickMode.MusicDestinations, s)?.Id);
        Assert.Null(MusicPresets.Match(QuickMode.MusicDestinations, s with { Kbps = 192 }));
    }

    [Fact]
    public void A_catalogue_with_a_nameless_music_destination_is_refused()
    {
        var json = """{"schema":1,"updated":"2099-01-01","destinations":[{"id":"x","name":"X"}],"music":[{"id":"","name":"Y"}]}""";
        Assert.Null(QuickMode.Parse(json));
        Assert.NotNull(QuickMode.Parse(json.Replace("\"id\":\"\"", "\"id\":\"y\"")));
        Assert.Empty(QuickMode.Parse("""{"schema":1,"updated":"2099-01-01","destinations":[{"id":"x","name":"X"}]}""")!.Music);
    }

    [Fact]
    public void Cover_size_turns_the_copied_picture_into_a_scaled_jpeg()
    {
        Assert.Equal(["-c:v", "copy"], MusicPlanner.CoverCodecArgs(0));
        var args = MusicPlanner.CoverCodecArgs(500);
        Assert.Contains("mjpeg", args);
        Assert.Contains(args, a => a.Contains("min(iw,500)") && a.Contains("force_original_aspect_ratio=decrease"));
    }
}

public sealed class MusicDestinationRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-dest-").FullName;
    private readonly FfmpegTools? _tools;

    public MusicDestinationRunnerTests() => _tools = FfmpegLocator.Locate(null, _dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task Run(params string[] args)
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        if (r.ExitCode != 0) throw new InvalidOperationException(r.StdErr);
    }

    private async Task<QueueJob> ConvertAsync(string path, MusicSettings s)
    {
        var (root, files) = MusicLibrary.Albums([path]).Single();
        var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
        var ctx = new RunnerContext(_tools!, new AppSettings(), new SettingsStore(Path.Combine(_dir, "data")), new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        return job;
    }

    private async Task<string> ProbeAsync(string file, string entries, string select = "")
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffprobe, ["-v", "error", .. (select.Length > 0 ? new[] { "-select_streams", select } : []),
            "-show_entries", entries, "-of", "default=nw=1:nk=1", file]);
        return r.StdOut.Trim();
    }

    [Fact]
    public async Task Car_destination_makes_cbr_mp3_at_44_1_with_a_small_cover_and_id3v23()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Hi-Res");
        Directory.CreateDirectory(album);
        var cover = Path.Combine(_dir, "big.png");
        await Run("-f", "lavfi", "-i", "testsrc=s=1200x900:d=1", "-frames:v", "1", cover);
        var src = Path.Combine(album, "01 Song.flac");
        await Run("-f", "lavfi", "-i", "sine=frequency=440:sample_rate=96000:duration=3", "-i", cover, "-map", "0", "-map", "1",
            "-c:a", "flac", "-c:v", "png", "-disposition:v:0", "attached_pic", "-metadata", "album=Hi-Res", "-metadata", "artist=Band",
            "-metadata", "title=Song", "-metadata", "track=1", src);

        var car = QuickMode.MusicDestinations.Single(m => m.Id == "car").Apply(new MusicSettings { OutputFolder = Path.Combine(_dir, "usb") });
        var job = await ConvertAsync(album, car);
        Assert.Equal(JobStatus.Done, job.Status);
        var output = job.Music!.Tracks[0].Output!;
        Assert.Equal(Path.Combine(_dir, "usb", "Band - Hi-Res", "01 - Song.mp3"), output);
        Assert.Equal("44100", await ProbeAsync(output, "stream=sample_rate", "a:0"));
        Assert.Equal("mjpeg\n500\n375", (await ProbeAsync(output, "stream=codec_name,width,height", "v:0")).Replace("\r", ""));
        // Opus carries the picture in a comment KnA writes itself: scaled down too.
        var opus = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Opus, CoverMaxSize = 500, OutputFolder = Path.Combine(_dir, "opus") });
        Assert.Equal(JobStatus.Done, opus.Status);
        Assert.Equal("mjpeg\n500\n375", (await ProbeAsync(opus.Music!.Tracks[0].Output!, "stream=codec_name,width,height", "v:0")).Replace("\r", ""));
        // ID3v2.3: the header's major version byte is 3.
        var head = new byte[4];
        await using (var f = File.OpenRead(output)) await f.ReadExactlyAsync(head);
        Assert.Equal("ID3", System.Text.Encoding.ASCII.GetString(head, 0, 3));
        Assert.Equal(3, head[3]);
    }
}
