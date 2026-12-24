using KnA.Core.Encoding;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

public class MusicPlannerTests
{
    private static MusicSource Src(string codec = "flac", int rate = 96000, int bits = 24, int ch = 2, string fmt = "s32", int? pic = null,
        Dictionary<string, string>? tags = null) => new()
    {
        Path = "/music/Album/01.flac", Codec = codec, SampleRate = rate, Bits = bits, Channels = ch, SampleFormat = fmt,
        Duration = TimeSpan.FromMinutes(3), AudioIndex = 0, PictureIndex = pic, PictureCodec = pic is null ? null : "mjpeg",
        Tags = tags ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
    };

    [Theory]
    [InlineData(96000, 0, null, 96000)]
    [InlineData(96000, 48000, null, 48000)]
    [InlineData(88200, 48000, null, 44100)]     // 44.1 kHz family kept
    [InlineData(176400, 96000, null, 88200)]
    [InlineData(192000, 0, "mp3", 48000)]      // MP3 tops at 48 kHz
    [InlineData(88200, 0, "mp3", 44100)]
    [InlineData(44100, 0, "opus", 48000)]      // Opus only takes 48 kHz (and lower)
    [InlineData(44100, 0, null, 44100)]
    public void Target_rate_keeps_the_family(int source, int max, string? format, int expected)
    {
        IReadOnlyList<int>? allowed = format switch
        {
            "mp3" => MusicFormats.Of(MusicFormat.Mp3).Rates,
            "opus" => MusicFormats.Of(MusicFormat.Opus).Rates,
            _ => null,
        };
        Assert.Equal(expected, MusicPlanner.TargetRate(source, max, allowed));
    }

    [Fact]
    public void Lossless_untouched_is_verified_sample_by_sample()
    {
        var p = MusicPlanner.Plan(Src(), new MusicSettings { Format = MusicFormat.Flac }, "/out/01.flac", MusicEnvironment.Default);
        Assert.Equal("s32le", p.VerifyAs);
        Assert.Contains("-bits_per_raw_sample", p.Args);
        Assert.DoesNotContain("-af", p.Args);
        Assert.Empty(p.Warnings);
    }

    [Fact]
    public void Lowering_to_16_44_resamples_with_soxr_and_dither()
    {
        var p = MusicPlanner.Plan(Src(), new MusicSettings { Format = MusicFormat.Flac, MaxBitDepth = 16, MaxSampleRate = 48000 }, "/out/01.flac", MusicEnvironment.Default);
        var af = p.Args[p.Args.ToList().IndexOf("-af") + 1];
        Assert.Contains("aresample=48000", af);
        Assert.Contains("resampler=soxr", af);
        Assert.Contains("dither_method=triangular", af);
        Assert.Contains("osf=s16", af);
        Assert.Null(p.VerifyAs);
        Assert.Equal(16, p.Bits);
    }

    [Fact]
    public void Without_soxr_ffmpeg_resamples_on_its_own()
    {
        var p = MusicPlanner.Plan(Src(), new MusicSettings { Format = MusicFormat.Mp3 }, "/out/01.mp3", MusicEnvironment.Default with { Soxr = false });
        Assert.DoesNotContain(p.Args, a => a.Contains("soxr"));
        Assert.Contains("48000", p.Args);
    }

    [Fact]
    public void Surround_to_mp3_is_mixed_down_to_stereo()
    {
        var p = MusicPlanner.Plan(Src(ch: 6), new MusicSettings { Format = MusicFormat.Mp3 }, "/out/01.mp3", MusicEnvironment.Default);
        Assert.Equal(2, p.Channels);
        var i = p.Args.ToList().IndexOf("-ac");
        Assert.Equal("2", p.Args[i + 1]);
        Assert.Contains("-id3v2_version", p.Args);
        Assert.Contains("-q:a", p.Args);    // V0 by default
    }

    [Fact]
    public void Lossy_to_lossy_and_lossy_to_lossless_are_said()
    {
        var mp3 = Src("mp3", 44100, 0, 2, "fltp");
        Assert.NotEmpty(MusicPlanner.Plan(mp3, new MusicSettings { Format = MusicFormat.Opus }, "/o.opus", MusicEnvironment.Default).Warnings);
        Assert.NotEmpty(MusicPlanner.Plan(mp3, new MusicSettings { Format = MusicFormat.Flac }, "/o.flac", MusicEnvironment.Default).Warnings);
    }

