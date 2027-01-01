using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>The quality profiles fitted to the machine: which card, which steps, what is said about the time.</summary>
public class MachineProfilesTests
{
    private static FfmpegCapabilities Caps(params (EncoderBackend Backend, bool Ten)[] cards) => new("x",
        [.. cards.Append((Backend: EncoderBackend.Software, Ten: true)).Select(c => new EncoderCapability(VideoCodec.HEVC, c.Backend, "hevc", true, true, c.Ten, null))], false, DateTimeOffset.UnixEpoch);

    private static ProfileSpeed[] Speeds(EncoderBackend b, double fast, double balanced, double best) => [new(b, "fast", fast), new(b, "balanced", balanced), new(b, "best", best)];

    [Fact]
    public void Without_a_test_they_work_and_say_that_nothing_was_timed()
    {
        var none = MachineProfiles.Build(null, []);
        Assert.Equal(["fast", "balanced", "best"], none.Select(p => p.Machine));
        Assert.All(none, p => { Assert.True(p.BuiltIn); Assert.Equal(EncoderBackend.Software, p.Settings.Backend); Assert.True(p.Settings.TenBit); });
        var card = MachineProfiles.Build(Caps((EncoderBackend.Qsv, true)), []);
        Assert.All(card, p => { Assert.Equal(EncoderBackend.Qsv, p.Settings.Backend); Assert.Contains("Not timed on this computer yet", p.Description); });
        Assert.All([.. none, .. card], p => { Assert.False(p.Card!.Timed); Assert.Equal("time not measured", p.Card.Time); });
    }

    [Fact]
    public void The_measured_speed_chooses_the_card_not_the_order_of_the_makers()
    {
        var caps = Caps((EncoderBackend.Qsv, true), (EncoderBackend.Amf, true));
        var p = MachineProfiles.Build(caps, [.. Speeds(EncoderBackend.Qsv, 150, 120, 80), .. Speeds(EncoderBackend.Amf, 400, 300, 200)]);
        Assert.All(p, x => Assert.Equal(EncoderBackend.Amf, x.Settings.Backend));
        // A card that is gone is not chosen, however fast it was.
        Assert.All(MachineProfiles.Build(Caps((EncoderBackend.Qsv, true)), Speeds(EncoderBackend.Amf, 400, 300, 200)), x => Assert.Equal(EncoderBackend.Qsv, x.Settings.Backend));
    }

    /// <summary>The slowest steps of two makers are not the same work: a few frames more there do not choose the card.</summary>
    [Theory]
    [InlineData(EncoderBackend.Nvenc, EncoderBackend.Amf)]
    [InlineData(EncoderBackend.Amf, EncoderBackend.Qsv)]
    [InlineData(EncoderBackend.Qsv, EncoderBackend.Nvenc)]
    public void Best_quality_stays_on_the_card_that_is_faster_at_equal_steps(EncoderBackend strong, EncoderBackend weak)
    {
        var p = MachineProfiles.Build(Caps((strong, true), (weak, true)), [.. Speeds(weak, 200, 195, 177), .. Speeds(strong, 1000, 480, 157)]);
        Assert.All(p, x => Assert.Equal(strong, x.Settings.Backend));
        Assert.Contains(CheckVerdict.About(157), p[2].Description);
        // Its slowest steps did not go through: the other card's did.
        Assert.Equal(weak, MachineProfiles.Pick("best", Caps((strong, true), (weak, true)), [.. Speeds(weak, 200, 195, 177), new(strong, "balanced", 480)]).Backend);
    }

