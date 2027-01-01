using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Music;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

/// <summary>The side column's sentence and its gold dots: what counts as changed, and from what.</summary>
public class SettingsOverviewTests
{
    private static JobSettings Copy(JobSettings s) => JsonSerializer.Deserialize<JobSettings>(JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;
    private static string[] Tabs(JobSettings now, JobSettings start) => [.. SettingsOverview.Compare(now, start, null).Tabs.Keys];

    [Fact]
    public void Nothing_touched_is_never_marked()
    {
        var odd = new JobSettings
        {
            Frameserver = new() { Kind = FrameserverKind.VapourSynth, Chain = [] }, Demux = new() { Streams = [1, 2] },
            Encoder = new() { RateControl = RateControl.Bitrate, BitrateKbps = 5000 }, PresetName = "mine",
        };
        foreach (var s in PresetStore.BuiltIns.Select(p => p.Settings).Append(new JobSettings()).Append(odd).Concat(Profiles.All.Select(p => odd with { Profile = p.Kind })))
        {
            // the web page's copy went through JSON, and the preset's name is not a setting
            Assert.Same(ChangedSettings.None, SettingsOverview.Compare(Copy(s) with { PresetName = null }, s, "x"));
            Assert.NotEmpty(SettingsOverview.Sentence(s));
        }
    }

    [Fact]
    public void A_change_marks_its_tab_and_undoing_it_takes_the_mark_away()
    {
        var start = new JobSettings();
        Assert.Equal(["video"], Tabs(start with { Codec = VideoCodec.AV1 }, start));
        Assert.Equal(["quality"], Tabs(start with { Resolution = 720 }, start));
        Assert.Equal(["tracks"], Tabs(start with { Subtitles = SubtitleMode.None }, start));
        Assert.Equal(["other"], Tabs(start with { Chunks = start.Chunks with { Enabled = true } }, start));
        Assert.Equal(["quality", "tracks"], Tabs(start with { Quality = QualityLevel.High, AudioCodec = AudioCodec.Opus }, start));
        Assert.Empty(Tabs(start with { Codec = VideoCodec.AV1 } with { Codec = start.Codec }, start));
    }

    [Fact]
    public void Values_without_effect_are_not_a_difference()
    {
        var start = new JobSettings();
        Assert.Empty(Tabs(start with { Chunks = start.Chunks with { TargetSeconds = 90 } }, start));
        Assert.Empty(Tabs(start with { Images = new() { Count = 3 }, Demux = new() { Raw = false }, OcrPictureSubtitles = true }, start));
        var anime = start with { Upscale = new() { Method = UpscaleMethod.Anime4K } };
        Assert.Empty(Tabs(anime with { Upscale = anime.Upscale with { Model = "A" } }, anime));
        var size = start with { Encoder = new() { RateControl = RateControl.TargetSize, TargetSizeMB = 100 } };
        Assert.Empty(Tabs(size with { Quality = QualityLevel.Low }, size));
        // the codec that a fixed profile brings is the profile's, not one more change
        Assert.Equal([L.T("Profile")], SettingsOverview.Compare(start with { Profile = ProfileKind.BlurayAac }, start, null).On("video"));
    }

    /// <summary>A new setting must be given a tab: a difference nobody sees would be a silent one.</summary>
    [Fact]
    public void Every_setting_is_compared()
    {
        var start = new JobSettings { Profile = ProfileKind.UniversalMkv };
        var changed = new Dictionary<string, (JobSettings Now, JobSettings Start)>
        {
            ["Profile"] = (start with { Profile = ProfileKind.Streaming }, start), ["Codec"] = (start with { Codec = VideoCodec.AV1 }, start),
            ["Backend"] = (start with { Backend = EncoderBackend.Nvenc }, start), ["Quality"] = (start with { Quality = QualityLevel.Low }, start),
            ["Resolution"] = (start with { Resolution = 0 }, start), ["Subtitles"] = (start with { Subtitles = SubtitleMode.Softsub }, start),
            ["TenBit"] = (start with { TenBit = false }, start), ["AudioCodec"] = (start with { AudioCodec = AudioCodec.Aac }, start),
            ["AudioBitrate"] = (start with { AudioBitrate = 96 }, start), ["Upscale"] = (start with { Upscale = new() { Method = UpscaleMethod.Placebo } }, start),
            ["UseSidecarSubtitles"] = (start with { UseSidecarSubtitles = false }, start), ["Container"] = (start with { Container = "mp4" }, start),
            ["Hdr"] = (start with { Hdr = HdrMode.Preserve }, start), ["ToneMap"] = (start with { ToneMap = ToneMapCurve.Bt2390 }, start),
            ["ToneMapDynamic"] = (start with { ToneMapDynamic = true }, start), ["VideoFilters"] = (start with { VideoFilters = new() { Denoise = FilterStrength.Light } }, start),
            ["AudioFilters"] = (start with { AudioFilters = new() { Normalize = true } }, start), ["Chunks"] = (start with { Chunks = new() { Enabled = true } }, start),
            ["Frameserver"] = (start with { Frameserver = new() { Kind = FrameserverKind.VapourSynth } }, start), ["Encoder"] = (start with { Encoder = new() { Speed = "slow" } }, start),
            ["TrackRules"] = (start with { TrackRules = new() { AudioLanguages = "ita" } }, start), ["Arguments"] = (start with { Arguments = new() { Muxer = "-x 1" } }, start),
        };
        void Only(string name, JobSettings of, Func<JobSettings, JobSettings> change) => changed[name] = (change(of), of);
        Only("Pro", new() { Profile = ProfileKind.Professional, Codec = VideoCodec.FFV1 }, s => s with { Pro = new() { BitDepth = 10 } });
        Only("Images", new() { Profile = ProfileKind.Images }, s => s with { Images = new() { Format = ImageFormat.Jpeg } });
        Only("Demux", new() { Profile = ProfileKind.Demux }, s => s with { Demux = new() { Raw = false } });
        Only("OcrPictureSubtitles", start with { Subtitles = SubtitleMode.Softsub }, s => s with { OcrPictureSubtitles = true });

        // the preset's name is no setting; quick mode's target exists only there
        var all = typeof(JobSettings).GetProperties().Where(p => p.SetMethod is not null).Select(p => p.Name).Except(["PresetName", "Quick"]);
        Assert.Equal(all.Order(), changed.Keys.Order());
        Assert.All(changed, c => Assert.True(SettingsOverview.Compare(c.Value.Now, c.Value.Start, null).Tabs.Count == 1, c.Key));
    }

    [Fact]
    public void The_note_names_the_starting_point()
    {
        var start = new JobSettings();
        var now = start with { Resolution = 720 };
        Assert.Contains("“Anime”", SettingsOverview.Compare(now, start, "Anime").Note);
        Assert.Equal(L.T("Changed from your default settings: {0}.", L.T("Resolution")), SettingsOverview.Compare(now, start, null).Note);
    }

    [Fact]
    public void The_sentence_says_what_comes_out()
    {
        var s = SettingsOverview.Sentence(new JobSettings { Backend = EncoderBackend.Nvenc, Resolution = 0 });
        Assert.Contains("HEVC 10-bit", s);
        Assert.Contains("MKV", s);
        Assert.Contains(L.T("original resolution"), s);
        Assert.Contains(SubtitleMode.Hardsub.Display(), s);
        Assert.DoesNotContain(L.T("with filters"), s);
        // a remux is told in the profile's own words: no codec, no quality
        Assert.Equal(Profiles.RemuxMkv.Description, SettingsOverview.Sentence(new JobSettings { Profile = ProfileKind.RemuxMkv }));
    }

    [Fact]
    public void Quick_mode_marks_the_limits_and_the_music_that_were_chosen()
    {
        var music = QuickMode.MusicDestinations;
        Assert.Same(ChangedSettings.None, SettingsOverview.Compare(new QuickChoice(), new MusicSettings(), music));
        var d = QuickMode.Catalog.Destinations.First(x => x.Limits.Count > 1);
        Assert.Empty(SettingsOverview.Compare(new QuickChoice { Destination = d.Id, Limit = d.Limits[0].Id }, new(), music).Tabs);
        Assert.Equal(["limit"], SettingsOverview.Compare(new QuickChoice { Destination = d.Id, Limit = d.Limits[1].Id }, new(), music).Tabs.Keys);
        Assert.Equal(2, SettingsOverview.Compare(new QuickChoice { MaxSizeMb = 10, Split = false }, new(), music).On("limit").Count);
        var usual = MusicPresets.Match(music, new())?.Id;
        Assert.Equal(["music"], SettingsOverview.Compare(new QuickChoice(), music.First(m => m.Id != usual).Apply(new()), music).Tabs.Keys);
    }

    [Fact]
    public void Music_is_compared_setting_by_setting()
    {
        var start = new MusicSettings();
        foreach (var d in QuickMode.MusicDestinations.Select(d => d.Settings).Append(start))
        {
            Assert.Same(ChangedSettings.None, SettingsOverview.Compare(d with { }, d, "x"));
            Assert.NotEmpty(SettingsOverview.Sentence(d));
        }
        var mp3 = start with { Format = MusicFormat.Mp3 };
        var opus = start with { Format = MusicFormat.Opus };
        var changed = new Dictionary<string, (MusicSettings Now, MusicSettings Start, string Tab)>
        {
            ["Format"] = (mp3, start, "format"), ["FlacLevel"] = (start with { FlacLevel = 5 }, start, "format"), ["Mp3Vbr"] = (mp3 with { Mp3Vbr = 2 }, mp3, "format"),
            ["Kbps"] = (opus with { Kbps = 96 }, opus, "format"), ["VorbisQuality"] = (start with { Format = MusicFormat.Vorbis, VorbisQuality = 4 }, start with { Format = MusicFormat.Vorbis }, "format"),
            ["MaxSampleRate"] = (start with { MaxSampleRate = 48000 }, start, "format"), ["MaxBitDepth"] = (start with { MaxBitDepth = 16 }, start, "format"),
            ["Channels"] = (start with { Channels = 2 }, start, "format"), ["Verify"] = (start with { Verify = false }, start, "format"),
            ["DsdRate"] = (start with { DsdRate = 176400 }, start, "sound"), ["SacdArea"] = (start with { SacdArea = SacdArea.Multichannel }, start, "sound"),
            ["ReplayGain"] = (start with { ReplayGain = MusicGain.Compute }, start, "sound"), ["Normalize"] = (start with { Normalize = MusicNormalize.Album }, start, "sound"),
            ["TargetLufs"] = (start with { Normalize = MusicNormalize.Album, TargetLufs = -14 }, start with { Normalize = MusicNormalize.Album }, "sound"),
            ["Foobar2000Dsp"] = (start with { Foobar2000Dsp = "playback" }, start, "sound"),
            ["Cover"] = (start with { Cover = MusicCover.None }, start, "tags"), ["CoverMaxSize"] = (start with { CoverMaxSize = 500 }, start, "tags"), ["AutoTag"] = (start with { AutoTag = true }, start, "tags"),
            ["NameTemplate"] = (start with { NameTemplate = "{title}" }, start, "folders"), ["OutputFolder"] = (start with { OutputFolder = "/music" }, start, "folders"),
            ["Overwrite"] = (start with { Overwrite = true }, start, "folders"),
        };
        // how many tracks at once is not in the forms
        Assert.Equal(typeof(MusicSettings).GetProperties().Where(p => p.SetMethod is not null).Select(p => p.Name).Except(["Parallel"]).Order(), changed.Keys.Order());
        Assert.All(changed, c => Assert.Equal([c.Value.Tab], SettingsOverview.Compare(c.Value.Now, c.Value.Start, null).Tabs.Keys));
        Assert.All(changed, c => Assert.Single(SettingsOverview.Compare(c.Value.Now, c.Value.Start, null).On(c.Value.Tab)));
    }

    [Fact]
    public void Music_values_another_format_left_behind_count_for_nothing()
    {
        var hires = new MusicSettings { MaxSampleRate = 96000, MaxBitDepth = 16, FlacLevel = 5 };
        var opus = hires with { Format = MusicFormat.Opus };
        Assert.Equal("Opus 160k", opus.Label);
        Assert.DoesNotContain("96", SettingsOverview.Sentence(opus));
        Assert.Equal([L.T("Format")], SettingsOverview.Compare(opus, hires, null).On("format"));
        var copy = hires with { Format = MusicFormat.Copy, Normalize = MusicNormalize.Track, Channels = 1 };
        Assert.Equal(L.T("Copy"), copy.Label);
        Assert.Empty(MusicFormats.RateLimits(MusicFormat.Opus));
        Assert.Equal([48000, 44100], MusicFormats.RateLimits(MusicFormat.Mp3));
        Assert.Equal("MP3 320k", (new MusicSettings { Format = MusicFormat.Mp3, Mp3Vbr = null, Kbps = 512 }).Label);
    }

    [Fact]
    public void The_music_sentence_says_what_comes_out_and_where()
    {
        var s = SettingsOverview.Sentence(new MusicSettings { Format = MusicFormat.Mp3, MaxSampleRate = 48000, Channels = 2, Normalize = MusicNormalize.Album, OutputFolder = "/music" });
        Assert.Contains("MP3 V0", s);
        Assert.Contains(L.T("up to {0} kHz", "48"), s);
        Assert.Contains(L.T("Volume: every album to {0} LUFS.", "-18"), s);
        Assert.Contains("/music", s);
    }

    [Fact]
    public void Every_text_is_translated()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "src", "KnA.Core", "Settings", "SettingsOverview.cs"));
        var keys = System.Text.RegularExpressions.Regex.Matches(source, "L\\.T\\(\"([^\"]+)\"|, \"([A-Z][^\"]+)\"\\);|[?:] \"([a-zA-Z][^\"]+)\"(?=[,): ])").Select(m => m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Distinct().ToList();
        Assert.True(keys.Count > 30);
        Assert.All(keys, k => Assert.True(L.ItalianTable.ContainsKey(k), "Italian missing: " + k));
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d.FullName, "KnA.slnx"))) d = d.Parent!;
        return d.FullName;
    }
}