    [Fact]
    public void Ogg_outputs_carry_the_cover_as_a_picture_comment()
    {
        var p = MusicPlanner.Plan(Src(pic: 1), new MusicSettings { Format = MusicFormat.Opus }, "/o.opus", MusicEnvironment.Default);
        Assert.True(p.OggPicture);
        Assert.Contains(MusicPlanner.PictureFilePlaceholder, p.Args);
        Assert.DoesNotContain("attached_pic", p.Args);
        var f = MusicPlanner.Plan(Src(pic: 1), new MusicSettings { Format = MusicFormat.Flac }, "/o.flac", MusicEnvironment.Default);
        Assert.Contains("attached_pic", f.Args);
        Assert.False(f.OggPicture);
    }

    [Fact]
    public void A_folder_cover_fills_a_track_without_one()
    {
        var p = MusicPlanner.Plan(Src(), new MusicSettings { Format = MusicFormat.Mp3 }, "/o.mp3", MusicEnvironment.Default, "/music/Album/cover.jpg");
        Assert.Equal("/music/Album/cover.jpg", p.CoverFile);
        Assert.Contains("1:0", p.Args);
        var none = MusicPlanner.Plan(Src(), new MusicSettings { Format = MusicFormat.Mp3, Cover = MusicCover.None }, "/o.mp3", MusicEnvironment.Default, "/music/Album/cover.jpg");
        Assert.Null(none.CoverFile);
    }

    [Fact]
    public void Aac_by_qaac_goes_through_a_wav_pipe_then_a_remux_with_tags()
    {
        var env = MusicEnvironment.Default with { Encoders = AudioEncoderSet.Default with { ExternalQaac = true } };
        var p = MusicPlanner.Plan(Src(pic: 1), new MusicSettings { Format = MusicFormat.Aac }, "/o.m4a", env);
        Assert.Equal(AudioEncoderSet.Qaac, p.ExternalEncoder);
        Assert.NotNull(p.PreArgs);
        Assert.Contains("wav", p.PreArgs!);
        Assert.Equal(MusicPlanner.ExternalAudioPlaceholder, p.Args[p.Args.ToList().IndexOf("-i") + 1]);
        Assert.Contains("1:1", p.Args);     // the cover from the source, which is input 1 here
        Assert.Equal("ipod", p.Muxer);
    }

    [Fact]
    public void Template_names_are_safe_on_fat32()
    {
        var src = Src(tags: new(StringComparer.OrdinalIgnoreCase)
        {
            ["album_artist"] = "AC/DC", ["album"] = "Who Made Who?", ["date"] = "1986-05-24", ["track"] = "3/9", ["disc"] = "1/2", ["title"] = "D.T.: \"live\"",
        });
        var track = new MusicTrack { Source = src.Path, Relative = "01.flac" };
        var s = new MusicSettings { Format = MusicFormat.Mp3, NameTemplate = "{albumartist}/{year} - {album}/{disc}{track} - {title}" };
        var path = MusicPlanner.OutputPath(track, src, s, "/out", multiDisc: false);
        Assert.Equal(Path.Combine("/out", "AC-DC", "1986 - Who Made Who-", "1-03 - D.T.- -live-.mp3"), path);
    }

    [Fact]
    public void Without_template_the_source_folders_are_kept()
    {
        var job = MusicLibrary.Create("/music/Album", ["/music/Album/CD1/01 A.flac"], new MusicSettings { Format = MusicFormat.Opus });
        var root = MusicPlanner.OutputRoot(job, null);
        Assert.Equal(Path.Combine("/music", "Album [Opus]"), root);
        Assert.Equal(Path.Combine(root, "CD1", "01 A.opus"), MusicPlanner.OutputPath(job.Tracks[0], null, job.Settings, root, true));
        Assert.True(MusicLibrary.IsOutputFolderName("Album [Opus]"));
        Assert.Equal(Path.Combine("/elsewhere", "Album"), MusicPlanner.OutputRoot(job, "/elsewhere"));
    }

