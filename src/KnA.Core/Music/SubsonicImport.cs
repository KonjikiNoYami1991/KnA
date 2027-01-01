using System.Globalization;
using System.Text;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>
/// Music jobs made of songs of a Subsonic library: an album, a playlist (its order kept) or songs picked one by one
/// (one job per album). The originals are downloaded with <c>download</c> into a folder of KnA's own when the job runs,
/// named as on the server (the API's <c>path</c>), then converted like any album; that folder goes when the job is done.
/// </summary>
public static class SubsonicImport
{
    /// <summary>The folder the originals are downloaded into, below KnA's data folder.</summary>
    public static string StagingRoot(string dataDirectory) => Path.Combine(dataDirectory, "subsonic");

    /// <summary>
    /// Where results go when neither the job nor the settings name an output folder (next to the source would be
    /// KnA's own download folder): the user's Music folder, "KnA".
    /// </summary>
    public static string DefaultOutput
    {
        get
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrEmpty(music)) music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
            return Path.Combine(music, "KnA");
        }
    }

    /// <summary>Why results cannot go where asked (written back needs the library's folder, writable), or null.</summary>
    public static string? DeliveryProblem(SubsonicAccount account, SubsonicDelivery delivery) =>
        delivery == SubsonicDelivery.Download ? null
        : !account.CanWriteBack ? L.T("No music folder is set for this library.")
        : account.Remote is { Host.Length: > 0 } ? null   // tested when the job connects
        : SubsonicWriteBack.Test(account.WriteFolder);

    /// <summary>
    /// The jobs of what was picked: albums (<paramref name="kind"/> "album"), playlists ("playlist") or songs ("song",
    /// one job per album), each read from the library first so the job knows its songs before downloading them.
    /// </summary>
    public static async Task<IReadOnlyList<MusicJob>> JobsAsync(SubsonicClient client, string staging, SubsonicAccount account, string kind,
        IReadOnlyList<string> ids, MusicSettings settings, CancellationToken ct = default, SubsonicDelivery delivery = SubsonicDelivery.Download)
    {
        var jobs = new List<MusicJob>();
        switch (kind)
        {
            case "album":
                foreach (var id in ids.Distinct())
                {
                    var (album, songs) = await client.AlbumAsync(id, ct);
                    if (songs.Count > 0) jobs.Add(Album(staging, account, album, songs, settings));
                }
                break;
            case "playlist":
                foreach (var id in ids.Distinct())
                {
                    var (playlist, songs) = await client.PlaylistAsync(id, ct);
                    if (songs.Count > 0) jobs.Add(Playlist(staging, account, playlist, songs, settings));
                }
                break;
            case "song":
                var picked = new List<SubsonicSong>();
                foreach (var id in ids.Distinct()) picked.Add(await client.SongAsync(id, ct));
                jobs.AddRange(Songs(staging, account, picked.Where(s => !s.IsVideo).ToList(), settings));
                break;
            default:
                throw new ArgumentException(L.T("Unknown kind of item: {0}", kind));
        }
        foreach (var j in jobs) j.Subsonic = j.Subsonic! with { Delivery = delivery, WriteFolder = delivery == SubsonicDelivery.Download ? null : account.WriteFolder };
        return jobs;
    }

    /// <summary>
    /// The jobs of a desktop app in client mode: each result waits in a folder of its own below the server's
    /// <paramref name="uploads"/>. Written back only, nothing goes home: those stay as they are.
    /// </summary>
    public static void ForClient(IEnumerable<MusicJob> jobs, string uploads)
    {
        foreach (var j in jobs.Where(j => j.Subsonic is { Delivery: not SubsonicDelivery.WriteBack }))
            j.Subsonic = j.Subsonic! with { ClientFolder = Path.Combine(uploads, "kna-music-" + Guid.NewGuid().ToString("N")[..12]) };
    }

    /// <summary>A whole album.</summary>
    public static MusicJob Album(string staging, SubsonicAccount account, SubsonicAlbum album, IReadOnlyList<SubsonicSong> songs, MusicSettings settings)
    {
        var folder = AlbumFolder(album.Name, album.Artist, songs);
        bool multiDisc = songs.Select(s => s.Disc ?? 1).Distinct().Count() > 1;
        var root = Path.Combine(NewStaging(staging), folder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return new MusicJob
        {
            Root = root, Settings = settings, Subsonic = new MusicSubsonicSource(account.Id, account.Display, null, album.CoverArt ?? songs.FirstOrDefault()?.CoverArt),
            Tracks = songs.Select(s => Track(root, Unique(SongName(s, multiDisc), used), s)).ToList(),
        };
    }

    /// <summary>Songs picked one by one (search, starred): one job per album, in the order picked.</summary>
    public static IReadOnlyList<MusicJob> Songs(string staging, SubsonicAccount account, IReadOnlyList<SubsonicSong> songs, MusicSettings settings) =>
        songs.GroupBy(s => s.AlbumId ?? s.Album ?? "").Select(g =>
        {
            var first = g.First();
            var album = new SubsonicAlbum(first.AlbumId ?? "", first.Album ?? L.T("Unknown album"), first.Artist, null, first.Year, g.Count(), 0, first.CoverArt);
            return Album(staging, account, album, g.OrderBy(s => s.Disc ?? 1).ThenBy(s => s.Track ?? int.MaxValue).ToList(), settings);
        }).ToList();

    /// <summary>A playlist: one folder, its songs numbered in the playlist's order ("01 - Artist - Title.flac").</summary>
    public static MusicJob Playlist(string staging, SubsonicAccount account, SubsonicPlaylist playlist, IReadOnlyList<SubsonicSong> songs, MusicSettings settings)
    {
        var name = MusicPlanner.SafeComponent(playlist.Name);
        if (name.Length == 0) name = L.T("Playlist");
        var root = Path.Combine(NewStaging(staging), name);
        int width = Math.Max(2, songs.Count.ToString(CultureInfo.InvariantCulture).Length);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tracks = songs.Select((s, i) =>
        {
            var title = MusicPlanner.SafeComponent((s.Artist is { Length: > 0 } a ? a + " - " : "") + (s.Title.Length > 0 ? s.Title : s.Id));
            return Track(root, Unique((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0') + " - " + title + Extension(s), used), s);
        }).ToList();
        return new MusicJob { Root = root, Settings = settings, Subsonic = new MusicSubsonicSource(account.Id, account.Display, playlist.Name), Tracks = tracks };
    }

    /// <summary>A folder of its own for each job (two jobs of the same album never share their downloads).</summary>
    private static string NewStaging(string staging) => Path.Combine(staging, Guid.NewGuid().ToString("N")[..12]);

    /// <summary>The album's folder as on the server (the parent of its songs' <c>path</c>), else "Artist - Album".</summary>
    internal static string AlbumFolder(string album, string? artist, IReadOnlyList<SubsonicSong> songs)
    {
        var dirs = songs.Select(s => s.Path?.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [])
            .Where(p => p.Length >= 2).Select(p => MusicLibrary.IsDiscFolder(p[^2]) && p.Length >= 3 ? p[^3] : p[^2]).Distinct().ToList();
        var name = dirs.Count == 1 ? dirs[0] : (artist is { Length: > 0 } ? artist + " - " : "") + album;
        name = MusicPlanner.SafeComponent(name);
        return name.Length > 0 ? name : L.T("Unknown album");
    }

    /// <summary>The song's file name as on the server ("03 Song.flac"), in "CD2/" when the album has several discs.</summary>
    internal static string SongName(SubsonicSong s, bool multiDisc)
    {
        var file = s.Path?.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        var name = file is { Length: > 0 } && Path.GetExtension(file).Length > 1
            ? MusicPlanner.SafeComponent(Path.GetFileNameWithoutExtension(file)) + Extension(s, file)
            : (s.Track is { } n ? n.ToString("00", CultureInfo.InvariantCulture) + " - " : "") + MusicPlanner.SafeComponent(s.Title.Length > 0 ? s.Title : s.Id) + Extension(s);
        return multiDisc ? Path.Combine("CD" + (s.Disc ?? 1).ToString(CultureInfo.InvariantCulture), name) : name;
    }

    /// <summary>".flac": the original's suffix (the API's <c>suffix</c>, else the extension of its <c>path</c>).</summary>
    private static string Extension(SubsonicSong s, string? file = null)
    {
        var ext = s.Suffix is { Length: > 0 } x ? x : Path.GetExtension(file ?? s.Path ?? "").TrimStart('.');
        ext = new string(ext.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return "." + (ext.Length > 0 ? ext : "audio");
    }

    private static string Unique(string name, HashSet<string> used)
    {
        var candidate = name;
        for (int i = 2; !used.Add(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(name) ?? "", Path.GetFileNameWithoutExtension(name) + $" ({i})" + Path.GetExtension(name));
        return candidate;
    }

    private static MusicTrack Track(string root, string relative, SubsonicSong s) => new()
    {
        Source = Path.Combine(root, relative), Relative = relative, Remote = new MusicRemoteTrack(s.Id, s.Size, s.Path),
        Summary = s.Summary, DurationSeconds = s.DurationSeconds, Origin = MusicOrigin.Of(s),
    };

    /// <summary>
    /// The playlist file of a converted playlist: <c>#EXTM3U</c> with the outputs in the playlist's order, paths
    /// relative to <paramref name="folder"/> with "/" (read by players on every system), UTF-8 without BOM (.m3u8).
    /// </summary>
    public static string M3u8(string folder, IEnumerable<(string Output, double Seconds, string? Title)> entries)
    {
        var sb = new StringBuilder("#EXTM3U\n");
        foreach (var (output, seconds, title) in entries)
        {
            if (title is { Length: > 0 })
                sb.Append("#EXTINF:").Append(((int)Math.Round(seconds)).ToString(CultureInfo.InvariantCulture)).Append(',').Append(title.Replace('\n', ' ')).Append('\n');
            sb.Append(Path.GetRelativePath(folder, output).Replace('\\', '/')).Append('\n');
        }
        return sb.ToString();
    }
}