    /// <summary>"Best quality" moves to a slower card only for a picture that is surely better at the same file size.</summary>
    [Theory]
    [InlineData(3, 177, EncoderBackend.Amf)]
    [InlineData(0.5, 177, EncoderBackend.Nvenc)]
    [InlineData(-3, 177, EncoderBackend.Nvenc)]
    [InlineData(3, 2, EncoderBackend.Nvenc)]   // a film in a day
    public void The_picture_at_the_same_size_chooses_the_card_for_best_quality(double better, double fps, EncoderBackend expected)
    {
        var caps = Caps((EncoderBackend.Nvenc, true), (EncoderBackend.Amf, true));
        ProfileSpeed[] speeds = [.. Speeds(EncoderBackend.Nvenc, 1000, 480, 157), .. Speeds(EncoderBackend.Amf, fps, fps, fps)];
        var p = MachineProfiles.Build(caps, speeds, [EncoderQualityTests.Line(EncoderBackend.Nvenc, 0), EncoderQualityTests.Line(EncoderBackend.Amf, better)]);
        Assert.Equal([EncoderBackend.Nvenc, EncoderBackend.Nvenc, expected], p.Select(x => x.Settings.Backend));
        Assert.Contains("An estimate, from a short clip", p[2].Card!.Note);
        Assert.Equal(better is 0.5, p[2].Description!.Contains("no clear difference"));
        Assert.Equal(better is -3 || expected == EncoderBackend.Amf, p[2].Description!.Contains("came out better than"));
        Assert.Null(p[0].Card!.Note);
    }

    /// <summary>A film would take many times longer: the processor is offered in words, never chosen by surprise.</summary>
    [Fact]
    public void The_processor_never_takes_a_cards_place_by_itself()
    {
        var caps = Caps((EncoderBackend.Nvenc, true));
        ProfileSpeed[] speeds = [.. Speeds(EncoderBackend.Nvenc, 1000, 480, 157), .. Speeds(EncoderBackend.Software, 90, 60, 40)];
        var best = MachineProfiles.Build(caps, speeds, [EncoderQualityTests.Line(EncoderBackend.Nvenc, 0), EncoderQualityTests.Line(EncoderBackend.Software, 6) with { Fps = 24 }])[2];
        Assert.Equal(EncoderBackend.Nvenc, best.Settings.Backend);
        Assert.Contains("about 50 % smaller", best.Card!.Note);
        Assert.Contains(CheckVerdict.About(24), best.Card.Note);
        // No better than the card: nothing to offer.
        Assert.Null(MachineProfiles.Build(caps, speeds, [EncoderQualityTests.Line(EncoderBackend.Nvenc, 0), EncoderQualityTests.Line(EncoderBackend.Software, 0.3)])[2].Card!.Note);
    }

    [Fact]
    public void A_card_with_8_bit_only_is_not_best_quality()
    {
        var caps = Caps((EncoderBackend.Amf, false));
        Assert.Equal((EncoderBackend.Amf, false), MachineProfiles.Pick("fast", caps, []));
        Assert.Equal((EncoderBackend.Software, true), MachineProfiles.Pick("best", caps, []));
        // Next to one that makes 10 bit, it is not chosen even when it is faster.
        Assert.Equal((EncoderBackend.Nvenc, true), MachineProfiles.Pick("fast", Caps((EncoderBackend.Nvenc, true), (EncoderBackend.Amf, false)), [new(EncoderBackend.Amf, "fast", 900)]));
    }

    [Fact]
    public void Steps_that_are_not_worth_it_give_way_to_balanced()
    {
        Assert.Equal("balanced", MachineProfiles.Steps("fast", EncoderBackend.Amf, Speeds(EncoderBackend.Amf, 127, 126, 116)));
        Assert.Equal("fast", MachineProfiles.Steps("fast", EncoderBackend.Nvenc, Speeds(EncoderBackend.Nvenc, 220, 164, 97)));
        Assert.Equal("best", MachineProfiles.Steps("best", EncoderBackend.Nvenc, Speeds(EncoderBackend.Nvenc, 220, 164, 97)));
        Assert.Equal("balanced", MachineProfiles.Steps("best", EncoderBackend.Software, Speeds(EncoderBackend.Software, 20, 9, 1.5)));
        var slow = MachineProfiles.Build(Caps(), Speeds(EncoderBackend.Software, 20, 9, 1.5))[2];
        Assert.Equal("medium", slow.Settings.Encoder.Speed);
        Assert.Equal(QualityLevel.VeryHigh, slow.Settings.Quality);
        Assert.Contains("more than twelve hours", slow.Description);
        Assert.Contains(CheckVerdict.About(9), slow.Description);
        Assert.Equal(("Best quality", true), (slow.Card!.Title, slow.Card.Timed));
        Assert.Contains(CheckVerdict.About(9), slow.Card.Time);
        Assert.Contains("more than twelve hours", slow.Card.Note);
    }

