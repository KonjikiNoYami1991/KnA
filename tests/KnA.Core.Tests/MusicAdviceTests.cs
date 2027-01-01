using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>What a conversion loses, said before Start.</summary>
public sealed class MusicAdviceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-advice-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static MusicOrigin Mp3(int kbps, int channels = 2) => new("mp3", false, kbps, channels);
    private static readonly MusicOrigin Flac = new("flac", true, 0, 2);
    private static readonly MusicSettings V0 = new() { Format = MusicFormat.Mp3 };

    private static QueueJob Album(string name, MusicSettings s, params MusicOrigin?[] tracks) => new()
    {
        SourcePath = "/music/" + name,
        Music = new MusicJob
        {
            Root = "/music/" + name, Settings = s,
            Tracks = [.. tracks.Select((o, i) => new MusicTrack { Source = $"/music/{name}/{i}", Relative = $"{i}", Origin = o })],
        },
    };

    [Theory]
    [InlineData(MusicFormat.Flac, 0, 128, MusicLoss.Bigger)]
    [InlineData(MusicFormat.Copy, 0, 128, MusicLoss.None)]
    [InlineData(MusicFormat.Opus, 0, 320, MusicLoss.Again)]        // 160 from 320
    [InlineData(MusicFormat.Opus, 0, 128, MusicLoss.AgainBigger)]
    [InlineData(MusicFormat.Aac, 0, 245, MusicLoss.Again)]         // 256 from a V0 of 245 is the same size
    [InlineData(MusicFormat.Mp3, 0, 128, MusicLoss.AgainBigger)]   // V0
    [InlineData(MusicFormat.Mp3, 0, 320, MusicLoss.Again)]
    [InlineData(MusicFormat.Vorbis, 0, 128, MusicLoss.AgainBigger)] // q6, 192
    [InlineData(MusicFormat.Opus, 0, 0, MusicLoss.Again)]          // unknown: the bitrate is not talked about
    public void The_loss_depends_on_the_format_and_the_bitrate(MusicFormat format, int kbps, int source, MusicLoss expected)
    {
        var s = new MusicSettings { Format = format, Kbps = kbps };
        Assert.Equal(expected, MusicAdvice.LossOf(Mp3(source), s));
        Assert.Equal(MusicLoss.None, MusicAdvice.LossOf(Flac, s));
    }

    [Fact]
    public void Channels_count_in_the_bitrate()
    {
        Assert.Equal(128, MusicPlanner.ExpectedKbps(new() { Format = MusicFormat.Aac, Channels = 1 }, 2));
        Assert.Equal(480, MusicPlanner.ExpectedKbps(new() { Format = MusicFormat.Opus }, 6));
        Assert.Equal(240, MusicPlanner.ExpectedKbps(V0, 6));   // MP3 is stereo at most
        Assert.Equal(0, MusicPlanner.ExpectedKbps(V0 with { Mp3Vbr = 9 }, 2));
        Assert.Equal(500, MusicPlanner.ExpectedKbps(new() { Format = MusicFormat.Vorbis, VorbisQuality = 10 }, 2));
        Assert.Equal(176, MusicPlanner.ExpectedKbps(new() { Format = MusicFormat.Vorbis, VorbisQuality = 5.5 }, 2));
    }

    [Fact]
    public void A_mixed_album_says_how_many_tracks_and_copy_is_offered_only_when_all_are_lossy()
    {
        var mixed = Album("Mixed", V0, Flac, Mp3(320), Mp3(320)).Music!;
        var a = Assert.Single(MusicAdvice.For(mixed));
        Assert.Equal((2, 3), (a.Tracks, a.Of));
        Assert.Contains("mp3", a.Line);
        Assert.Contains(MusicAdvice.Text(MusicLoss.Again), a.Line);
        Assert.False(MusicAdvice.CopyIsBetter(mixed));
        var lossy = Album("Lossy", V0, Mp3(320), Mp3(320)).Music!;
        Assert.Equal(MusicAdvice.Text(MusicLoss.Again), Assert.Single(MusicAdvice.For(lossy)).Line);
        Assert.True(MusicAdvice.CopyIsBetter(lossy));
        lossy.Settings = V0 with { Foobar2000Dsp = "playback" };
        Assert.False(MusicAdvice.CopyIsBetter(lossy));
        Assert.False(MusicAdvice.CopyIsBetter(Album("Unread", V0, Mp3(320), null).Music!));
    }

    [Fact]
    public void A_mixed_queue_names_the_albums_each_thing_is_about()
    {
        QueueJob[] queue = [Album("Good", V0, Flac), Album("One", V0, Mp3(320)), Album("Two", V0, Flac, Mp3(320)), Album("Three", V0, Mp3(320)),
            Album("Grown", new() { Format = MusicFormat.Flac }, Mp3(192)), new() { SourcePath = "/film.mkv" }];
        var advice = MusicAdvice.ForQueue(queue)!;
        Assert.Equal(2, advice.Lines.Count);
        Assert.Contains("One, Two (1/2)", advice.Lines[0].Text);
        Assert.DoesNotContain("Three", advice.Lines[0].Text);
        Assert.Contains("Three", advice.Lines[0].Detail);
        Assert.Contains("Grown", advice.Lines[1].Text);
        Assert.DoesNotContain(advice.Lines, l => l.Detail.Contains("Good"));

        // tried on a selection: what would happen, not what is set
        Assert.Null(MusicAdvice.ForQueue(queue, new MusicSettings { Format = MusicFormat.Copy }));
        var tried = MusicAdvice.ForQueue([queue[4]], V0)!;
        Assert.NotEqual(advice.Title, tried.Title);
        queue[1].Status = JobStatus.Done;
        Assert.DoesNotContain("One", MusicAdvice.ForQueue(queue)!.Lines[0].Detail);
    }

    [Fact]
    public void A_subsonic_song_tells_what_it_is_before_it_is_downloaded()
    {
        static MusicOrigin? Of(string suffix, int kbps, int bits = 0) => MusicOrigin.Of(new SubsonicSong("1", "S", null, null, null, 1, 1, null, 60, 1, suffix, null, kbps, bits, 44100, 2, null, null, false));
        Assert.Equal(new MusicOrigin("mp3", false, 192, 2), Of("mp3", 192));
        Assert.True(Of("FLAC", 900)!.Lossless);
        Assert.False(Of("m4a", 256)!.Lossless);
        Assert.Null(Of("m4a", 800));       // ALAC, most likely: said when it is here
        Assert.Null(Of("m4a", 300, 16));
    }

    [Fact]
    public async Task The_queue_says_it_as_soon_as_the_files_are_read_and_again_when_it_runs()
    {
        if (FfmpegLocator.Locate(null, _dir) is not { } tools) return;
        var album = Path.Combine(_dir, "Old MP3s");
        Directory.CreateDirectory(album);
        foreach (var f in new[] { "01.mp3", "02.mp3" })
            await ProcessRunner.RunAsync(tools.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=d=1", "-ac", "2", "-b:a", "128k", Path.Combine(album, f)]);
        using var queue = new QueueService(new SettingsStore(Path.Combine(_dir, "data")), restoreQueue: false);
        queue.RefreshTools();
        var job = Assert.Single(queue.AddMusic([album], V0));
        for (int i = 0; i < 200 && job.Issues.Count == 0; i++) await Task.Delay(50);
        Assert.Equal(JobStatus.Ready, job.Status);
        Assert.Equal(new MusicOrigin("mp3", false, 128, 2), job.Music!.Tracks[0].Origin);
        var said = MusicAdvice.Text(MusicLoss.AgainBigger);
        Assert.Equal(said, Assert.Single(job.Issues).Message);

        queue.UpdateMusic([job.Id], job.Music.Settings with { Format = MusicFormat.Copy });
        Assert.Empty(job.Issues);
        queue.UpdateMusic([job.Id], V0);
        Assert.Equal(said, Assert.Single(job.Issues).Message);

        var ctx = new RunnerContext(tools, new AppSettings(), queue.Store, new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        Assert.Equal(JobStatus.Warning, job.Status);
        Assert.Equal(said, Assert.Single(job.Issues).Message);   // the same words, once
        queue.Reset([job.Id]);
        Assert.Single(job.Issues);
    }
}
