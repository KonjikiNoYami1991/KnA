using System.Text.Json;
using KnA.Core.Accounts;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Quick mode: destinations with sourced limits, settings built for the machine's GPU, the "Pro" switch.</summary>
public sealed class QuickModeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-quick-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static FfmpegCapabilities Caps(params EncoderCapability[] encoders) => new("test", encoders, true, DateTimeOffset.Now);

    [Fact]
    public void The_shipped_destinations_are_valid_and_every_limit_names_its_source()
    {
        var c = QuickMode.BuiltIn;
        Assert.Equal(QuickMode.CurrentSchema, c.Schema);
        Assert.Equal(["whatsapp", "telegram", "signal", "discord", "email", "instagram", "facebook", "tiktok", "x", "threads", "bluesky",
            "linkedin", "snapchat", "pinterest", "youtube", "twitch", "tv", "archive"], c.Destinations.Select(d => d.Id));
        // Every destination sits in a listed category; the pickers show them grouped, in the file's order.
        Assert.Equal(["messages", "social", "video", "home"], c.Groups().Select(g => g.Id));
        Assert.Equal(c.Destinations.Count, c.Groups().Sum(g => g.Destinations.Count));
        Assert.All(c.Categories, k => Assert.True(L.ItalianTable.ContainsKey(k.Name), "Italian missing: " + k.Name));
        // A category the program does not know (a newer file) still shows its destinations, under "Other".
        var newer = c with { Destinations = [.. c.Destinations, c.Destinations[0] with { Id = "new", Category = "future" }] };
        Assert.Equal("other", newer.Groups()[^1].Id);
        foreach (var d in c.Destinations)
        {
            Assert.True(L.ItalianTable.ContainsKey(d.Name), "Italian missing: " + d.Name);
            Assert.True(L.ItalianTable.ContainsKey(d.Description), "Italian missing: " + d.Description);
            foreach (var l in d.Limits)
            {
                Assert.True(Uri.TryCreate(l.Source, UriKind.Absolute, out var u) && u.Scheme == "https", d.Id + "/" + l.Id + ": no source");
                Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", l.Checked);
                Assert.True(L.ItalianTable.ContainsKey(l.Name), "Italian missing: " + l.Name);
                if (l.Note is { } n) Assert.True(L.ItalianTable.ContainsKey(n), "Italian missing: " + n);
            }
        }
        // The file in the repository is the one the program reads (and the copy that refreshes the others).
        var repo = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "KnA.Core", "Settings", QuickMode.FileName);
        if (File.Exists(repo)) Assert.NotNull(QuickMode.Parse(File.ReadAllText(repo)));
    }

    [Fact]
    public void A_limited_destination_becomes_a_target_size_on_the_gpu()
    {
        var caps = Caps(new EncoderCapability(VideoCodec.H264, EncoderBackend.Nvenc, "h264_nvenc", true, true, false, null),
                        new EncoderCapability(VideoCodec.H264, EncoderBackend.Software, "libx264", true, true, true, null));
        var plan = QuickMode.Build(new QuickChoice { Destination = "discord", Limit = "free" }, caps);
        var s = plan.Settings;
        Assert.Equal(ProfileKind.Streaming, s.Profile);
        Assert.Equal(VideoCodec.H264, s.Codec);
        Assert.Equal(EncoderBackend.Nvenc, s.Backend);
        Assert.False(s.TenBit);
        Assert.Equal("mp4", s.Container);
        Assert.Equal(720, s.Resolution);   // the free account's limit is better spent on 720p
        Assert.Equal(RateControl.TargetSize, s.Encoder.RateControl);
        // 20 MB as Discord counts them (decimal) is 19.07 MiB, the unit of the target size.
        Assert.Equal(20_000_000 / 1048576.0, s.Encoder.TargetSizeMB!.Value, 2);
        Assert.Equal(20, plan.SizeMb);
        Assert.Contains("Discord", plan.Summary);
    }

    [Fact]
    public void The_users_own_size_wins_only_below_the_apps_limit()
    {
        var lower = QuickMode.Build(new QuickChoice { Destination = "discord", Limit = "nitro", MaxSizeMb = 30 }, null);
        Assert.Equal(30, lower.SizeMb);
        var higher = QuickMode.Build(new QuickChoice { Destination = "discord", Limit = "free", MaxSizeMb = 300 }, null);
        Assert.Equal(20, higher.SizeMb);
        // No limit at all: quality decides; an own size makes one.
        Assert.Equal(RateControl.Auto, QuickMode.Build(new QuickChoice { Destination = "archive" }, null).Settings.Encoder.RateControl);
        var own = QuickMode.Build(new QuickChoice { Destination = "tv", MaxSizeMb = 4000 }, null);
        Assert.Equal(RateControl.TargetSize, own.Settings.Encoder.RateControl);
        // YouTube's 256 GB is a limit, not a goal.
        var yt = QuickMode.Build(new QuickChoice { Destination = "youtube" }, null);
        Assert.Equal(RateControl.Auto, yt.Settings.Encoder.RateControl);
        Assert.Null(yt.SizeMb);
        Assert.Equal(0, yt.Settings.Resolution);
    }

    [Fact]
    public void Ten_bit_destinations_fall_back_to_eight_bit_or_the_cpu()
    {
        var eightBitGpu = Caps(new EncoderCapability(VideoCodec.HEVC, EncoderBackend.Qsv, "hevc_qsv", true, true, false, null));
        var p = QuickMode.Build(new QuickChoice { Destination = "archive" }, eightBitGpu).Settings;
        Assert.Equal((EncoderBackend.Qsv, false), (p.Backend, p.TenBit));
        var tenBitGpu = Caps(new EncoderCapability(VideoCodec.HEVC, EncoderBackend.Qsv, "hevc_qsv", true, true, false, null),
                             new EncoderCapability(VideoCodec.HEVC, EncoderBackend.Nvenc, "hevc_nvenc", true, true, true, null));
        Assert.Equal(EncoderBackend.Nvenc, QuickMode.Build(new QuickChoice { Destination = "tv" }, tenBitGpu).Settings.Backend);
        var none = QuickMode.Build(new QuickChoice { Destination = "tv" }, Caps(new EncoderCapability(VideoCodec.HEVC, EncoderBackend.Nvenc, "hevc_nvenc", true, false, false, "no GPU")));
        Assert.Equal((EncoderBackend.Software, true), (none.Settings.Backend, none.Settings.TenBit));
        Assert.Equal(SubtitleMode.Softsub, none.Settings.Subtitles);
    }

    [Fact]
    public void An_unknown_choice_falls_back_and_track_rules_travel_with_the_user()
    {
        var rules = new TrackRules { AudioLanguages = "ita" };
        var plan = QuickMode.Build(new QuickChoice { Destination = "nope", Limit = "nope" }, null, new JobSettings { TrackRules = rules });
        Assert.Equal("whatsapp", QuickMode.Find("nope").Id);
        Assert.Equal(64, plan.SizeMb);
        Assert.Equal(rules, plan.Settings.TrackRules);
    }

    [Fact]
    public void A_newer_downloaded_file_replaces_the_shipped_one_and_a_broken_one_is_ignored()
    {
        Assert.Null(QuickMode.Parse("{ \"schema\": 1, \"destinations\": [] }"));
        Assert.Null(QuickMode.Parse("{ \"schema\": 99, \"destinations\": [{ \"id\": \"x\", \"name\": \"X\" }] }"));
        Assert.Null(QuickMode.Parse("not json"));
        Assert.Null(QuickMode.Parse("{ \"schema\": 1, \"destinations\": [{ \"id\": \"x\", \"name\": \"X\", \"limits\": [{ \"id\": \"a\", \"mb\": 0 }] }] }"));

        var older = QuickMode.BuiltIn with { Updated = "2000-01-01" };
        File.WriteAllText(Path.Combine(_dir, QuickMode.FileName), JsonSerializer.Serialize(older, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        QuickMode.LoadCached(_dir);
        Assert.Equal(QuickMode.BuiltIn.Updated, QuickMode.Catalog.Updated);
    }

    [Fact]
    public void Existing_settings_stay_pro_and_a_new_install_starts_quick()
    {
        var store = new SettingsStore(_dir);
        Assert.False(store.Load().IsPro);   // nothing saved yet: a new install
        File.WriteAllText(store.SettingsPath, "{ \"theme\": \"Dark\" }");
        Assert.True(store.Load().IsPro);    // written before quick mode existed
        var s = store.Load();
        s.Pro = false;
        s.Quick = new QuickChoice { Destination = "telegram", Limit = "premium" };
        store.Save(s);
        var back = store.Load();
        Assert.False(back.IsPro);
        Assert.Equal("premium", back.Quick.Limit);
    }

    [Fact]
    public void Each_account_keeps_its_own_switch_and_choice()
    {
        var data = new UserDataStore(_dir, new PresetStore(_dir));
        var id = Guid.NewGuid();
        data.SaveSettings(id, data.SettingsOf(id) with { Pro = true, Quick = new QuickChoice { Destination = "youtube" } });
        var back = data.SettingsOf(id);
        Assert.True(back.Pro);
        Assert.Equal("youtube", back.Quick!.Destination);
    }
}

/// <summary>Quick mode against the length of the file: lower resolution, parts, or a warning.</summary>
public sealed class QuickFitTests
{
    private static KnA.Core.Media.MediaInfo Film(double minutes) => new()
    {
        Path = "/films/film.mkv",
        Duration = TimeSpan.FromMinutes(minutes),
        Video = [new KnA.Core.Media.VideoStream { Index = 0, Kind = "video", CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 24 }],
    };

    private static JobSettings Quick(string destination, string limit, bool split = true) =>
        QuickMode.Build(new QuickChoice { Destination = destination, Limit = limit, Split = split }, null).Settings;

    [Fact]
    public void A_short_clip_fits_a_longer_one_gets_a_lower_resolution()
    {
        var s = Quick("whatsapp", "video");
        Assert.Equal(64, s.Quick!.SizeMb);
        Assert.Equal(QuickFitKind.Fits, QuickFit.Assess(s, Film(2), new JobEdit(), 128).Kind);
        var ten = QuickFit.Assess(s, Film(10), new JobEdit(), 128);
        Assert.Equal((QuickFitKind.LowerResolution, 540), (ten.Kind, ten.Height));
        Assert.Contains("540p", ten.Message);
    }

    [Fact]
    public void An_hour_is_cut_into_parts_that_each_fit_or_only_warned_about()
    {
        var hour = QuickFit.Assess(Quick("whatsapp", "video"), Film(60), new JobEdit(), 128);
        Assert.Equal(QuickFitKind.Split, hour.Kind);
        Assert.InRange(hour.Parts, 4, 6);
        Assert.InRange(hour.Height, 480, 720);
        Assert.Contains("Sent as a document", hour.Message);   // the larger limit of the same app is offered
        // Each part, on its own, fits at that resolution.
        var part = new JobEdit { TrimStart = 0, TrimEnd = hour.PartSeconds };
        Assert.Equal(QuickFitKind.Fits, QuickFit.Assess(Quick("whatsapp", "video") with { Quick = Quick("whatsapp", "video").Quick! with { Height = hour.Height } }, Film(60), part, 128).Kind);

        var warned = QuickFit.Assess(Quick("whatsapp", "video", split: false), Film(60), new JobEdit(), 128);
        Assert.Equal(QuickFitKind.TooLong, warned.Kind);
        Assert.Contains(hour.Parts.ToString(System.Globalization.CultureInfo.InvariantCulture), warned.Message);
        var absurd = QuickFit.Assess(Quick("discord", "free"), Film(180), new JobEdit(), 128);
        Assert.Equal(QuickFitKind.TooLong, absurd.Kind);
        Assert.Contains("Nitro Basic", absurd.Message);
        // No size and no length limit: nothing to check.
        Assert.Null(QuickMode.Build(new QuickChoice { Destination = "archive" }, null).Settings.Quick);
    }

    [Fact]
    public void Length_limits_cut_stories_into_parts_at_full_resolution()
    {
        var story = Quick("instagram", "story");
        Assert.Equal((0.0, 60.0), (story.Quick!.SizeMb, story.Quick.MaxSeconds!.Value));
        Assert.NotEqual(RateControl.TargetSize, story.Encoder.RateControl);   // 4 GB is no target: quality decides
        Assert.Equal(QuickFitKind.Fits, QuickFit.Assess(story, Film(0.9), new JobEdit(), 128).Kind);
        var r = QuickFit.Assess(story, Film(3.5), new JobEdit(), 128);
        Assert.Equal((QuickFitKind.Split, 4, 1080), (r.Kind, r.Parts, r.Height));
        Assert.Contains("Reel", r.Message);   // a longer limit of the same app is offered
        var fb = QuickFit.Assess(Quick("facebook", "story", split: false), Film(5), new JobEdit(), 128);
        Assert.Equal(QuickFitKind.TooLong, fb.Kind);
        Assert.Equal(1080, Quick("facebook", "story").Resolution);
        Assert.Contains("Story (1 min, 4 GB)", QuickMode.LimitLabel(QuickMode.Find("instagram").Limits.Single(l => l.Id == "story")));
    }

    [Fact]
    public void Tiktok_and_x_limits_cut_long_videos_by_size_and_length()
    {
        // X free: 140 s and 512 MB — five minutes become three parts.
        var x = Quick("x", "free");
        Assert.Equal((512.0, 140.0), (x.Quick!.SizeMb, x.Quick.MaxSeconds!.Value));
        var r = QuickFit.Assess(x, Film(5), new JobEdit(), 128);
        Assert.Equal((QuickFitKind.Split, 3), (r.Kind, r.Parts));
        Assert.Contains("X Premium", r.Message);
        // TikTok from an Android phone: 72 MB in 10 minutes needs a lower resolution.
        var tt = QuickFit.Assess(Quick("tiktok", "android"), Film(9), new JobEdit(), 128);
        Assert.Contains(tt.Kind, new[] { QuickFitKind.LowerResolution, QuickFitKind.Split });
        Assert.Equal(QuickFitKind.Fits, QuickFit.Assess(Quick("tiktok", "web"), Film(25), new JobEdit(), 128).Kind);
        // LinkedIn from the app: 10 minutes; Snapchat Spotlight: 60 seconds (Story or Chat is offered).
        Assert.Equal((QuickFitKind.Split, 2), (QuickFit.Assess(Quick("linkedin", "app"), Film(12), new JobEdit(), 128).Kind, QuickFit.Assess(Quick("linkedin", "app"), Film(12), new JobEdit(), 128).Parts));
        var snap = QuickFit.Assess(Quick("snapchat", "spotlight"), Film(2.5), new JobEdit(), 128);
        Assert.Equal((QuickFitKind.Split, 3), (snap.Kind, snap.Parts));
        Assert.Contains("Story or Chat", snap.Message);
    }

    [Fact]
    public void Email_pinterest_and_twitch_limits()
    {
        // An email attachment grows by a third: Gmail's 25 MB leaves about 18 MB of video.
        var gmail = Quick("email", "gmail");
        Assert.Equal(18, gmail.Quick!.SizeMb);
        Assert.Equal(720, gmail.Resolution);
        Assert.Equal(QuickFitKind.Fits, QuickFit.Assess(gmail, Film(1), new JobEdit(), 128).Kind);
        Assert.NotEqual(QuickFitKind.Fits, QuickFit.Assess(gmail, Film(5), new JobEdit(), 128).Kind);
        // Pinterest from the web: 100 MB and 5 minutes; from the app 2 GB is offered.
        var pin = QuickFit.Assess(Quick("pinterest", "web"), Film(12), new JobEdit(), 128);
        Assert.Equal(QuickFitKind.Split, pin.Kind);
        Assert.Contains("Pin from the app", pin.Message);
        // Twitch: 10 GB is no target and there is no length limit: quality decides, nothing to check.
        var twitch = Quick("twitch", "upload");
        Assert.Null(twitch.Quick);
        Assert.Equal(QualityLevel.VeryHigh, twitch.Quality);
    }

    [Fact]
    public void The_queue_cuts_a_long_quick_job_into_parts_after_the_analysis()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fit-").FullName;
        try
        {
            using var q = new KnA.Core.Queue.QueueService(new SettingsStore(dir), restoreQueue: false);
            var settings = Quick("whatsapp", "video");
            var job = new KnA.Core.Queue.QueueJob { SourcePath = "/films/film.mkv", Settings = settings };
            typeof(KnA.Core.Queue.QueueJob).GetProperty("Media")!.SetValue(job, Film(60));
            var list = (List<KnA.Core.Queue.QueueJob>)typeof(KnA.Core.Queue.QueueService).GetField("_jobs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(q)!;
            list.Add(job);
            var expected = QuickFit.Assess(settings, Film(60), new JobEdit(), 0);   // the film has no audio
            q.ApplyQuickFit(job);
            var jobs = q.Jobs;
            Assert.Equal(expected.Parts, jobs.Count);
            Assert.All(jobs, j => Assert.Equal(expected.Height, j.Settings.Resolution));
            Assert.Equal(Enumerable.Range(1, expected.Parts).Select(i => $"part {i} of {expected.Parts}"), jobs.Select(j => j.Edit.PartLabel));
            Assert.Null(jobs[0].Edit.TrimStart);
            Assert.Equal(3600.0 / expected.Parts, jobs[0].Edit.TrimEnd!.Value, 3);
            Assert.Null(jobs[^1].Edit.TrimEnd);
            Assert.All(jobs, j => Assert.Equal(expected.Message, j.Message));
            // A part is never cut again.
            q.ApplyQuickFit(jobs[1]);
            Assert.Equal(expected.Parts, q.Jobs.Count);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
