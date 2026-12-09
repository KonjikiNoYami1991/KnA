using System.Globalization;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

public class LoudnessUnitTests
{
    [Fact]
    public void Gating_drops_silence_and_quiet_blocks()
    {
        Assert.Equal(-20, MusicLoudness.Integrate(Enumerable.Repeat(-20.0, 50)), 6);
        // silence (below −70) is not part of the mean
        Assert.Equal(-20, MusicLoudness.Integrate([.. Enumerable.Repeat(-20.0, 50), .. Enumerable.Repeat(-90.0, 500)]), 6);
        // blocks more than 10 LU below the ungated mean are dropped too
        Assert.Equal(-20, MusicLoudness.Integrate([.. Enumerable.Repeat(-20.0, 50), .. Enumerable.Repeat(-45.0, 50)]), 6);
        Assert.True(double.IsNegativeInfinity(MusicLoudness.Integrate([-80, double.NegativeInfinity])));
        // an album is its blocks together, not the mean of its tracks' values
        var loud = new MusicLoudness(Enumerable.Repeat(-10.0, 10).ToList(), 0.9);
        var quiet = new MusicLoudness(Enumerable.Repeat(-16.0, 90).ToList(), 0.3);
        var album = MusicLoudness.Album([loud, quiet]);
        Assert.Equal(0.9, album.Peak);
        Assert.Equal(-0.691 + 10 * Math.Log10((10 * 0.1 + 90 * Math.Pow(10, -1.6)) / 100) + 0.691, album.Integrated, 6);   // −14.87: power mean
    }

    [Fact]
    public void Parses_ebur128_metadata_and_astats_peak()
    {
        var log = """
            [Parsed_ametadata_3 @ 0x1] frame:0    pts:0       pts_time:0
            [Parsed_ametadata_3 @ 0x1] lavfi.r128.M=-120.691
            [Parsed_ametadata_3 @ 0x1] lavfi.r128.M=-10.500
            [Parsed_ametadata_3 @ 0x1] lavfi.r128.M=-inf
            [Parsed_astats_1 @ 0x2] Overall
            [Parsed_astats_1 @ 0x2] Peak level dB: -6.020600
            """;
        var l = MusicLoudness.Parse(log);
        Assert.Equal(3, l.Blocks.Count);
        Assert.Equal(0.5, l.Peak, 4);
        Assert.Equal(-10.5, l.Integrated, 6);
    }