    [Fact]
    public void A_new_test_replaces_only_what_it_timed_and_another_machine_starts_again()
    {
        var old = new MachineSpeeds("card + cpu", [.. Speeds(EncoderBackend.Nvenc, 3, 2, 1), .. Speeds(EncoderBackend.Amf, 3, 2, 1)]);
        var again = MachineProfiles.Merge(old, [.. Speeds(EncoderBackend.Amf, 30, 20, 10)], "card + cpu")!;
        Assert.Equal(6, again.Speeds.Count);
        Assert.Equal(30, again.Speeds.Single(s => s is { Backend: EncoderBackend.Amf, Profile: "fast" }).Fps);
        Assert.Equal(3, MachineProfiles.Merge(old, [.. Speeds(EncoderBackend.Amf, 30, 20, 10)], "other card + cpu")!.Speeds.Count);
        Assert.Same(old, MachineProfiles.Merge(old, [], "other"));
        // The pictures follow the same rule.
        var seen = old with { Quality = [EncoderQualityTests.Line(EncoderBackend.Nvenc, 0), EncoderQualityTests.Line(EncoderBackend.Amf, 0)] };
        ProfileQuality[] fresh = [EncoderQualityTests.Line(EncoderBackend.Amf, 5)];
        Assert.Equal(2, MachineProfiles.Merge(seen, [.. Speeds(EncoderBackend.Amf, 30, 20, 10)], "card + cpu", [.. fresh])!.Quality.Count);
        Assert.Same(fresh[0], Assert.Single(MachineProfiles.Merge(seen, [.. Speeds(EncoderBackend.Amf, 30, 20, 10)], "other card", [.. fresh])!.Quality));
    }

    [Fact]
    public void A_driver_update_keeps_the_speeds_another_card_does_not()
    {
        string P(string gpu) => MachineFingerprint.Parts([gpu, "/usr/lib/x/iHD_drv_video.so|1|2"], "Cpu");
        Assert.Equal(P(@"Sample Card|1.0|PCI\VEN_10DE&DEV_1"), P(@"Sample Card|2.0|PCI\VEN_10DE&DEV_1"));
        Assert.NotEqual(P(@"Sample Card|1.0|PCI\VEN_10DE&DEV_1"), P(@"Other Card|1.0|PCI\VEN_10DE&DEV_2"));
        Assert.Equal(P("0x1002:0x1:amdgpu:6.1"), P("0x1002:0x1:amdgpu:6.2"));
    }

    [Fact]
    public void The_speeds_are_kept_with_the_settings_and_nothing_else_changes()
    {
        var store = new SettingsStore(Directory.CreateTempSubdirectory("kna-profiles-").FullName);
        using var q = new QueueService(store, restoreQueue: false);
        var defaults = q.Settings.Defaults;
        Assert.False(q.KeepProfileSpeeds([new CheckResult("a", "b", CheckState.Ok, "", 1) { Backend = EncoderBackend.Software, Fps = 50 }]));
        Assert.True(q.KeepProfileSpeeds([new CheckResult("a", "b", CheckState.Ok, "", 1) { Backend = EncoderBackend.Software, Fps = 50, Profile = "fast", Quality = EncoderQualityTests.Line(EncoderBackend.Software, 0) },
            new CheckResult("a", "c", CheckState.Failed, "", 1) { Backend = EncoderBackend.Software, Fps = 9, Profile = "best" }]));
        var saved = store.Load();
        Assert.Equal(new ProfileSpeed(EncoderBackend.Software, "fast", 50), Assert.Single(saved.ProfileSpeeds!.Speeds));
        Assert.Equal(EncoderQualityTests.Line(EncoderBackend.Software, 0).Points, Assert.Single(saved.ProfileSpeeds.Quality).Points);
        Assert.Equal(defaults, saved.Defaults);
        MachineProfiles.Measured = null;
    }

    [Fact]
    public void A_copy_saved_by_a_person_is_no_card()
    {
        var store = new PresetStore(Directory.CreateTempSubdirectory("kna-card-copy-").FullName);
        var saved = store.Save(MachineProfiles.Build(null, [])[0] with { Name = "Mine" });
        Assert.Null(saved.Card);
        Assert.Null(store.Get("Mine")!.Card);
    }

    [Fact]
    public void The_anime_rule_keeps_its_preset() => Assert.Equal(QualityLevel.High, PresetStore.AnimeArchive.Settings.Quality);
}
