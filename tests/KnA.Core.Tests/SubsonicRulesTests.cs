using System.Net;
using System.Web;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;
using Xunit;

namespace KnA.Core.Tests;

public class SubsonicRulesTests
{
    /// <summary>
    /// A library whose albums can be added while the test runs: getAlbumList2 (type=newest) answers the newest first,
    /// getAlbum each album's songs (as opensubsonic.github.io documents both).
    /// </summary>
    private sealed class Library : HttpMessageHandler
    {
        public readonly List<(string Id, string Name, string Genre, string Suffix, int Bits, int Rate)> Albums = [];
        public List<string> Calls { get; } = [];

        public void Add(string id, string name, string genre = "Jazz", string suffix = "flac", int bits = 24, int rate = 96000) =>
            Albums.Add((id, name, genre, suffix, bits, rate));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var q = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var method = request.RequestUri.AbsolutePath.Split('/').Last();
            Calls.Add(method + (q["id"] is { } id ? ":" + id : ""));
            await Task.Yield();
            return method switch
            {
                "getAlbumList2" => Ok($$""" "albumList2":{"album":[{{string.Join(",", Enumerable.Reverse(Albums)
                    .Skip(int.Parse(q["offset"] ?? "0")).Take(int.Parse(q["size"] ?? "10"))
                    .Select(a => $$"""{"id":"{{a.Id}}","name":"{{a.Name}}","artist":"Miles Davis","genre":"{{a.Genre}}","songCount":1,"created":"2026-12-19T10:00:00Z"}"""))}}]} """),
                "getAlbum" when Albums.FirstOrDefault(a => a.Id == q["id"]) is { Id: not null } a => Ok($$""" "album":{"id":"{{a.Id}}","name":"{{a.Name}}","artist":"Miles Davis","songCount":1,"song":[{"id":"s-{{a.Id}}","title":"One","album":"{{a.Name}}","albumId":"{{a.Id}}","artist":"Miles Davis","track":1,"size":10,"suffix":"{{a.Suffix}}","duration":60,"bitDepth":{{a.Bits}},"samplingRate":{{a.Rate}},"path":"Miles Davis/{{a.Name}}/01 One.{{a.Suffix}}"}]} """),
                "getPlaylist" => Ok(""" "playlist":{"id":"pl-1","name":"Car","entry":[{"id":"s-al-3","title":"One","albumId":"al-3"}]} """),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"subsonic-response\":{{\"status\":\"ok\",\"version\":\"1.16.1\",\"openSubsonic\":true,{body.Trim()}}}}}", System.Text.Encoding.UTF8, "application/json"),
        };
    }

    private static readonly SubsonicAccount Account = new() { Id = "acc", Name = "Home", Url = "192.168.1.20:4533", User = "anna", Secret = "sesame" };

    private static SubsonicAlbum Album(string? genre = "Jazz") => new("al", "Kind of Blue", "Miles Davis", null, 1959, 1, 60, null) { Genre = genre };
    private static SubsonicSong Song(string suffix = "flac", int bits = 24, int rate = 96000) =>
        new("s", "So What", "Kind of Blue", "al", "Miles Davis", 1, 1, 1959, 60, 10, suffix, null, 900, bits, rate, 2, null, null, false);

    [Fact]
    public void A_rule_matches_on_every_condition()
    {
        var any = new SubsonicRule();
        Assert.True(SubsonicRules.Matches(any, Album(), [Song()], null, out _));
        var hiRes = new SubsonicRule { Formats = [".FLAC"], MinBitDepth = 24, MinSampleRate = 88200 };
        Assert.True(SubsonicRules.Matches(hiRes, Album(), [Song()], null, out var why));
        Assert.Contains("24-bit", why);
        Assert.False(SubsonicRules.Matches(hiRes, Album(), [Song("mp3", 0, 44100)], null, out why));
        Assert.Contains("mp3", why);
        Assert.False(SubsonicRules.Matches(hiRes, Album(), [Song(bits: 16)], null, out _));
        Assert.False(SubsonicRules.Matches(hiRes, Album(), [Song(rate: 48000)], null, out _));
        Assert.False(SubsonicRules.Matches(new SubsonicRule { MinBitDepth = 24 }, Album(), [Song(bits: 0)], null, out why));   // a server without OpenSubsonic's fields
        Assert.Contains("unknown", why);
        Assert.True(SubsonicRules.Matches(new SubsonicRule { Genre = "jazz" }, Album("Cool Jazz"), [Song()], null, out _));
        Assert.False(SubsonicRules.Matches(new SubsonicRule { Genre = "rock" }, Album(), [Song()], null, out _));
        Assert.True(SubsonicRules.Matches(new SubsonicRule { Artist = "miles" }, Album(), [Song()], null, out _));
        Assert.False(SubsonicRules.Matches(new SubsonicRule { PlaylistId = "pl" }, Album(), [Song()], new HashSet<string> { "other" }, out _));
        Assert.True(SubsonicRules.Matches(new SubsonicRule { PlaylistId = "pl" }, Album(), [Song()], new HashSet<string> { "al" }, out _));
    }

    [Fact]
    public void A_rule_is_checked_before_it_is_saved_and_follows_its_library_to_the_shared_list()
    {
        Assert.NotNull(SubsonicRules.Problem(new SubsonicRule { AccountId = "nope" }, [Account], KnA.Core.Settings.QuickMode.MusicDestinations));
        Assert.NotNull(SubsonicRules.Problem(new SubsonicRule { AccountId = "acc", IntervalMinutes = 5 }, [Account], KnA.Core.Settings.QuickMode.MusicDestinations));
        Assert.NotNull(SubsonicRules.Problem(new SubsonicRule { AccountId = "acc", DestinationId = "nope" }, [Account], KnA.Core.Settings.QuickMode.MusicDestinations));
        Assert.NotNull(SubsonicRules.Problem(new SubsonicRule { AccountId = "acc", Delivery = SubsonicDelivery.WriteBack }, [Account], KnA.Core.Settings.QuickMode.MusicDestinations));   // no music folder
        Assert.Null(SubsonicRules.Problem(new SubsonicRule { AccountId = "acc" }, [Account], KnA.Core.Settings.QuickMode.MusicDestinations));

        var shared = Account with { Id = "shared" };
        var mine = Account with { Id = "mine" };
        var other = Account with { Id = "other", Url = "music.example.com" };
        var adopted = SubsonicRules.Adopt([], [shared], [mine, other], [new SubsonicRule { Id = "r1", AccountId = "mine" }, new SubsonicRule { Id = "r2", AccountId = "other" }]);
        Assert.Equal("shared", adopted.Single(r => r.Id == "r1").AccountId);   // the same library was already shared
        Assert.Equal("other", adopted.Single(r => r.Id == "r2").AccountId);
    }

    [Fact]
    public async Task Only_albums_added_after_the_rule_is_on_are_converted_once_each()
    {
        var dir = Directory.CreateTempSubdirectory("kna-rules-").FullName;
        try
        {
            var lib = new Library();
            lib.Add("al-1", "Kind of Blue");
            lib.Add("al-2", "Milestones");
            using var queue = new QueueService(new SettingsStore(Path.Combine(dir, "data")), restoreQueue: false);
            var store = new SubsonicRuleStore(queue.Store.DataDirectory);
            using var service = new SubsonicRuleService(queue, store, () => [], (_, _) => new SubsonicClient(new HttpClient(lib), Account.Url, Account.Auth, Account.User, "sesame"), start: false);
            var rule = new SubsonicRule { Id = "r", AccountId = "acc", Enabled = true, Formats = ["flac"] };
            var entry = new SubsonicRuleService.Entry(null, rule, Account, new MusicSettings { Format = MusicFormat.Opus }, KnA.Core.Settings.QuickMode.MusicDestinations);

            // a dry run before the first run: the albums there are left alone, nothing is saved
            var dry = await service.RunAsync(entry, dryRun: true, CancellationToken.None);
            Assert.Empty(dry.Matches);
            Assert.Equal(2, dry.Existing);
            Assert.Null(store.Peek("r"));

            var first = await service.RunAsync(entry, dryRun: false, CancellationToken.None);
            Assert.Empty(first.Matches);
            Assert.Equal(["al-1", "al-2"], store.Peek("r")!.Baseline!.Order());
            Assert.Empty(queue.Jobs);

            lib.Add("al-3", "Sketches of Spain");
            lib.Add("al-4", "Live (mp3)", suffix: "mp3", bits: 0, rate: 44100);
            var second = await service.RunAsync(entry, dryRun: false, CancellationToken.None);
            var match = Assert.Single(second.Matches);
            Assert.Equal("al-3", match.Album.Id);
            var job = Assert.Single(queue.Jobs);
            Assert.Equal("acc", job.Music!.Subsonic!.AccountId);
            Assert.Equal(MusicFormat.Opus, job.Music.Settings.Format);

            // read again after a restart: nothing twice, and the mp3 album is not read again while the rule stays the same
            lib.Calls.Clear();
            var restarted = new SubsonicRuleStore(queue.Store.DataDirectory);
            using var again = new SubsonicRuleService(queue, restarted, () => [], (_, _) => new SubsonicClient(new HttpClient(lib), Account.Url, Account.Auth, Account.User, "sesame"), start: false);
            Assert.Empty((await again.RunAsync(entry, dryRun: false, CancellationToken.None)).Matches);
            Assert.Single(queue.Jobs);
            Assert.DoesNotContain(lib.Calls, c => c.StartsWith("getAlbum:"));
            Assert.Contains(restarted.Peek("r")!.Log, l => l.Contains("Sketches of Spain"));

            // other conditions: the mp3 album is looked at again
            var anyFormat = entry with { Rule = rule with { Formats = [] } };
            Assert.Equal("al-4", Assert.Single((await again.RunAsync(anyFormat, dryRun: true, CancellationToken.None)).Matches).Album.Id);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_rule_can_include_the_albums_already_there_and_says_why_it_failed()
    {
        var dir = Directory.CreateTempSubdirectory("kna-rules-").FullName;
        try
        {
            var lib = new Library();
            lib.Add("al-1", "Kind of Blue");
            lib.Add("al-3", "Sketches of Spain");
            using var queue = new QueueService(new SettingsStore(Path.Combine(dir, "data")), restoreQueue: false);
            var store = new SubsonicRuleStore(queue.Store.DataDirectory);
            using var service = new SubsonicRuleService(queue, store, () => [], (_, a) => a.Secret is null ? null : new SubsonicClient(new HttpClient(lib), a.Url, a.Auth, a.User, a.Secret), start: false);
            var rule = new SubsonicRule { Id = "r", AccountId = "acc", IncludeExisting = true, PlaylistId = "pl-1" };
            var run = await service.RunAsync(new(null, rule, Account, new MusicSettings(), KnA.Core.Settings.QuickMode.MusicDestinations), dryRun: false, CancellationToken.None);
            Assert.Equal("al-3", Assert.Single(run.Matches).Album.Id);   // only the album with a song in the playlist

            var failed = await service.RunAsync(new(null, rule with { Id = "r2" }, Account with { Secret = null }, new MusicSettings(), KnA.Core.Settings.QuickMode.MusicDestinations), dryRun: false, CancellationToken.None);
            Assert.Empty(failed.Matches);
            Assert.True(store.Peek("r2")!.LastFailed);
            Assert.StartsWith("✕", store.Peek("r2")!.Log[0][17..]);
            var gone = await service.RunAsync(new(null, rule with { Id = "r3" }, null, new MusicSettings(), KnA.Core.Settings.QuickMode.MusicDestinations), dryRun: false, CancellationToken.None);
            Assert.Contains("no longer", gone.Message);
        }
        finally { Directory.Delete(dir, true); }
    }
}