    [Fact]
    public void ReplayGain_tags_and_opus_r128_gains()
    {
        var track = new MusicLoudness(Enumerable.Repeat(-10.0, 20).ToList(), 0.95);
        var album = new MusicLoudness(Enumerable.Repeat(-12.0, 20).ToList(), 0.99);
        var rg = MusicLoudness.Tags(track, album, MusicFormat.Flac, 0);
        Assert.Equal("-8.00 dB", rg["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal("0.950000", rg["REPLAYGAIN_TRACK_PEAK"]);
        Assert.Equal("-6.00 dB", rg["REPLAYGAIN_ALBUM_GAIN"]);
        Assert.Equal("", rg["R128_TRACK_GAIN"]);   // removed if the source had one
        var opus = MusicLoudness.Tags(track, album, MusicFormat.Opus, 0);
        Assert.Equal("-3328", opus["R128_TRACK_GAIN"]);   // (−23 − −10) × 256
        Assert.Equal("-2816", opus["R128_ALBUM_GAIN"]);
        Assert.Equal("", opus["REPLAYGAIN_TRACK_GAIN"]);  // RFC 7845: no REPLAYGAIN_* in Opus
        // clipping protection for positive gains: a quiet track with a high peak is raised only to full scale
        var quiet = new MusicLoudness(Enumerable.Repeat(-30.0, 20).ToList(), 0.5);
        Assert.Equal("6.02 dB", MusicLoudness.Tags(quiet, null, MusicFormat.Mp3, 0)["REPLAYGAIN_TRACK_GAIN"]);
        // after normalisation the tags tell what is left
        var after = MusicLoudness.Tags(track, null, MusicFormat.Flac, -8);
        Assert.Equal("0.00 dB", after["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal((0.95 * Math.Pow(10, -8 / 20.0)).ToString("0.000000", CultureInfo.InvariantCulture), after["REPLAYGAIN_TRACK_PEAK"]);
    }

    [Fact]
    public void Carried_tags_change_scheme_for_opus_and_back()
    {
        var flac = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["replaygain_track_gain"] = "-7.50 dB", ["replaygain_album_gain"] = "+1.25 dB", ["replaygain_track_peak"] = "0.9" };
        var toOpus = MusicLoudness.Carried(flac, MusicFormat.Opus)!;
        Assert.Equal("-3200", toOpus["R128_TRACK_GAIN"]);   // (−7.5 − 5) × 256
        Assert.Equal("-960", toOpus["R128_ALBUM_GAIN"]);
        Assert.Equal("", toOpus["REPLAYGAIN_TRACK_PEAK"]);
        Assert.Null(MusicLoudness.Carried(flac, MusicFormat.Flac));
        var opus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["R128_TRACK_GAIN"] = "-3200" };
        var back = MusicLoudness.Carried(opus, MusicFormat.Mp3)!;
        Assert.Equal("-7.50 dB", back["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal("", back["R128_TRACK_GAIN"]);
    }

    [Fact]
    public void Normalisation_adds_volume_and_turns_off_the_bit_exact_check()
    {
        var src = new MusicSource { Path = "/a.flac", Codec = "flac", SampleRate = 44100, Bits = 16, Channels = 2, SampleFormat = "s16", Duration = TimeSpan.FromMinutes(3) };
        var level = new MusicLevel(-4.5, new Dictionary<string, string> { ["REPLAYGAIN_TRACK_GAIN"] = "0.00 dB" });
        var p = MusicPlanner.Plan(src, new MusicSettings { Format = MusicFormat.Flac }, "/o/a.flac", MusicEnvironment.Default, null, level);
        var af = p.Args[p.Args.ToList().IndexOf("-af") + 1];
        Assert.StartsWith("volume=-4.50dB,aresample=44100", af);
        Assert.Contains("dither_method=triangular", af);
        Assert.Null(p.VerifyAs);
        Assert.Contains("REPLAYGAIN_TRACK_GAIN=0.00 dB", p.Args);
        var m4a = MusicPlanner.Plan(src, new MusicSettings { Format = MusicFormat.Alac }, "/o/a.m4a", MusicEnvironment.Default, null, level);
        Assert.Equal("0.00 dB", m4a.Mp4Tags!["REPLAYGAIN_TRACK_GAIN"]);
    }
}

/// <summary>Loudness measured and written with the FFmpeg of the machine (skipped without one).</summary>
public sealed class LoudnessRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-loud-").FullName;
    private readonly FfmpegTools? _tools;

    public LoudnessRunnerTests() => _tools = FfmpegLocator.Locate(null, _dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static async Task Run(string exe, params string[] args)
    {
        var r = await ProcessRunner.RunAsync(exe, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        if (r.ExitCode != 0) throw new InvalidOperationException(r.StdErr);
    }

    /// <summary>An album of a loud and a quiet track (tones with some noise), both tagged with the album's name.</summary>
    private async Task<string> AlbumAsync()
    {
        var album = Path.Combine(_dir, "Album");
        Directory.CreateDirectory(album);
        (string Name, double Level)[] tracks = [("01 Loud.flac", 0.5), ("02 Quiet.flac", 0.08)];
        foreach (var (name, level) in tracks)
            await Run(_tools!.Ffmpeg, "-f", "lavfi", "-i", $"aevalsrc={level}*sin(440*2*PI*t)+{level / 4}*random(0)|{level}*sin(550*2*PI*t):s=44100:d=6",
                "-c:a", "flac", "-sample_fmt", "s16", "-metadata", "album=Älbum", "-metadata", "title=" + name, Path.Combine(album, name));
        return album;
    }

    private async Task<QueueJob> ConvertAsync(string path, MusicSettings s)
    {
        var (root, files) = MusicLibrary.Albums([path]).Single();
        var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        var ctx = new RunnerContext(_tools!, new AppSettings(), store, new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        return job;
    }

    private async Task<Dictionary<string, string>> TagsAsync(string file)
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffprobe, ["-v", "error", "-show_entries", "format_tags:stream_tags", "-of", "default=nw=1", file]);
        return r.StdOut.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("TAG:", StringComparison.Ordinal) && l.Contains('='))
            .Select(l => l[4..].Split('=', 2)).GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>FFmpeg's own integrated loudness of a file (its summary, 0.1 LU).</summary>
    private async Task<double> FfmpegLufsAsync(string file)
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffmpeg, ["-hide_banner", "-nostats", "-i", file, "-af", "ebur128", "-f", "null", "-"]);
        var line = r.StdErr.Split('\n').Last(l => l.Trim().StartsWith("I:", StringComparison.Ordinal));
        return double.Parse(line.Trim()[2..].Replace("LUFS", "").Trim(), CultureInfo.InvariantCulture);
    }

    private static double Gain(string tag) => double.Parse(tag.Replace("dB", "").Trim(), CultureInfo.InvariantCulture);

    [Fact]
    public async Task Track_and_album_gain_are_written_into_flac_and_match_ffmpeg()
    {
        if (_tools is null) return;
        var album = await AlbumAsync();
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac, ReplayGain = MusicGain.Compute });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        var loud = await TagsAsync(job.Music!.Tracks[0].Output!);
        var quiet = await TagsAsync(job.Music.Tracks[1].Output!);
        // the track gain is −18 minus FFmpeg's own integrated loudness (to its 0.1 LU display)
        Assert.InRange(Gain(loud["REPLAYGAIN_TRACK_GAIN"]) - (-18 - await FfmpegLufsAsync(Path.Combine(album, "01 Loud.flac"))), -0.11, 0.11);
        Assert.True(Gain(quiet["REPLAYGAIN_TRACK_GAIN"]) > Gain(loud["REPLAYGAIN_TRACK_GAIN"]) + 10);
        Assert.Equal(loud["REPLAYGAIN_ALBUM_GAIN"], quiet["REPLAYGAIN_ALBUM_GAIN"]);
        Assert.Equal(loud["REPLAYGAIN_ALBUM_PEAK"], quiet["REPLAYGAIN_ALBUM_PEAK"]);
        Assert.InRange(double.Parse(loud["REPLAYGAIN_TRACK_PEAK"], CultureInfo.InvariantCulture), 0.55, 0.7);
        Assert.Contains("samples identical", job.Log);   // tags only: the audio is untouched
    }

