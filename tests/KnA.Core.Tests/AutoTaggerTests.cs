using System.Net;
using System.Web;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

public class AutoTaggerTests
{
    private const string ReleaseId = "b84ee12a-09ef-421b-82de-0441a926375b";

    /// <summary>MusicBrainz as its web service answers (musicbrainz.org/doc/MusicBrainz_API, JSON with fmt=json).</summary>
    private sealed class MusicBrainz : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string?> Agents { get; } = [];
        public int Busy;   // the first N requests get 503

        private static string Track(int pos, string title, int ms) =>
            $$$"""{"id":"t-{{{pos}}}","number":"{{{pos}}}","position":{{{pos}}},"title":"{{{title}}}","length":{{{ms}}},"recording":{"id":"rec-{{{pos}}}","title":"{{{title}}}","length":{{{ms}}} },"artist-credit":[{"name":"Miles Davis","joinphrase":"","artist":{"id":"561d854a-6a28-4aa7-8c99-323e6ce46c2a","name":"Miles Davis"}}]}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            Requests.Add(request.RequestUri!.PathAndQuery);
            Agents.Add(request.Headers.UserAgent.ToString());
            if (Busy-- > 0) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var path = request.RequestUri.AbsolutePath;
            var credit = """[{"name":"Miles Davis","joinphrase":"","artist":{"id":"561d854a-6a28-4aa7-8c99-323e6ce46c2a","name":"Miles Davis"}}]""";
            var query = HttpUtility.UrlDecode(request.RequestUri.Query);
            if (path.EndsWith("/release") && query.Contains("xyz")) return Json("""{"releases":[]}""");
            if (path.EndsWith("/release") && query.Contains("recording=rec-1"))
                return Json($$$"""{"releases":[{"id":"{{{ReleaseId}}}","title":"Kind of Blue","artist-credit":{{{credit}}},"media":[{"format":"CD","track-count":3}]}]}""");
            string body = path.EndsWith("/release") ? $$$"""
                {"created":"2026-12-19T00:00:00.000Z","count":2,"offset":0,"releases":[
                  {"id":"other","score":100,"title":"Kind of Blue (Legacy Edition)","artist-credit":{{{credit}}},"track-count":7,"media":[{"format":"CD","track-count":7}]},
                  {"id":"{{{ReleaseId}}}","score":98,"title":"Kind of Blue","artist-credit":{{{credit}}},"track-count":3,"media":[{"format":"CD","track-count":3}]}]}
                """
                : path.EndsWith("/release/other") ? $$$"""
                {"id":"other","title":"Kind of Blue (Legacy Edition)","artist-credit":{{{credit}}},"media":[{"position":1,"format":"CD","tracks":[{{{string.Join(",", Enumerable.Range(1, 7).Select(i => Track(i, "Bonus " + i, 300000)))}}}]}]}
                """
                : $$$"""
                {"id":"{{{ReleaseId}}}","title":"Kind of Blue","status":"Official","date":"1959-08-17","country":"US","barcode":"074646093522",
                 "artist-credit":{{{credit}}},"release-group":{"id":"rg-1","primary-type":"Album","secondary-types":[]},
                 "label-info":[{"catalog-number":"CL 1355","label":{"name":"Columbia"}}],
                 "media":[{"position":1,"format":"12\" Vinyl","tracks":[{{{Track(1, "So What", 2000)}}},{{{Track(2, "Freddie Freeloader", 2000)}}},{{{Track(3, "Blue in Green", 2000)}}}]}]}
                """;
            return Json(body);
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }

    /// <summary>AcoustID as acoustid.org/webservice documents its answers.</summary>
    private sealed class AcoustIdService : HttpMessageHandler
    {
        public List<string> Forms { get; } = [];
        public bool NeedUserKey;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = await request.Content!.ReadAsStringAsync(ct);
            Forms.Add(request.RequestUri!.AbsolutePath + "?" + form);
            var q = HttpUtility.ParseQueryString(form);
            string body = request.RequestUri.AbsolutePath switch
            {
                "/v2/lookup" when NeedUserKey && q["user"] is null => """{"status":"error","error":{"code":21,"message":"user key required"}}""",
                "/v2/lookup" => """{"status":"ok","results":[{"id":"9ff43b6a","score":0.97,"recordings":[{"id":"rec-1","title":"So What","duration":2}]},{"id":"x","score":0.4,"recordings":[{"id":"rec-9"}]}]}""",
                "/v2/user/request_link" => """{"status":"ok","user":{"apikey":"UzBdV3X80J","link":{"code":"WT14-9E3S","url":"https://acoustid.org/link?code=WT14-9E3S","expires":"2026-12-01T12:15:00+00:00"}}}""",
                "/v2/user/link_status" => """{"status":"ok","key":{"state":"approved","expires":"2026-12-01T12:15:00+00:00"}}""",
                _ => """{"status":"error","error":{"code":1,"message":"unknown"}}""",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task An_album_without_useful_tags_is_found_by_its_sound()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fp-").FullName;
        var spacing = (MusicBrainzClient.Spacing, AcoustIdClient.Spacing);
        try
        {
            MusicBrainzClient.Spacing = AcoustIdClient.Spacing = TimeSpan.Zero;
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var album = Directory.CreateDirectory(Path.Combine(dir, "xyz")).FullName;
            var files = new List<string>();
            for (int i = 1; i <= 3; i++)
            {
                var f = Path.Combine(album, $"track{i}.flac");
                Assert.Equal(0, (await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", $"sine=f={300 + i * 100}:d=2", "-c:a", "flac", f])).ExitCode);
                files.Add(f);
            }
            var fp = await Fingerprint.ComputeAsync(files[0], null, tools.Ffmpeg, 2, default);
            if (fp is null) return;   // an FFmpeg built without Chromaprint (the packages carry fpcalc)
            Assert.Equal(2, fp.Value.Duration);

            var aid = new AcoustIdService { NeedUserKey = true };
            var noUser = new AcoustIdClient(new HttpClient(aid), "app-key");
            var ex = await Assert.ThrowsAsync<AcoustIdException>(() => noUser.LookupAsync(fp.Value.Fingerprint, 2));
            Assert.Equal(21, ex.Code);

            // linking the person's account: a code to approve, then the key works
            var link = await noUser.RequestLinkAsync("my-pc");
            Assert.Equal("UzBdV3X80J", link.UserKey);
            Assert.Equal("approved", await noUser.LinkStatusAsync(link.UserKey));

            var source = new FingerprintSource(new AcoustIdClient(new HttpClient(aid), "app-key", link.UserKey), null, tools.Ffmpeg);
            var mb = new MusicBrainzClient(new HttpClient(new MusicBrainz()));
            var candidates = await AutoTagger.LookupAsync(mb, await AutoTagger.ReadAsync(files), ct: default, fingerprints: source);
            Assert.Equal(ReleaseId, candidates[0].Release.Id);
            Assert.Contains(candidates[0].Notes, n => n.Contains("sound"));
            Assert.Contains(aid.Forms, f => f.StartsWith("/v2/lookup?") && f.Contains("client=app-key") && f.Contains("user=UzBdV3X80J") && f.Contains("fingerprint="));
        }
        finally
        {
            (MusicBrainzClient.Spacing, AcoustIdClient.Spacing) = spacing;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_acoustid_application_key_comes_from_the_settings_or_the_environment()
    {
        Assert.Equal("mine", AcoustIdClient.ClientKey(" mine "));
        var old = Environment.GetEnvironmentVariable("ACOUSTID_CLIENT_KEY");
        try
        {
            Environment.SetEnvironmentVariable("ACOUSTID_CLIENT_KEY", "from-env");
            Assert.Equal("from-env", AcoustIdClient.ClientKey(null));
        }
        finally { Environment.SetEnvironmentVariable("ACOUSTID_CLIENT_KEY", old); }
    }

    [Fact]
    public void Names_are_compared_without_case_accents_and_punctuation()
    {
        Assert.Equal(1, AutoTagger.Similarity("Beyoncé – Halo!", "beyonce halo"));
        Assert.Equal(1, AutoTagger.Similarity("The Beatles", "Beatles"));
        Assert.Equal(0.85, AutoTagger.Similarity("Kind of Blue", "Kind of Blue (Remastered)"));
        Assert.True(AutoTagger.Similarity("So What", "Blue in Green") < 0.5);
        Assert.Equal("\"AC\\\\DC \\\"live\\\"\"", MusicBrainzClient.Phrase("AC\\DC \"live\""));
    }

    [Fact]
    public void Files_without_tags_are_searched_by_their_folder_name()
    {
        var tracks = new[] { new LocalTrack("/m/Miles Davis - Kind of Blue (1959)/CD1/01.flac", null, null, null, null, 0, 0, 60) };
        Assert.Equal(("Kind of Blue", "Miles Davis"), AutoTagger.Query(tracks));
    }

    [Fact]
    public async Task The_right_release_wins_and_is_written_in_every_format_then_undone()
    {
        var dir = Directory.CreateTempSubdirectory("kna-tagger-").FullName;
        var spacing = MusicBrainzClient.Spacing;
        try
        {
            MusicBrainzClient.Spacing = TimeSpan.Zero;
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var album = Directory.CreateDirectory(Path.Combine(dir, "Kind of Blue")).FullName;
            // one file per format, 2 s each, tags a little off (as a rip often has)
            var formats = new (string Ext, string[] Codec)[]
            {
                (".flac", ["-c:a", "flac"]), (".mp3", ["-c:a", "libmp3lame", "-b:a", "128k"]), (".m4a", ["-c:a", "aac", "-b:a", "96k"]),
                (".opus", ["-c:a", "libopus", "-b:a", "64k"]), (".wv", ["-c:a", "wavpack"]),
            };
            var titles = new[] { "so what", "Freddie Freeloader", "Blue In Green" };
            var made = new List<string>();
            int n = 0;
            foreach (var (ext, codec) in formats)
            {
                var title = titles[n % 3];
                var f = Path.Combine(album, $"{n + 1:00} {title}{ext}");
                var r = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=f=440:d=2:sample_rate=48000",
                    .. codec, "-metadata", $"title={title}", "-metadata", "artist=Miles Davis", "-metadata", "album=Kind Of Blue", "-metadata", "comment=keep me", f]);
                n++;
                if (r.ExitCode == 0) made.Add(f);
            }
            Assert.Contains(made, f => f.EndsWith(".flac"));
            var md5Before = await Md5(tools.Ffmpeg, made.First(f => f.EndsWith(".flac")));

            var lib = new MusicBrainz { Busy = 1 };
            var mb = new MusicBrainzClient(new HttpClient(lib));
            foreach (var f in made)
            {
                var local = await AutoTagger.ReadAsync([f]);
                // each file alone is a "single": search, read the releases, score
                Assert.Single(local);
            }
            // the album as three tracks (the first three files: the numbers come from the order)
            var three = await AutoTagger.ReadAsync(made.Take(3));
            Assert.Equal(3, three.Count);
            var candidates = await AutoTagger.LookupAsync(mb, three);
            var best = candidates[0];
            Assert.Equal(ReleaseId, best.Release.Id);
            Assert.True(best.Certain, string.Join("; ", best.Notes));
            Assert.False(candidates[1].Certain);
            Assert.Contains(candidates[1].Notes, x => x.Contains('7'));
            Assert.All(lib.Agents, a => Assert.StartsWith("KnA/", a));
            Assert.Contains(lib.Requests, r => HttpUtility.UrlDecode(r).Contains("release:\"Kind Of Blue\" AND artist:\"Miles Davis\""));
            Assert.Contains(lib.Requests, r => r.Contains("inc=recordings+artist-credits+release-groups+labels"));
            Assert.Equal(2, lib.Requests.Count(r => r.Contains("query=")));   // the 503 waited out and asked again

            // every format gets the release's tags; the other tags stay
            var undo = new TagUndoStore(Path.Combine(dir, "data"));
            foreach (var f in made)
            {
                var c = AutoTagger.Score(await AutoTagger.ReadAsync([f]), best.Release);
                var plan = AutoTagger.Plan(c with { Pairs = [c.Pairs[0] with { Track = best.Release.Tracks.First() }] });
                Assert.Empty(await AutoTagger.WriteAsync(plan, undo, "Kind of Blue"));
                var now = TagFields.Read(f, TagFields.Keys);
                var ext = Path.GetExtension(f);
                Assert.True(now["TITLE"]?[0] == "So What", ext);
                Assert.True(now["ALBUM"]?[0] == "Kind of Blue", ext);
                Assert.True(now["MUSICBRAINZ_ALBUMID"]?[0] == ReleaseId, ext);
                Assert.True(now["MUSICBRAINZ_TRACKID"]?[0] == "rec-1", ext);
                Assert.True(now["MUSICBRAINZ_RELEASETRACKID"]?[0] == "t-1", ext);
                Assert.True(now["TRACKNUMBER"]?[0] == "1" && now["TRACKTOTAL"]?[0] == "3", ext);
                Assert.True(now["DATE"]?[0] is "1959-08-17" or "1959", ext);
                Assert.True(now["LABEL"]?[0] == "Columbia", ext);
                Assert.True(now["CATALOGNUMBER"]?[0] == "CL 1355", ext);
                Assert.True(now["RELEASETYPE"]?[0] == "album", ext);
                Assert.DoesNotContain(Directory.GetFiles(album), x => Path.GetFileName(x).StartsWith(MusicRunner.TempPrefix));
            }
            Assert.Equal(md5Before, await Md5(tools.Ffmpeg, made.First(f => f.EndsWith(".flac"))));   // the samples untouched

            // undo: every write put back, the MusicBrainz ids gone, the old title back
            Assert.Equal(made.Count, undo.List().Count);
            foreach (var e in undo.List()) Assert.Empty(await undo.UndoAsync(e.Id));
            Assert.Empty(undo.List());
            foreach (var f in made)
            {
                var back = TagFields.Read(f, TagFields.Keys);
                Assert.Null(back["MUSICBRAINZ_ALBUMID"]);
                Assert.Null(back["LABEL"]);
                Assert.Equal("Kind Of Blue", back["ALBUM"]?[0]);
            }
        }
        finally
        {
            MusicBrainzClient.Spacing = spacing;
            Directory.Delete(dir, true);
        }
    }

    private static async Task<string> Md5(string ffmpeg, string file)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-map", "0:a", "-f", "md5", "-"]);
        return r.StdOut.Trim();
    }

    private sealed class Covers : HttpMessageHandler
    {
        public byte[] Image = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/release/none/front-1200" || path == "/release/none/front") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/front-1200")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) { Headers = { ContentType = new("image/jpeg") } } };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task A_cover_is_added_where_there_is_none_and_undone()
    {
        var dir = Directory.CreateTempSubdirectory("kna-cover-").FullName;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var jpg = Path.Combine(dir, "src.jpg");
            Assert.Equal(0, (await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=red:s=64x64", "-frames:v", "1", jpg])).ExitCode);
            var covers = new Covers { Image = await File.ReadAllBytesAsync(jpg) };
            var caa = new CoverArtClient(new HttpClient(covers), "https://caa.test/");
            Assert.Null(await caa.FrontAsync("none"));
            var image = await caa.FrontAsync(ReleaseId);
            Assert.NotNull(image);

            var album = Directory.CreateDirectory(Path.Combine(dir, "Album", "CD1")).FullName;
            var files = new List<string>();
            foreach (var (ext, codec) in new (string, string[])[] { (".flac", ["-c:a", "flac"]), (".mp3", ["-c:a", "libmp3lame"]), (".m4a", ["-c:a", "aac"]) })
            {
                var f = Path.Combine(album, "01 Song" + ext);
                if ((await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=d=1", .. codec, f])).ExitCode == 0) files.Add(f);
            }
            var undo = new TagUndoStore(Path.Combine(dir, "data"));
            var plan = files.Select(f => (f, new Dictionary<string, string[]> { ["ALBUM"] = ["Album"] })).ToList();
            Assert.Empty(await AutoTagger.WriteAsync(plan, undo, "Album", default, image));
            Assert.True(File.Exists(Path.Combine(album, "cover.jpg")));   // one disc folder: next to the files
            foreach (var f in files) Assert.True(TagFields.Read(f, [TagFields.Picture])[TagFields.Picture] is not null, f);

            // a second write never replaces the picture nor the cover.jpg
            Assert.Empty(await AutoTagger.WriteAsync(plan, undo, "Album again", default, [1, 2, 3]));
            Assert.Equal(image!.Length, new FileInfo(Path.Combine(album, "cover.jpg")).Length);

            foreach (var e in undo.List()) Assert.Empty(await undo.UndoAsync(e.Id));
            Assert.False(File.Exists(Path.Combine(album, "cover.jpg")));
            foreach (var f in files) Assert.Null(TagFields.Read(f, [TagFields.Picture])[TagFields.Picture]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_music_job_fixes_the_tags_when_the_match_is_sure_and_says_so_otherwise()
    {
        var dir = Directory.CreateTempSubdirectory("kna-autotag-").FullName;
        var (mb, spacing) = (MusicRunner.Mb, MusicBrainzClient.Spacing);
        try
        {
            MusicBrainzClient.Spacing = TimeSpan.Zero;
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var root = Directory.CreateDirectory(Path.Combine(dir, "Kind Of Blue")).FullName;
            var titles = new[] { "so what", "Freddie Freeloader", "Blue In Green" };
            var files = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                var f = Path.Combine(root, $"0{i + 1} {titles[i]}.flac");
                Assert.Equal(0, (await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=d=2", "-c:a", "flac",
                    "-metadata", $"title={titles[i]}", "-metadata", "album=Kind Of Blue", "-metadata", "artist=Miles Davis", "-metadata", $"track={i + 1}", f])).ExitCode);
                files.Add(f);
            }
            MusicRunner.Mb = new MusicBrainzClient(new HttpClient(new MusicBrainz()));
            var store = new SettingsStore(Path.Combine(dir, "data"));
            var s = new MusicSettings { Format = MusicFormat.Opus, OutputFolder = Path.Combine(dir, "out"), AutoTag = true };
            var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
            await JobRunner.RunAsync(job, new RunnerContext(tools, new AppSettings(), store, new ProcessGroup(), _ => { }), CancellationToken.None);
            Assert.True(job.Status == JobStatus.Done, job.Log);
            var outputs = job.Music!.Tracks.Select(t => t.Output!).ToList();
            Assert.Equal("So What", TagFields.Read(outputs[0], ["TITLE"])["TITLE"]?[0]);
            Assert.Equal(ReleaseId, TagFields.Read(outputs[2], ["MUSICBRAINZ_ALBUMID"])["MUSICBRAINZ_ALBUMID"]?[0]);
            Assert.Single(new TagUndoStore(store.DataDirectory).List());

            // two files only: no sure match, nothing written, said
            var two = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files.Take(2).ToList(), s with { OutputFolder = Path.Combine(dir, "out2") }) };
            await JobRunner.RunAsync(two, new RunnerContext(tools, new AppSettings(), store, new ProcessGroup(), _ => { }), CancellationToken.None);
            Assert.Equal(JobStatus.Warning, two.Status);
            Assert.Contains(two.Issues!, i => i.Message.Contains("MusicBrainz"));
            Assert.Equal("so what", TagFields.Read(two.Music!.Tracks[0].Output!, ["TITLE"])["TITLE"]?[0]);
        }
        finally
        {
            (MusicRunner.Mb, MusicBrainzClient.Spacing) = (mb, spacing);
            Directory.Delete(dir, true);
        }
    }
}
