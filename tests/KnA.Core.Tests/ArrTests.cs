using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KnA.Core.Arr;
using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Point 8: rules, folders, and the whole way of an import with a stand-in *arr that answers as the real ones did in CI.</summary>
public sealed class ArrTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-arr-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // ---------------------------------------------------------------- rules

    private static ArrItem Film(string codec = "h264", long size = 12_000_000_000, params string[] tags) => new()
    {
        Kind = ArrKind.Radarr, Title = "Film", Year = 1999, Tags = tags, Files = [new(1, "/data/Film/Film.mkv", size)],
        Quality = "Bluray-1080p", VideoCodec = codec, Width = 1920, Height = 800, Minutes = 100,
    };

    [Fact]
    public void The_first_rule_that_matches_decides_and_nothing_happens_without_one()
    {
        var proposed = ArrRules.Propose(ArrKind.Radarr, [Film()]).Select(p => p.Rule).ToList();
        Assert.All(proposed, r => Assert.False(r.Enabled));
        Assert.Null(ArrRules.Decide(proposed, Film()));

        var on = proposed.Select(r => r with { Enabled = true }).ToList();
        Assert.Equal(ArrAction.Convert, ArrRules.Decide(on, Film())!.Value.Rule.Action);
        Assert.Equal(ArrAction.Leave, ArrRules.Decide(on, Film(tags: "kna-skip"))!.Value.Rule.Action);
        Assert.Equal(ArrAction.Leave, ArrRules.Decide(on, Film() with { DolbyVision = true })!.Value.Rule.Action);
        Assert.Null(ArrRules.Decide(on, Film("hevc")));
        Assert.Null(ArrRules.Decide(on, Film(size: 2_000_000_000)));

        var anime = ArrRules.Propose(ArrKind.Sonarr, []).Select(p => p.Rule with { Enabled = true });
        Assert.Equal(ArrRules.AnimeTarget, ArrRules.Decide(anime, Film(size: 400_000_000) with { Kind = ArrKind.Sonarr, SeriesType = "anime" })!.Value.Rule.Target);
    }

    [Fact]
    public void Every_condition_must_hold()
    {
        bool M(ArrRule r) => ArrRules.Matches(r, Film() with { CustomFormats = ["Remux"], FormatScore = 50, Channels = 5.1, OriginalLanguage = "Japanese" }, out _);
        Assert.True(M(new()));
        Assert.True(M(new() { MinHeight = 1080, MaxHeight = 1080, Qualities = ["bluray"], MinFormatScore = 10, CustomFormats = ["remux"], MinChannels = 5.1, VideoCodecs = ["AVC"] }));
        Assert.False(M(new() { MinHeight = 2160 }));
        Assert.False(M(new() { MinYear = 2000 }));
        Assert.False(M(new() { OriginalLanguages = ["English"] }));
        Assert.False(M(new() { MinMbps = 30 }));
        Assert.False(M(new() { When = ArrWhen.Upgrade }));
        Assert.False(M(new() { VideoCodecs = ["h264"], Tags = ["convert"] }));
    }

    // ---------------------------------------------------------------- folders

    [Fact]
    public void The_file_is_found_under_another_name_and_the_folder_is_learnt()
    {
        var film = Path.Combine(_dir, "share", "Movies", "Film (1999)");
        Directory.CreateDirectory(film);
        File.WriteAllText(Path.Combine(film, "Film.mkv"), "12345");
        var root = Path.Combine(_dir, "share");
        var (local, learnt) = ArrPaths.Find("/data/media/Movies/Film (1999)/Film.mkv", 5, [], [root], _ => true);
        Assert.Equal(Path.Combine(film, "Film.mkv"), local);
        Assert.Equal(new ArrPath("/data/media", root), learnt);
        Assert.Equal(local, ArrPaths.Find("/data/media/Movies/Film (1999)/Film.mkv", 5, [learnt!], [], _ => true).Local);
        Assert.Equal("/data/media/Movies/Film (1999)/Film.mkv", ArrPaths.ToRemote(local!, learnt!));
        Assert.Null(ArrPaths.Find("/data/media/Movies/Film (1999)/Film.mkv", 6, [], [root], _ => true).Local);          // another size: another file
        Assert.Null(ArrPaths.Find("/data/media/Movies/Film (1999)/Film.mkv", 5, [], [root], _ => false).Local);         // outside KnA's folders
        Assert.Null(ArrPaths.Find("/data/media/../../etc/Film (1999)/Film.mkv", 5, [learnt!], [root], _ => true).Local);
        Assert.Equal(local, ArrPaths.Find(@"D:\Movies\Film (1999)\Film.mkv", 5, [new(@"d:\movies", Path.Combine(root, "Movies"))], [], _ => true).Local);
    }

    // ---------------------------------------------------------------- a stand-in Radarr

    private sealed class FakeRadarr(string root) : HttpMessageHandler
    {
        public readonly Dictionary<string, (int Id, long Size, string Quality)> Known = [];
        public readonly List<JsonObject> History = [];
        public bool Offline, Monitored = true;
        private int _ids = 1;
        public const string Folder = "/data/Film (1999)";
        private string Local(string remote) => Path.Combine(root, remote["/data/".Length..]);

        public void Import(string name, bool upgrade = false)
        {
            var path = Folder + "/" + name;
            if (upgrade) { Known.Clear(); Add("movieFileDeleted", "", "Upgrade"); }
            Known[path] = (_ids++, new FileInfo(Local(path)).Length, "Bluray-1080p");
            Add("downloadFolderImported", path, "");
        }

        private void Add(string type, string path, string reason) => History.Add(new()
        {
            ["movieId"] = 7, ["eventType"] = type, ["date"] = DateTimeOffset.UtcNow.AddSeconds(History.Count).ToString("O"),
            ["data"] = new JsonObject { ["importedPath"] = path, ["reason"] = reason },
        });

        private JsonObject File(string path) => new()
        {
            ["id"] = Known[path].Id, ["movieId"] = 7, ["path"] = path, ["size"] = Known[path].Size, ["releaseGroup"] = Known[path].Quality == "Unknown" ? null : "GRP",
            ["quality"] = new JsonObject { ["quality"] = new JsonObject { ["name"] = Known[path].Quality } },
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("refused");
            if (req.Headers.GetValues("X-Api-Key").Single() != "secret") return new(HttpStatusCode.Unauthorized);
            var path = req.RequestUri!.AbsolutePath["/api/v3/".Length..];
            var body = req.Content is null ? null : JsonNode.Parse(await req.Content.ReadAsStringAsync(ct));
            JsonNode answer;
            if (path == "system/status") answer = new JsonObject { ["appName"] = "Radarr", ["version"] = "7.1.2" };
            else if (path == "tag") answer = new JsonArray();
            else if (path == "movie/editor") { Monitored = (bool)body!["monitored"]!; answer = new JsonObject(); }
            else if (path is "movie" or "movie/7")
            {
                var m = new JsonObject { ["id"] = 7, ["title"] = "Film", ["year"] = 1999, ["path"] = Folder, ["monitored"] = Monitored };
                if (Known.Count > 0) m["movieFile"] = File(Known.Keys.First());
                answer = path == "movie" ? new JsonArray(m) : m;
            }
            else if (path == "moviefile") answer = new JsonArray([.. Known.Keys.Select(k => (JsonNode)File(k))]);
            else if (path.StartsWith("moviefile/", StringComparison.Ordinal))
            {
                var p = (string)body!["path"]!;
                Known[p] = Known[p] with { Quality = (string)body["quality"]!["quality"]!["name"]! };
                answer = new JsonObject();
            }
            else if (path == "history/since") answer = new JsonArray([.. History.Select(h => h.DeepClone())]);
            else if (path == "history") answer = new JsonObject { ["records"] = new JsonArray([.. History.TakeLast(1).Select(h => h.DeepClone())]) };
            else if (path == "command")
            {
                Assert.Equal("RescanMovie", (string?)body!["name"]);
                foreach (var gone in Known.Keys.Where(k => !System.IO.File.Exists(Local(k))).ToList()) { Known.Remove(gone); Monitored = false; }
                foreach (var f in Directory.EnumerateFiles(Local(Folder)).Select(f => Folder + "/" + Path.GetFileName(f)).Where(f => !Known.ContainsKey(f)))
                    Known[f] = (_ids++, new FileInfo(Local(f)).Length, "Unknown");
                answer = new JsonObject { ["id"] = 1 };
            }
            else if (path == "command/1") answer = new JsonObject { ["id"] = 1, ["status"] = "completed" };
            else return new(HttpStatusCode.NotFound);
            return new(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly QueueService Queue;
        public ArrService Service;
        public ArrInstance Instance;
        private readonly ArrEnvironment _env;
        public Rig(string dir, ArrInstance instance, HttpMessageHandler server, FfmpegTools tools)
        {
            Queue = new QueueService(new SettingsStore(Path.Combine(dir, "data")));
            Queue.Settings.FfmpegPath = tools.Ffmpeg;
            Queue.RefreshTools();
            Instance = instance;
            var media = Path.Combine(dir, "media");
            _env = new(new HttpClient(server), () => [Instance], i => i.ApiKey, () => [media], p => p.StartsWith(media, StringComparison.Ordinal), p => p.StartsWith(media, StringComparison.Ordinal));
            Service = new ArrService(Queue, _env, start: false);
        }
        public void Restart() { Service.Dispose(); Service = new ArrService(Queue, _env, start: false); Service.Recover(); }
        public ArrInstanceState State => Service.Store.Read(d => d.Instances[Instance.Id]);
        public List<ArrPending> Pending => Service.Store.Read(d => d.Pending.ToList());
        /// <summary>One look at the *arr now, whatever the time of the last one.</summary>
        public async Task Look() { Service.Store.Of(Instance.Id, s => s.LastCheck = null); await Service.TurnAsync(default); }
        public async Task Converted()
        {
            for (var n = 0; n < 1200 && Queue.Jobs.Any(j => j.Status is JobStatus.Ready or JobStatus.Running); n++) await Task.Delay(50);
        }
        public string LogText => string.Join("\n", State.Log);
        public void Dispose() { Service.Dispose(); Queue.StopAsync().Wait(5000); Queue.Dispose(); }
    }

    private async Task<(FfmpegTools? Tools, string Folder)> FilmFolder(string name)
    {
        var tools = FfmpegLocator.Locate(null, _dir);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "media", "Film (1999)")).FullName;
        if (tools is not null) await Make(tools, Path.Combine(folder, name));
        return (tools, folder);
    }

    private static async Task Make(FfmpegTools tools, string file, int crf = 4)
    {
        var r = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=2,noise=alls=20:allf=t", "-f", "lavfi", "-i", "sine=duration=2",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", crf.ToString(), "-c:a", "aac", file]);
        Assert.Equal(0, r.ExitCode);
    }

    private static readonly JobSettings Small = new() { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Quality = QualityLevel.Draft, Container = "mp4", Backend = EncoderBackend.Software };

    private static ArrInstance Radarr(ArrFiles files = ArrFiles.Replace, bool on = true) => new()
    {
        Id = "r", Kind = ArrKind.Radarr, Url = "http://radarr.local:7878", ApiKey = "secret",
        Rules = [new() { Name = "Small", Enabled = on, VideoCodecs = ["h264"], Files = files }],
    };

    [Fact]
    public async Task An_import_is_converted_replaced_and_known_to_the_arr()
    {
        var (tools, folder) = await FilmFolder("Film.mkv");
        if (tools is null) return;
        var server = new FakeRadarr(Path.Combine(_dir, "media"));
        using var rig = new Rig(_dir, Radarr(), server, tools);
        rig.Queue.Settings.Defaults = Small;
        server.Import("Film.mkv");
        await rig.Look();                                   // what was there before is not touched
        Assert.Empty(rig.Queue.Jobs);

        await Make(tools, Path.Combine(folder, "Film Better.mkv"));
        File.Delete(Path.Combine(folder, "Film.mkv"));
        server.Import("Film Better.mkv", upgrade: true);
        await rig.Look();
        Assert.True(Assert.Single(rig.Pending).Item.Upgrade);
        Assert.Contains(rig.State.Learnt, p => p.Remote == "/data");
        await rig.Converted();
        server.Offline = true;                              // the *arr goes away: nothing is lost
        await rig.Service.TurnAsync(default);
        Assert.Single(rig.Pending);
        server.Offline = false;
        rig.Pending[0].Next = default;
        await rig.Look();
        Assert.True(rig.Pending.Count == 0, rig.LogText);

        Assert.Equal([Path.Combine(folder, "Film Better.mp4")], Directory.EnumerateFileSystemEntries(folder));
        var known = Assert.Single(server.Known);
        Assert.Equal((FakeRadarr.Folder + "/Film Better.mp4", "Bluray-1080p"), (known.Key, known.Value.Quality));   // the quality it was imported with
        Assert.True(server.Monitored);                      // although the *arr stops monitoring what it finds gone

        await rig.Look();                                   // its own file is never taken again
        Assert.Equal(0, await rig.Service.ApplyAsync(rig.Instance, 10));
        Assert.Single(rig.Queue.Jobs);
        Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(_dir, "data", "arr-state.json")));
    }

    [Fact]
    public async Task A_result_that_is_not_smaller_is_dropped_and_a_killed_swap_is_undone()
    {
        var tools = FfmpegLocator.Locate(null, _dir);
        if (tools is null) return;
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "media", "Film (1999)")).FullName;
        var file = Path.Combine(folder, "Film.mkv");
        await Make(tools, file, crf: 50);
        var before = File.ReadAllBytes(file);
        var server = new FakeRadarr(Path.Combine(_dir, "media"));
        using var rig = new Rig(_dir, Radarr(), server, tools);
        rig.Queue.Settings.Defaults = Small with { Quality = QualityLevel.VeryHigh };
        server.Import("Film.mkv");
        Assert.Equal(1, await rig.Service.ApplyAsync(rig.Instance, 10));
        var p = Assert.Single(rig.Pending);

        // as if KnA had been killed between the two renames
        File.Move(file, Path.Combine(p.Work!, "original-0.mkv"));
        p.Stage = ArrStage.Swapping;
        p.Sources = [p.Sources[0] with { Output = Path.Combine(p.Work!, "x.mp4"), Placed = Path.Combine(folder, "Film.mp4") }];
        File.WriteAllText(p.Sources[0].Placed!, "converted");
        rig.Service.Store.Change(_ => { });
        rig.Restart();
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(Path.Combine(folder, "Film.mp4")));
        File.Delete(Path.Combine(p.Work!, "x.mp4"));

        await rig.Converted();
        await rig.Service.TurnAsync(default);
        Assert.Empty(rig.Pending);
        Assert.Equal([file], Directory.EnumerateFileSystemEntries(folder));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Nothing_is_done_without_a_rule_on_and_a_dry_run_changes_nothing()
    {
        var (tools, folder) = await FilmFolder("Film.mkv");
        if (tools is null) return;
        var server = new FakeRadarr(Path.Combine(_dir, "media"));
        using var rig = new Rig(_dir, Radarr(on: false), server, tools);
        rig.Queue.Settings.Defaults = Small;
        server.Import("Film.mkv");
        await rig.Service.TurnAsync(default);
        var check = await rig.Service.CheckAsync(rig.Instance);
        Assert.Equal(("7.1.2", 1, 1), (check.Version, check.Files, check.Seen));
        rig.Instance = rig.Instance with { Rules = [new() { Name = "all" }] };
        Assert.Equal(1, (await rig.Service.DryRunAsync(rig.Instance, alsoOff: true)).Rules.Single().Count);
        Assert.Empty((await rig.Service.DryRunAsync(rig.Instance, alsoOff: false)).Rules);
        Assert.Empty(rig.Queue.Jobs);
        Assert.Single(Directory.EnumerateFileSystemEntries(folder));

        rig.Instance = rig.Instance with { ApiKey = "wrong", Rules = [new() { Enabled = true }] };
        await rig.Look();
        Assert.True(rig.State.LastFailed);
        Assert.DoesNotContain("wrong", rig.LogText);
    }

    [Fact]
    public async Task Both_files_are_kept_when_asked()
    {
        var (tools, folder) = await FilmFolder("Film.mkv");
        if (tools is null) return;
        var server = new FakeRadarr(Path.Combine(_dir, "media"));
        using var rig = new Rig(_dir, Radarr(ArrFiles.KeepBoth), server, tools);
        rig.Queue.Settings.Defaults = Small;
        server.Import("Film.mkv");
        Assert.Equal(1, await rig.Service.ApplyAsync(rig.Instance, 10));
        await rig.Converted();
        await rig.Service.TurnAsync(default);
        Assert.Empty(rig.Pending);
        Assert.Equal(2, Directory.EnumerateFiles(folder).Count());
        Assert.Empty(Directory.EnumerateDirectories(folder));
    }

    [Fact]
    public void Targets_and_webhooks()
    {
        using var queue = new QueueService(new SettingsStore(_dir));
        using var s = new ArrService(queue, new(new HttpClient(), () => [], _ => null, () => [], _ => true, _ => true), start: false);
        Assert.IsType<JobSettings>(s.Resolve(ArrKind.Radarr, "quick:archive"));
        Assert.IsType<JobSettings>(s.Resolve(ArrKind.Sonarr, ArrRules.AnimeTarget));
        Assert.Equal(MusicFormat.Copy, ((MusicSettings)s.Resolve(ArrKind.Lidarr, "copy")!).Format);
        Assert.IsType<MusicSettings>(s.Resolve(ArrKind.Lidarr, "music:phone"));
        Assert.Null(s.Resolve(ArrKind.Radarr, "preset:gone"));
        Assert.Null(s.Resolve(ArrKind.Radarr, "quick:gone"));
        Assert.Null(s.Resolve(ArrKind.Lidarr, "quick:archive"));

        var hook = ArrHook.Parse(JsonDocument.Parse("""{"eventType":"Download","isUpgrade":true,"movie":{"id":7},"movieFile":{"path":"/data/a.mkv"}}""").RootElement)!;
        Assert.Equal(("Download", 7, true, "/data/a.mkv"), (hook.EventType, hook.ItemId, hook.Upgrade, hook.Paths.Single()));
        Assert.Null(ArrHook.Parse(JsonDocument.Parse("[]").RootElement));
    }
}
