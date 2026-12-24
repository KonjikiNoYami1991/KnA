using KnA.Core.Accounts;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

public sealed class MusicPresetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-mpreset-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly MusicSettings Mine = new()
    {
        Format = MusicFormat.Opus, Kbps = 128, AutoTag = true, Foobar2000Dsp = "playback", NameTemplate = "{artist} - {title}",
        OutputFolder = "/music/out", Overwrite = true, Parallel = 3,
    };

    [Fact]
    public void A_preset_holds_every_setting_but_where_the_files_go()
    {
        var (list, saved) = MusicPresets.Save([], "  Gym\tplayer ", Mine);
        Assert.Equal("Gym player", saved.Name);
        Assert.Null(saved.Settings.OutputFolder);
        var all = MusicPresets.Destinations(list);
        Assert.Equal([.. QuickMode.MusicDestinations.Select(d => d.Id), saved.Id], all.Select(d => d.Id));

        var elsewhere = new MusicSettings { OutputFolder = "/usb", Parallel = 1 };
        var applied = all[^1].Apply(elsewhere);
        Assert.Equal(Mine with { OutputFolder = "/usb", Overwrite = false, Parallel = 1 }, applied);
        Assert.Equal(saved.Id, MusicPresets.Match(all, applied)?.Id);
        Assert.Null(MusicPresets.Match(all, applied with { AutoTag = false }));

        // saved again under the same name: the same preset, changed
        var (again, changed) = MusicPresets.Save(list, "GYM PLAYER", Mine with { Kbps = 96 });
        Assert.Equal((saved.Id, 96), (Assert.Single(again).Id, changed.Settings.Kbps));
        Assert.Throws<ArgumentException>(() => MusicPresets.Save(list, " ", Mine));
        Assert.Throws<ArgumentException>(() => MusicPresets.Save(list, new string('x', 81), Mine));
    }

    [Fact]
    public void A_name_is_shown_as_written_and_a_copy_of_a_destination_is_recognised_as_the_preset()
    {
        var archive = QuickMode.MusicDestinations.Single(d => d.Id == "archive");
        var (list, saved) = MusicPresets.Save([], "Archive", archive.Apply(new()));
        var all = MusicPresets.Destinations([], list);
        Assert.Equal(saved.Id, MusicPresets.Match(all, archive.Apply(new()))?.Id);
        Assert.True(all[^1].Shared);
        Assert.Equal("Archive", MusicPresets.Destinations(list)[^1].DisplayName);
    }

    [Fact]
    public void Presets_survive_a_restart_and_a_reset_and_join_the_shared_ones()
    {
        var store = new SettingsStore(_dir);
        var (list, saved) = MusicPresets.Save([], "Gym", Mine);
        using (var queue = new QueueService(store, restoreQueue: false)) { queue.Settings.MusicPresets = list; queue.SaveSettings(); }
        using (var queue = new QueueService(new SettingsStore(_dir), restoreQueue: false)) Assert.Equal(saved, Assert.Single(queue.Settings.MusicPresets));

        var user = Guid.NewGuid();
        var data = new UserDataStore(_dir, new PresetStore(_dir));
        var (own, ownSaved) = MusicPresets.Save([], "gym", Mine with { Kbps = 64 });
        data.SaveSettings(user, new UserSettings { MusicPresets = own });
        data.ResetSettings(user);
        var taken = data.TakeMusicPresets(user);
        Assert.Null(data.SettingsOf(user).MusicPresets);
        var adopted = MusicPresets.Adopt(list, taken);
        Assert.Equal([("Gym", saved.Id), ("gym (2)", ownSaved.Id)], adopted.Select(p => (p.Name, p.Id)));
        Assert.Equal(2, MusicPresets.Adopt(adopted, taken).Count);   // not twice
    }

    [Fact]
    public async Task A_rule_converts_with_its_preset_and_never_with_something_else()
    {
        var (list, saved) = MusicPresets.Save([], "Gym", Mine);
        var rule = new SubsonicRule { Id = "r", Name = "New jazz", AccountId = "acc", DestinationId = saved.Id };
        Assert.Equal(128, rule.SettingsFrom(new(), MusicPresets.Destinations(list)).Kbps);
        Assert.Contains("New jazz", MusicPresets.InUse(saved.Id, [rule]));
        Assert.Null(MusicPresets.InUse("other", [rule]));
        Assert.Contains("Albums", MusicPresets.InUse("x", [], [new KnA.Core.Arr.ArrInstance { Url = "nas", Rules = [new KnA.Core.Arr.ArrRule { Name = "Albums", Target = "music:x" }] }]));

        var account = new SubsonicAccount { Id = "acc", Url = "http://127.0.0.1:9", User = "me" };
        Assert.NotNull(SubsonicRules.Problem(rule, [account], QuickMode.MusicDestinations));
        Assert.Null(SubsonicRules.Problem(rule, [account], MusicPresets.Destinations(list)));

        using var queue = new QueueService(new SettingsStore(_dir), restoreQueue: false);
        using var service = new SubsonicRuleService(queue, new SubsonicRuleStore(_dir), () => [], (_, _) => throw new InvalidOperationException("asked the library"), start: false);
        var run = await service.RunAsync(new(null, rule, account, new(), QuickMode.MusicDestinations), dryRun: true, CancellationToken.None);
        Assert.Contains("no longer in KnA", run.Message);
    }
}
