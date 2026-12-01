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
        Assert.Equal(["whatsapp", "telegram", "discord", "youtube", "tv", "archive"], c.Destinations.Select(d => d.Id));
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