    [Fact]
    public async Task Opus_gets_r128_gains_and_mp3_and_m4a_get_replaygain()
    {
        if (_tools is null) return;
        var album = await AlbumAsync();
        var opus = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Opus, ReplayGain = MusicGain.Compute, OutputFolder = Path.Combine(_dir, "opus") });
        Assert.True(opus.Status is JobStatus.Done or JobStatus.Warning, opus.Message + "\n" + opus.Log);
        var o = await TagsAsync(opus.Music!.Tracks[0].Output!);
        Assert.True(int.Parse(o["R128_TRACK_GAIN"], CultureInfo.InvariantCulture) < 0);
        Assert.True(o.ContainsKey("R128_ALBUM_GAIN"));
        Assert.False(o.ContainsKey("REPLAYGAIN_TRACK_GAIN"));

        var mp3 = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Mp3, ReplayGain = MusicGain.Compute, OutputFolder = Path.Combine(_dir, "mp3") });
        var m = await TagsAsync(mp3.Music!.Tracks[1].Output!);
        Assert.True(Gain(m["REPLAYGAIN_TRACK_GAIN"]) > 0);
        Assert.True(m.ContainsKey("REPLAYGAIN_ALBUM_PEAK"));

        var aac = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Alac, ReplayGain = MusicGain.Compute, OutputFolder = Path.Combine(_dir, "alac") });
        Assert.True(aac.Status == JobStatus.Done, aac.Message + "\n" + aac.Log);
        var a = await TagsAsync(aac.Music!.Tracks[0].Output!);
        Assert.True(a.ContainsKey("REPLAYGAIN_TRACK_GAIN"), string.Join(", ", a.Keys));
        Assert.True(a.ContainsKey("REPLAYGAIN_ALBUM_GAIN"));
        Assert.Contains("samples identical", aac.Log);   // the M4A still decodes to the same samples after the tags were added
    }

    [Fact]
    public async Task Normalised_tracks_measure_the_target_again()
    {
        if (_tools is null) return;
        var album = await AlbumAsync();
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac, Normalize = MusicNormalize.Track, TargetLufs = -18 });
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        foreach (var t in job.Music!.Tracks)
            Assert.InRange(await FfmpegLufsAsync(t.Output!), -18.2, -17.8);
        Assert.Contains("normalised by", job.Log);
        var tags = await TagsAsync(job.Music.Tracks[0].Output!);
        Assert.InRange(Gain(tags["REPLAYGAIN_TRACK_GAIN"]), -0.1, 0.1);   // what is left after normalisation

        // album normalisation keeps the difference between the tracks
        var byAlbum = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac, Normalize = MusicNormalize.Album, OutputFolder = Path.Combine(_dir, "album") });
        double loud = await FfmpegLufsAsync(byAlbum.Music!.Tracks[0].Output!), quiet = await FfmpegLufsAsync(byAlbum.Music.Tracks[1].Output!);
        double before = await FfmpegLufsAsync(Path.Combine(album, "01 Loud.flac")) - await FfmpegLufsAsync(Path.Combine(album, "02 Quiet.flac"));
        Assert.InRange(loud - quiet - before, -0.2, 0.2);
    }

    [Fact]
    public async Task Keep_carries_tags_into_m4a_and_remove_drops_them()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Tagged");
        Directory.CreateDirectory(album);
        await Run(_tools!.Ffmpeg, "-f", "lavfi", "-i", "sine=d=2", "-c:a", "flac", "-metadata", "REPLAYGAIN_TRACK_GAIN=-3.21 dB", "-metadata", "REPLAYGAIN_TRACK_PEAK=0.500000",
            Path.Combine(album, "a.flac"));
        var keep = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Alac, OutputFolder = Path.Combine(_dir, "keep") });
        Assert.Equal("-3.21 dB", (await TagsAsync(keep.Music!.Tracks[0].Output!))["REPLAYGAIN_TRACK_GAIN"]);
        var remove = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac, ReplayGain = MusicGain.Remove, OutputFolder = Path.Combine(_dir, "remove") });
        Assert.False((await TagsAsync(remove.Music!.Tracks[0].Output!)).ContainsKey("REPLAYGAIN_TRACK_GAIN"));
        var opus = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Opus, OutputFolder = Path.Combine(_dir, "opus-keep") });
        var o = await TagsAsync(opus.Music!.Tracks[0].Output!);
        Assert.Equal(((int)Math.Round((-3.21 - 5) * 256)).ToString(CultureInfo.InvariantCulture), o["R128_TRACK_GAIN"]);
        Assert.False(o.ContainsKey("REPLAYGAIN_TRACK_GAIN"));
    }
}