    /// <summary>Releases are often named "… [FLAC]": only the folder KnA made next to its source is skipped.</summary>
    [Fact]
    public void A_release_named_like_an_output_folder_is_a_source()
    {
        var dir = Directory.CreateTempSubdirectory("kna-names-").FullName;
        try
        {
            foreach (var album in new[] { "Artist - One (1977) [FLAC]", "Two", "Two [Opus]" })
                File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(dir, album)).FullName, "01 A.flac"), [0]);
            Assert.Equal(["Artist - One (1977) [FLAC]", "Two"], MusicLibrary.Albums([dir]).Select(a => Path.GetFileName(a.Root)));
            Assert.Single(MusicLibrary.Albums([Path.Combine(dir, "Artist - One (1977) [FLAC]")]));
            Assert.Single(MusicLibrary.Albums([Path.Combine(dir, "Two [Opus]")]));   // chosen as such
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Picture_block_follows_the_flac_layout()
    {
        var b = MusicRunner.PictureBlock([1, 2, 3], "image/png");
        Assert.Equal(4 + 4 + 9 + 4 + 16 + 4 + 3, b.Length);
        Assert.Equal(3, b[3]);                 // front cover
        Assert.Equal(9, b[7]);                 // mime length
        Assert.Equal(3, b[^4]);                // image length
    }

    [Fact]
    public void Natural_order_and_disc_folders()
    {
        var l = new[] { "Track 10.flac", "Track 2.flac", "track 1.flac" }.Order(NaturalComparer.Instance).ToList();
        Assert.Equal(["track 1.flac", "Track 2.flac", "Track 10.flac"], l);
        Assert.True(MusicLibrary.IsDiscFolder("CD1"));
        Assert.True(MusicLibrary.IsDiscFolder("Disc 2"));
        Assert.False(MusicLibrary.IsDiscFolder("Cdrama"));
    }

    [Fact]
    public void Probe_reads_ogg_tags_from_the_track()
    {
        const string json = """
            {"streams":[{"index":0,"codec_name":"opus","codec_type":"audio","sample_fmt":"fltp","sample_rate":"48000","channels":2,
              "tags":{"title":"T","ARTIST":"A","track":"3/10"}}],
             "format":{"format_name":"ogg","duration":"181.5","tags":{}}}
            """;
        var s = MusicProbe.Parse("/x.opus", json);
        Assert.True(s.StreamTags);
        Assert.Equal("A", s.Tag("artist"));
        Assert.Equal(0, s.Bits);
        Assert.False(s.IsLossless);
        Assert.Equal(181.5, s.Duration.TotalSeconds);
    }
}

