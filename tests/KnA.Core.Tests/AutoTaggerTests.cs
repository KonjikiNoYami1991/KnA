using System.Net;
using System.Web;
using KnA.Core.Music;
using KnA.Core.Processing;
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
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }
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
                var local = AutoTagger.Read([f]);
                // each file alone is a "single": search, read the releases, score
                Assert.Single(local);
            }
            // the album as three tracks (the first three files: the numbers come from the order)
            var three = AutoTagger.Read(made.Take(3));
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
                var c = AutoTagger.Score(AutoTagger.Read([f]), best.Release);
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
            foreach (var e in undo.List()) Assert.Empty(undo.Undo(e.Id));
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

            foreach (var e in undo.List()) Assert.Empty(undo.Undo(e.Id));
            Assert.False(File.Exists(Path.Combine(album, "cover.jpg")));
            foreach (var f in files) Assert.Null(TagFields.Read(f, [TagFields.Picture])[TagFields.Picture]);
        }
        finally { Directory.Delete(dir, true); }
    }
}
