using System.Net;
using System.Web;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

public class SubsonicBrowseTests
{
    /// <summary>A library as the OpenSubsonic docs' examples answer (opensubsonic.github.io, endpoints and responses).</summary>
    private sealed class Library : HttpMessageHandler
    {
        public bool ClassicSingleObjects;
        public string DownloadType = "audio/flac";
        public byte[] Bytes = System.Text.Encoding.ASCII.GetBytes("fLaC-original-bytes");
        public List<string> Calls { get; } = [];

        private const string Head = "\"status\":\"ok\",\"version\":\"1.16.1\",\"type\":\"navidrome\",\"serverVersion\":\"0.53\",\"openSubsonic\":true";

        private static string Song(string id, int track, int disc = 1, string album = "Kind of Blue") =>
            $$"""{"id":"{{id}}","parent":"al-1","isDir":false,"title":"Song {{id}}","album":"{{album}}","artist":"Miles Davis","track":{{track}},"discNumber":{{disc}},"year":1959,"size":19,"contentType":"audio/flac","suffix":"flac","duration":545,"bitRate":900,"bitDepth":24,"samplingRate":96000,"channelCount":2,"path":"Miles Davis/Kind of Blue (1959)/{{track:00}} Song {{id}}.flac","albumId":"al-1","artistId":"ar-1","type":"music","isVideo":false}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var q = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var method = request.RequestUri.AbsolutePath.Split('/').Last();
            lock (Calls) Calls.Add(method + (q["id"] is { } id ? ":" + id : ""));   // two downloads at a time
            await Task.Yield();
            return method switch
            {
                "ping" => Ok(""),
                "getArtists" => Ok(ClassicSingleObjects
                    ? """ "artists":{"ignoredArticles":"The","index":{"name":"M","artist":{"id":"ar-1","name":"Miles Davis","albumCount":1}}} """
                    : """ "artists":{"ignoredArticles":"The","index":[{"name":"B","artist":[{"id":"ar-2","name":"Bill Evans","albumCount":3}]},{"name":"M","artist":[{"id":"ar-1","name":"Miles Davis","albumCount":1,"coverArt":"ar-1"}]}]} """),
                "getArtist" => Ok(""" "artist":{"id":"ar-1","name":"Miles Davis","albumCount":1,"album":[{"id":"al-1","name":"Kind of Blue","artist":"Miles Davis","artistId":"ar-1","year":1959,"songCount":2,"duration":1090,"coverArt":"al-1"}]} """),
                "getAlbum" => Ok($$""" "album":{"id":"al-1","name":"Kind of Blue","artist":"Miles Davis","year":1959,"songCount":2,"coverArt":"al-1","song":[{{Song("s-2", 2)}},{{Song("s-1", 1)}}]} """),
                "search3" => Ok($$""" "searchResult3":{"album":[{"id":"al-1","name":"Kind of Blue","songCount":2}],"song":[{{Song("s-1", 1)}}]} """),
                "getSong" => Ok($$""" "song":{{Song(q["id"]!, q["id"] == "s-1" ? 1 : 2)}} """),
                "getScanStatus" => Ok(""" "scanStatus":{"scanning":false,"count":0} """),
                "startScan" => Ok(""" "scanStatus":{"scanning":true,"count":0} """),
                "getStarred2" => Ok($$""" "starred2":{"song":[{{Song("s-2", 2)}}]} """),
                "getPlaylists" => Ok(""" "playlists":{"playlist":[{"id":"pl-1","name":"Car / night","owner":"anna","songCount":2,"duration":1090}]} """),
                "getPlaylist" => Ok($$""" "playlist":{"id":"pl-1","name":"Car / night","songCount":2,"entry":[{{Song("s-2", 2)}},{{Song("s-1", 1)}}]} """),
                "download" when DownloadType.Contains("xml") => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<?xml version="1.0"?><subsonic-response status="failed" version="1.16.1"><error code="70" message="Song not found"/></subsonic-response>""", System.Text.Encoding.UTF8, "text/xml"),
                },
                "download" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) { Headers = { ContentType = new(DownloadType) } } },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"subsonic-response\":{{{Head}{(body.Trim().Length > 0 ? "," + body.Trim() : "")}}}}}", System.Text.Encoding.UTF8, "application/json"),
        };
    }

    private static SubsonicClient Client(Library lib) => new(new HttpClient(lib), "192.168.1.20:4533", SubsonicAuth.Password, "anna", "sesame");
    private static readonly SubsonicAccount Account = new() { Id = "acc", Name = "Home", Url = "192.168.1.20:4533", User = "anna" };

    [Fact]
    public async Task Artists_albums_and_songs_are_read_in_order()
    {
        var c = Client(new Library());
        var artists = await c.ArtistsAsync();
        Assert.Equal(["Bill Evans", "Miles Davis"], artists.Select(a => a.Name));
        var (_, albums) = await c.ArtistAsync("ar-1");
        Assert.Equal("Kind of Blue", Assert.Single(albums).Name);
        var (album, songs) = await c.AlbumAsync("al-1");
        Assert.Equal(1959, album.Year);
        Assert.Equal(["s-1", "s-2"], songs.Select(s => s.Id));   // by track number
        Assert.Equal("flac 96 kHz 24-bit 2ch", songs[0].Summary);
    }

    [Fact]
    public async Task A_single_item_sent_as_an_object_is_read_too() =>
        Assert.Equal("Miles Davis", Assert.Single(await Client(new Library { ClassicSingleObjects = true }).ArtistsAsync()).Name);

    [Fact]
    public async Task Search_starred_and_playlists_keep_their_order()
    {
        var c = Client(new Library());
        var found = await c.SearchAsync("kind");
        Assert.Single(found.Albums);
        Assert.Equal("s-1", Assert.Single(found.Songs).Id);
        Assert.Equal("s-2", Assert.Single((await c.StarredAsync()).Songs).Id);
        Assert.Equal("Car / night", Assert.Single(await c.PlaylistsAsync()).Name);
        var (_, entries) = await c.PlaylistAsync("pl-1");
        Assert.Equal(["s-2", "s-1"], entries.Select(s => s.Id));   // the playlist's order, not the album's
    }

    [Fact]
    public async Task Download_writes_the_original_and_an_error_is_said()
    {
        var dir = Directory.CreateTempSubdirectory("kna-sub-").FullName;
        try
        {
            var lib = new Library();
            var file = Path.Combine(dir, "a", "01.flac");
            double last = 0;
            await Client(lib).DownloadAsync("s-1", file, p => last = p);
            Assert.Equal(lib.Bytes, await File.ReadAllBytesAsync(file));
            Assert.Equal(1, last);
            Assert.Contains("download:s-1", lib.Calls);

            lib.DownloadType = "text/xml";
            var ex = await Assert.ThrowsAsync<SubsonicException>(() => Client(lib).DownloadAsync("s-9", Path.Combine(dir, "b.flac")));
            Assert.Equal(70, ex.Code);
            Assert.Contains("Song not found", ex.Message);
            Assert.False(File.Exists(Path.Combine(dir, "b.flac")));
            Assert.Empty(Directory.GetFiles(dir, MusicRunner.TempPrefix + "*", SearchOption.AllDirectories));

            lib.DownloadType = "application/json";   // a JSON error sent with HTTP 200 instead of audio
            lib.Bytes = System.Text.Encoding.UTF8.GetBytes("""{"subsonic-response":{"status":"failed","version":"1.16.1","error":{"code":50,"message":"no download"}}}""");
            Assert.Equal(50, (await Assert.ThrowsAsync<SubsonicException>(() => Client(lib).DownloadAsync("s-1", Path.Combine(dir, "c.flac")))).Code);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task An_album_becomes_a_job_named_as_on_the_server()
    {
        var c = Client(new Library());
        var (album, songs) = await c.AlbumAsync("al-1");
        var job = SubsonicImport.Album("/data/subsonic", Account, album, songs, new MusicSettings());
        Assert.Equal("Kind of Blue (1959)", Path.GetFileName(job.Root));
        Assert.Equal(["01 Song s-1.flac", "02 Song s-2.flac"], job.Tracks.Select(t => t.Relative));
        Assert.All(job.Tracks, t => Assert.Equal(Path.Combine(job.Root, t.Relative), t.Source));
        Assert.Equal(("acc", "Home", "al-1"), (job.Subsonic!.AccountId, job.Subsonic.Library, job.Subsonic.CoverArt));
        Assert.Equal("s-1", job.Tracks[0].Remote!.SongId);
        Assert.Equal("flac 96 kHz 24-bit 2ch", job.Tracks[0].Summary);
        Assert.StartsWith(Path.GetFullPath("/data/subsonic"), Path.GetFullPath(job.Root));
    }

    [Fact]
    public void Several_discs_go_in_disc_folders()
    {
        var song = new SubsonicSong("x", "Intro", "A", "al", "B", 1, 2, null, 60, 10, "flac", null, 0, 0, 0, 0, "B/A/CD2/01 Intro.flac", null, false);
        Assert.Equal(Path.Combine("CD2", "01 Intro.flac"), SubsonicImport.SongName(song, multiDisc: true));
        Assert.Equal("A", SubsonicImport.AlbumFolder("A", "B", [song]));
        var bare = song with { Path = null, Suffix = "opus" };
        Assert.Equal("01 - Intro.opus", SubsonicImport.SongName(bare, multiDisc: false));
        Assert.Equal("B - A", SubsonicImport.AlbumFolder("A", "B", [bare]));
    }

    [Fact]
    public async Task A_playlist_keeps_its_order_and_writes_an_m3u8()
    {
        var c = Client(new Library());
        var (pl, songs) = await c.PlaylistAsync("pl-1");
        var job = SubsonicImport.Playlist("/data/subsonic", Account, pl, songs, new MusicSettings());
        Assert.Equal("Car - night", Path.GetFileName(job.Root));
        Assert.Equal(["01 - Miles Davis - Song s-2.flac", "02 - Miles Davis - Song s-1.flac"], job.Tracks.Select(t => t.Relative));
        Assert.Equal("Car / night", job.Subsonic!.Playlist);
        var folder = Path.Combine(Path.GetTempPath(), "Car - night");
        var m3u = SubsonicImport.M3u8(folder, [(Path.Combine(folder, "01 - a.opus"), 60.4, "Miles Davis - So What"), (Path.Combine(folder, "sub", "02 - b.opus"), 30, null)]);
        Assert.Equal("#EXTM3U\n#EXTINF:60,Miles Davis - So What\n01 - a.opus\nsub/02 - b.opus\n", m3u);
    }

    [Fact]
    public void Songs_picked_one_by_one_make_one_job_per_album()
    {
        SubsonicSong S(string id, string albumId, int track) =>
            new(id, "T" + id, "Album " + albumId, albumId, "Artist", track, 1, null, 60, 10, "mp3", null, 320, 0, 44100, 2, null, null, false);
        var jobs = SubsonicImport.Songs("/data/subsonic", Account, [S("a", "1", 2), S("b", "2", 1), S("c", "1", 1)], new MusicSettings());
        Assert.Equal(2, jobs.Count);
        Assert.Equal(["c", "a"], jobs[0].Tracks.Select(t => t.Remote!.SongId));
        Assert.NotEqual(Path.GetDirectoryName(jobs[0].Root), Path.GetDirectoryName(jobs[1].Root));
    }

    [Fact]
    public void Results_of_a_library_never_go_into_the_download_folder()
    {
        var job = new MusicJob { Root = "/data/subsonic/abc/Album", Subsonic = new MusicSubsonicSource("acc", "Home"), Settings = new MusicSettings() };
        Assert.StartsWith(SubsonicImport.DefaultOutput, MusicPlanner.OutputRoot(job, null));
        Assert.Equal(Path.Combine("/out", "Album"), MusicPlanner.OutputRoot(job, "/out"));
    }

    [Fact]
    public async Task Albums_for_a_desktop_app_wait_in_the_uploads_whatever_the_settings()
    {
        var uploads = Path.Combine(Path.GetTempPath(), "uploads");
        var c = Client(new Library());
        var writeBack = new SubsonicAccount { Id = "acc", Name = "Home", Url = "x", WriteFolder = Path.GetTempPath() };
        var job = Assert.Single(await SubsonicImport.JobsAsync(c, "/data/subsonic", Account, "album", ["al-1"], new MusicSettings()));
        var back = Assert.Single(await SubsonicImport.JobsAsync(c, "/data/subsonic", writeBack, "album", ["al-1"], new MusicSettings(), default, SubsonicDelivery.WriteBack));
        SubsonicImport.ForClient([job, back], uploads);

        Assert.Null(back.Subsonic!.ClientFolder);   // only written back: nothing goes home
        var folder = job.Subsonic!.ClientFolder!;
        Assert.Equal(uploads, Path.GetDirectoryName(folder));
        var album = Path.GetFileName(job.Root);
        Assert.Equal(Path.Combine(folder, album), MusicPlanner.OutputRoot(job, "/server/output"));
        // new settings while it waits (another folder, a name template): still one folder of the client's own
        job.Settings = new MusicSettings { Format = MusicFormat.Flac, OutputFolder = "/elsewhere", NameTemplate = "{artist}/{title}" };
        Assert.Equal(Path.Combine(folder, album + " [FLAC]"), MusicPlanner.OutputRoot(job, null));
    }

    [Fact]
    public async Task A_playlist_is_downloaded_converted_and_listed()
    {
        var dir = Directory.CreateTempSubdirectory("kna-sub-run-").FullName;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var flac = Path.Combine(dir, "src.flac");
            var r = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=f=440:d=1:sample_rate=48000",
                "-c:a", "flac", "-metadata", "title=So What", "-metadata", "artist=Miles Davis", flac]);
            Assert.Equal(0, r.ExitCode);
            var lib = new Library { Bytes = await File.ReadAllBytesAsync(flac) };
            var (pl, songs) = await Client(lib).PlaylistAsync("pl-1");
            var store = new SettingsStore(Path.Combine(dir, "data"));
            var music = SubsonicImport.Playlist(SubsonicImport.StagingRoot(store.DataDirectory), Account, pl,
                songs, new MusicSettings { Format = MusicFormat.Opus, OutputFolder = Path.Combine(dir, "out") });
            var job = new QueueJob { SourcePath = music.Root, Music = music };
            var ctx = new RunnerContext(tools, new AppSettings(), store, new ProcessGroup(), _ => { }, (_, id) => id == "acc" ? Client(lib) : null);
            await JobRunner.RunAsync(job, ctx, CancellationToken.None);
            Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Log);
            Assert.Equal(2, lib.Calls.Count(c => c.StartsWith("download:")));
            var m3u = Path.Combine(dir, "out", "Car - night", "Car - night.m3u8");
            Assert.Equal("#EXTM3U\n#EXTINF:1,Miles Davis - So What\n01 - Miles Davis - Song s-2.opus\n#EXTINF:1,Miles Davis - So What\n02 - Miles Davis - Song s-1.opus\n",
                await File.ReadAllTextAsync(m3u));
            Assert.False(Directory.Exists(Path.GetDirectoryName(music.Root)));   // the downloaded originals are gone

            // a library removed from KnA is said plainly
            var again = SubsonicImport.Playlist(SubsonicImport.StagingRoot(store.DataDirectory), Account with { Id = "gone" }, pl, songs, music.Settings);
            var job2 = new QueueJob { SourcePath = again.Root, Music = again };
            await JobRunner.RunAsync(job2, ctx, CancellationToken.None);
            Assert.Equal(JobStatus.Error, job2.Status);
            Assert.Contains("no longer in KnA", job2.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Picked_items_become_jobs()
    {
        var c = Client(new Library());
        Assert.Single(await SubsonicImport.JobsAsync(c, "/data/subsonic", Account, "album", ["al-1", "al-1"], new MusicSettings()));
        var songs = await SubsonicImport.JobsAsync(c, "/data/subsonic", Account, "song", ["s-2", "s-1"], new MusicSettings());
        Assert.Equal(["s-1", "s-2"], Assert.Single(songs).Tracks.Select(t => t.Remote!.SongId));
        Assert.Equal("Car / night", Assert.Single(await SubsonicImport.JobsAsync(c, "/data/subsonic", Account, "playlist", ["pl-1"], new MusicSettings())).Subsonic!.Playlist);
        await Assert.ThrowsAsync<ArgumentException>(() => SubsonicImport.JobsAsync(c, "/data/subsonic", Account, "video", ["x"], new MusicSettings()));
    }

    [Theory]
    [InlineData("music.example.com", "music.example.com", true)]
    [InlineData("https://music.example.com/rest", "music.example.com:443", true)]
    [InlineData("music.example.com", "music.example.com:4533", false)]
    [InlineData("192.168.1.20:4533", "192.168.1.20:4533", true)]
    [InlineData("192.168.1.20:4533", "192.168.1.21", false)]
    [InlineData("nas.home.lan:4533", "*.home.lan", true)]
    [InlineData("evilhome.lan", "*.home.lan", false)]
    [InlineData("169.254.169.254", "", false)]
    [InlineData("localhost:8585", "https://localhost:8585/", true)]
    public void Users_reach_only_the_servers_an_administrator_allowed(string url, string rule, bool allowed) =>
        Assert.Equal(allowed, SubsonicAccess.Allowed(url, [rule]));

    [Fact]
    public async Task Writing_back_maps_the_api_path_and_never_replaces_the_original()
    {
        var dir = Directory.CreateTempSubdirectory("kna-wb-").FullName;
        try
        {
            var lib = Path.Combine(dir, "music");
            var album = Directory.CreateDirectory(Path.Combine(lib, "Miles Davis", "Kind of Blue")).FullName;
            await File.WriteAllBytesAsync(Path.Combine(album, "01 So What.flac"), new byte[10]);
            await File.WriteAllBytesAsync(Path.Combine(album, "02 Blue.flac"), new byte[12]);
            Assert.Null(SubsonicWriteBack.Test(lib));
            Assert.Contains("not reachable", SubsonicWriteBack.Test(Path.Combine(dir, "nope")));
            Assert.DoesNotContain(Directory.GetFiles(lib, "*", SearchOption.AllDirectories), f => Path.GetFileName(f).StartsWith(MusicRunner.TempPrefix));

            var folder = new LocalSubsonicFolder(lib);
            var (first, skip) = await SubsonicWriteBack.LocateAsync(folder, "/srv/music/Miles Davis/Kind of Blue/01 So What.flac", 10, null, CancellationToken.None);
            Assert.Equal(["Miles Davis", "Kind of Blue", "01 So What.flac"], first);
            Assert.Equal(2, skip);   // the server's library root is one folder higher than the mounted one
            Assert.Equal("02 Blue.flac", (await SubsonicWriteBack.LocateAsync(folder, "/srv/music/Miles Davis/Kind of Blue/02 Blue.flac", 12, skip, CancellationToken.None)).Parts![^1]);
            Assert.Null((await SubsonicWriteBack.LocateAsync(folder, "Miles Davis/Kind of Blue/02 Blue.flac", 99, skip, CancellationToken.None)).Parts);   // another size

            // Navidrome makes the path up from the tags unless told otherwise: the original is found by its content
            var other = Directory.CreateDirectory(Path.Combine(lib, "Compilations", "Jazz")).FullName;
            byte[] blue = Enumerable.Repeat((byte)7, 300_001).ToArray(), green = Enumerable.Repeat((byte)8, 300_001).ToArray();
            await File.WriteAllBytesAsync(Path.Combine(album, "b.flac"), blue);
            await File.WriteAllBytesAsync(Path.Combine(other, "b.flac"), blue);
            await File.WriteAllBytesAsync(Path.Combine(other, "a.flac"), green);
            string One(string name, byte[] bytes) { var f = Path.Combine(dir, name); File.WriteAllBytes(f, bytes); return f; }
            SubsonicWriteBack.Wanted w1 = new(One("d1.flac", blue), "Miles Davis/Kind of Blue/03 - Blue in Green.flac"), w2 = new(One("d2.flac", new byte[300_001]), "x/y/z.flac"),
                w3 = new(One("d3.mp3", blue), "Miles Davis/Kind of Blue/4.mp3");
            var searched = await SubsonicWriteBack.SearchAsync(folder, [w1, w2, w3], CancellationToken.None);
            Assert.Equal(["Miles Davis", "Kind of Blue", "b.flac"], searched[w1]);   // the folder named as in the API's path first
            Assert.Single(searched);   // another content or another type is not it

            var output = Path.Combine(dir, "01 So What.opus");
            await File.WriteAllTextAsync(output, "opus");
            var dest = await SubsonicWriteBack.WriteAsync(folder, output, first!, overwrite: false, CancellationToken.None);
            Assert.Equal(Path.Combine(album, "01 So What.opus"), folder.PathOf(dest));
            await Assert.ThrowsAsync<IOException>(() => SubsonicWriteBack.WriteAsync(folder, output, first!, overwrite: false, CancellationToken.None));
            var same = Path.Combine(dir, "01 So What.flac");
            await File.WriteAllTextAsync(same, "x");
            await Assert.ThrowsAsync<IOException>(() => SubsonicWriteBack.WriteAsync(folder, same, first!, overwrite: true, CancellationToken.None));
            Assert.Equal(10, new FileInfo(Path.Combine(album, "01 So What.flac")).Length);   // the original untouched
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task An_album_written_back_lands_next_to_its_originals_and_the_server_rescans()
    {
        var dir = Directory.CreateTempSubdirectory("kna-wb-run-").FullName;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var flac = Path.Combine(dir, "src.flac");
            var r = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=f=440:d=1:sample_rate=48000",
                "-c:a", "flac", "-metadata", "title=So What", flac]);
            Assert.Equal(0, r.ExitCode);
            var bytes = await File.ReadAllBytesAsync(flac);
            var lib = new Library { Bytes = bytes };
            var mounted = Path.Combine(dir, "music");
            var albumDir = Directory.CreateDirectory(Path.Combine(mounted, "Miles Davis", "Kind of Blue (1959)")).FullName;
            foreach (var n in new[] { "01 Song s-1.flac", "02 Song s-2.flac" }) await File.WriteAllBytesAsync(Path.Combine(albumDir, n), new byte[19]);   // the API's size
            var account = Account with { WriteFolder = mounted };
            var store = new SettingsStore(Path.Combine(dir, "data"));
            var jobs = await SubsonicImport.JobsAsync(Client(lib), SubsonicImport.StagingRoot(store.DataDirectory), account, "album", ["al-1"],
                new MusicSettings { Format = MusicFormat.Opus }, default, SubsonicDelivery.WriteBack);
            var music = Assert.Single(jobs);
            Assert.Equal(mounted, music.Subsonic!.WriteFolder);
            var job = new QueueJob { SourcePath = music.Root, Music = music };
            var ctx = new RunnerContext(tools, new AppSettings(), store, new ProcessGroup(), _ => { }, (_, _) => Client(lib));
            await JobRunner.RunAsync(job, ctx, CancellationToken.None);
            Assert.True(job.Status == JobStatus.Done, job.Log);
            Assert.True(File.Exists(Path.Combine(albumDir, "01 Song s-1.opus")), job.Log);
            Assert.True(File.Exists(Path.Combine(albumDir, "02 Song s-2.opus")));
            Assert.Equal(albumDir, job.OutputPath);
            Assert.Contains("startScan", lib.Calls);
            Assert.False(Directory.Exists(Path.GetDirectoryName(music.Root)));   // downloads and converted copies gone
        }
        finally { Directory.Delete(dir, true); }
    }
}