/// <summary>Real conversions with the FFmpeg of the machine (skipped without one).</summary>
public sealed class MusicRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-music-").FullName;
    private readonly FfmpegTools? _tools;

    public MusicRunnerTests() => _tools = FfmpegLocator.Locate(null, _dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task MakeAlbumAsync(string album)
    {
        var t = _tools!;
        Directory.CreateDirectory(Path.Combine(album, "CD1"));
        Directory.CreateDirectory(Path.Combine(album, "CD2"));
        await Run(t.Ffmpeg, "-f", "lavfi", "-i", "color=red:s=64x64", "-frames:v", "1", Path.Combine(album, "cover.jpg"));
        string[] files = [Path.Combine(album, "CD1", "01 First.flac"), Path.Combine(album, "CD1", "02 Second.flac"), Path.Combine(album, "CD2", "01 Third.flac")];
        for (int i = 0; i < files.Length; i++)
        {
            var disc = i < 2 ? "1" : "2";
            await Run(t.Ffmpeg, "-f", "lavfi", "-i", $"sine=f={440 + i * 110}:d=2:sample_rate=96000", "-c:a", "flac", "-sample_fmt", "s32", "-bits_per_raw_sample", "24",
                "-metadata", $"title=Tïtle {i + 1}", "-metadata", "artist=Ärtist", "-metadata", "album=Älbum", "-metadata", $"track={(i < 2 ? i + 1 : 1)}/2",
                "-metadata", $"disc={disc}/2", files[i]);
        }
    }

    private static async Task Run(string exe, params string[] args)
    {
        var r = await ProcessRunner.RunAsync(exe, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        if (r.ExitCode != 0) throw new InvalidOperationException(r.StdErr);
    }

    private async Task<QueueJob> ConvertAsync(string album, MusicSettings s)
    {
        var (root, files) = MusicLibrary.Albums([album]).Single();
        var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        var ctx = new RunnerContext(_tools!, new AppSettings(), store, new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        return job;
    }

    private async Task<string> ProbeAsync(string file, string entries)
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffprobe, ["-v", "error", "-show_entries", entries, "-of", "default=nw=1", file]);
        return r.StdOut;
    }

    [Fact]
    public async Task Flac_album_to_flac_keeps_samples_tags_and_cover()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Älbum");
        await MakeAlbumAsync(album);
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac, FlacLevel = 5 });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.Equal(3, job.Music!.Tracks.Count);
        var outRoot = Path.Combine(_dir, "Älbum [FLAC]");
        Assert.Equal(outRoot, job.OutputPath);
        var first = Path.Combine(outRoot, "CD1", "01 First.flac");
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(Path.Combine(outRoot, "cover.jpg")));
        Assert.Contains("samples identical", job.Log);
        var info = await ProbeAsync(first, "stream=sample_rate,bits_per_raw_sample:format_tags=title,artist,disc");
        Assert.Contains("sample_rate=96000", info);
        Assert.Contains("bits_per_raw_sample=24", info);
        Assert.Contains("Tïtle 1", info);
        Assert.Contains("disc=1/2", info, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(outRoot, MusicRunner.TempPrefix + "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Hi_res_to_opus_and_mp3_resamples_and_carries_the_cover()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Album");
        await MakeAlbumAsync(album);
        var opus = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Opus });
        Assert.True(opus.Status is JobStatus.Done, opus.Message + "\n" + opus.Log);
        var o = Path.Combine(_dir, "Album [Opus]", "CD2", "01 Third.opus");
        var info = await ProbeAsync(o, "stream=codec_name,sample_rate:stream_tags=title,METADATA_BLOCK_PICTURE:stream_disposition=attached_pic");
        Assert.Contains("codec_name=opus", info);
        Assert.Contains("Tïtle 3", info);
        Assert.Contains("attached_pic=1", info);    // the folder's cover, as a picture comment
        Assert.Single(info.Split('\n'), l => l.StartsWith("TAG:title=", StringComparison.OrdinalIgnoreCase));   // not twice

        var mp3 = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Mp3, NameTemplate = "{albumartist}/{album}/{disc}{track} - {title}", OutputFolder = Path.Combine(_dir, "usb") });
        Assert.True(mp3.Status is JobStatus.Done, mp3.Message + "\n" + mp3.Log);
        var m = Path.Combine(_dir, "usb", "Ärtist", "Älbum", "2-01 - Tïtle 3.mp3");
        Assert.True(File.Exists(m), string.Join("\n", Directory.EnumerateFiles(Path.Combine(_dir, "usb"), "*", SearchOption.AllDirectories)));
        var mi = await ProbeAsync(m, "stream=sample_rate:stream_disposition=attached_pic");
        Assert.Contains("sample_rate=48000", mi);
        Assert.Contains("attached_pic=1", mi);
    }

    [Fact]
    public async Task Stopped_album_resumes_and_existing_outputs_are_not_replaced()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Resume");
        await MakeAlbumAsync(album);
        var s = new MusicSettings { Format = MusicFormat.Wav, MaxBitDepth = 16, MaxSampleRate = 44100 };
        var job = await ConvertAsync(album, s);
        Assert.True(job.Status is JobStatus.Done, job.Message + "\n" + job.Log);
        var wav = Path.Combine(_dir, "Resume [WAV]", "CD1", "01 First.wav");
        var info = await ProbeAsync(wav, "stream=codec_name,sample_rate");
        Assert.Contains("pcm_s16le", info);
        Assert.Contains("sample_rate=44100", info);
        // a second job on the same album finds the files already there
        var again = await ConvertAsync(album, s);
        Assert.Equal(JobStatus.Warning, again.Status);
        Assert.All(again.Music!.Tracks, t => Assert.Equal(MusicTrackStatus.Skipped, t.Status));
    }

    [Theory]
    [InlineData(MusicFormat.Flac, true)]
    [InlineData(MusicFormat.Alac, true)]
    [InlineData(MusicFormat.Wav, true)]
    [InlineData(MusicFormat.Aiff, true)]
    [InlineData(MusicFormat.WavPack, true)]
    [InlineData(MusicFormat.Aac, false)]
    [InlineData(MusicFormat.Vorbis, false)]
    [InlineData(MusicFormat.Copy, false)]
    public async Task Every_format_converts(MusicFormat format, bool verified)
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "All " + format);
        await MakeAlbumAsync(album);
        var job = await ConvertAsync(album, new MusicSettings { Format = format });
        Assert.True(job.Status is JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.Equal(verified ? 3 : 0, job.Log.Split('\n').Count(l => l.Contains("samples identical", StringComparison.Ordinal)));
        var file = job.Music!.Tracks[0].Output!;
        var info = await ProbeAsync(file, "stream=bits_per_raw_sample,sample_rate:format_tags=title:stream_tags=title");
        Assert.Contains("Tïtle 1", info);
        if (verified) Assert.Contains("sample_rate=96000", info);
    }

    [Fact]
    public async Task Ogg_source_tags_reach_a_flac_output()
    {
        if (_tools is null) return;
        var dir = Path.Combine(_dir, "Ogg");
        Directory.CreateDirectory(dir);
        await Run(_tools.Ffmpeg, "-f", "lavfi", "-i", "sine=f=500:d=2", "-c:a", "libvorbis", "-metadata", "title=Ogg title", "-metadata", "artist=Ogg artist",
            Path.Combine(dir, "a.ogg"));
        var job = await ConvertAsync(dir, new MusicSettings { Format = MusicFormat.Flac });
        Assert.Equal(JobStatus.Warning, job.Status);   // lossy to lossless is said
        var info = await ProbeAsync(job.Music!.Tracks[0].Output!, "format_tags=title,artist");
        Assert.Contains("Ogg title", info);
        Assert.Contains("Ogg artist", info);
    }
}
