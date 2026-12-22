using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>An artist of <c>getArtists</c> / <c>getArtist</c> / <c>search3</c> / <c>getStarred2</c> (ArtistID3).</summary>
public sealed record SubsonicArtist(string Id, string Name, int AlbumCount, string? CoverArt);

/// <summary>An album (AlbumID3).</summary>
public sealed record SubsonicAlbum(string Id, string Name, string? Artist, string? ArtistId, int? Year, int SongCount, int DurationSeconds, string? CoverArt)
{
    public string? Genre { get; init; }
    /// <summary>When the server added it (ISO 8601), as it says.</summary>
    public string? Created { get; init; }
}

/// <summary>
/// A song (the API's Child). <see cref="Path"/>, <see cref="Suffix"/>, <see cref="Size"/> are the original file's;
/// <see cref="BitDepth"/>, <see cref="SampleRate"/>, <see cref="Channels"/> are OpenSubsonic additions (0 when absent).
/// </summary>
public sealed record SubsonicSong(string Id, string Title, string? Album, string? AlbumId, string? Artist, int? Track, int? Disc, int? Year,
    int DurationSeconds, long Size, string? Suffix, string? ContentType, int BitRate, int BitDepth, int SampleRate, int Channels,
    string? Path, string? CoverArt, bool IsVideo)
{
    /// <summary>"flac 96 kHz 24-bit 2ch", as a probe of the file would say (what the server knows before downloading).</summary>
    public string Summary =>
        (Suffix ?? "?").ToLowerInvariant()
        + (SampleRate > 0 ? " " + (SampleRate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " kHz" : "")
        + (BitDepth > 0 ? $" {BitDepth}-bit" : BitRate > 0 ? $" {BitRate} kbps" : "")
        + (Channels > 0 ? $" {Channels}ch" : "");
}

/// <summary>A playlist of <c>getPlaylists</c>.</summary>
public sealed record SubsonicPlaylist(string Id, string Name, string? Owner, int SongCount, int DurationSeconds);

/// <summary>What <c>search3</c> or <c>getStarred2</c> found.</summary>
public sealed record SubsonicFound(IReadOnlyList<SubsonicArtist> Artists, IReadOnlyList<SubsonicAlbum> Albums, IReadOnlyList<SubsonicSong> Songs);

/// <summary>One page of a library, as the browser shows it (and as KnA's server answers <c>browse</c>): what it has of each kind.</summary>
public sealed record SubsonicListing(IReadOnlyList<SubsonicArtist>? Artists = null, IReadOnlyList<SubsonicAlbum>? Albums = null,
    IReadOnlyList<SubsonicSong>? Songs = null, IReadOnlyList<SubsonicPlaylist>? Playlists = null);

/// <summary>
/// Browsing and downloading. Names and answers checked against the OpenSubsonic docs (opensubsonic.github.io,
/// 2026-12-19): getArtists → artists.index[].artist[]; getArtist → artist.album[]; getAlbum → album.song[];
/// search3 (query, artistCount / albumCount / songCount, offsets) → searchResult3; getPlaylists → playlists.playlist[];
/// getPlaylist → playlist.entry[]; getStarred2 → starred2; download (id) → the original bytes, "without transcoding
/// or downsampling", an XML error ("text/xml") otherwise.
/// </summary>
public sealed partial class SubsonicClient
{
    public async Task<IReadOnlyList<SubsonicArtist>> ArtistsAsync(CancellationToken ct = default)
    {
        var r = await CallAsync("getArtists", ct: ct);
        if (!r.TryGetProperty("artists", out var a)) return [];
        return Items(a, "index").SelectMany(i => Items(i, "artist")).Select(Artist).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<(SubsonicArtist Artist, IReadOnlyList<SubsonicAlbum> Albums)> ArtistAsync(string id, CancellationToken ct = default)
    {
        var r = await CallAsync("getArtist", [new("id", id)], ct);
        var a = r.GetProperty("artist");
        return (Artist(a), Items(a, "album").Select(Album).OrderBy(x => x.Year ?? 0).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    public async Task<(SubsonicAlbum Album, IReadOnlyList<SubsonicSong> Songs)> AlbumAsync(string id, CancellationToken ct = default)
    {
        var r = await CallAsync("getAlbum", [new("id", id)], ct);
        var a = r.GetProperty("album");
        return (Album(a), Items(a, "song").Select(Song).Where(s => !s.IsVideo)
            .OrderBy(s => s.Disc ?? 1).ThenBy(s => s.Track ?? int.MaxValue).ToList());
    }

    /// <summary><c>getAlbumList2</c> by <c>newest</c> (most recently added first), <paramref name="size"/> at most 500.</summary>
    public async Task<IReadOnlyList<SubsonicAlbum>> NewestAlbumsAsync(int size, int offset = 0, CancellationToken ct = default)
    {
        var r = await CallAsync("getAlbumList2", [new("type", "newest"), new("size", Math.Clamp(size, 1, 500).ToString(CultureInfo.InvariantCulture)),
            new("offset", offset.ToString(CultureInfo.InvariantCulture))], ct);
        return r.TryGetProperty("albumList2", out var l) ? Items(l, "album").Select(Album).ToList() : [];
    }

    /// <summary><c>getScanStatus</c>: whether the server is scanning its library now.</summary>
    public async Task<bool> ScanningAsync(CancellationToken ct = default) =>
        (await CallAsync("getScanStatus", ct: ct)).TryGetProperty("scanStatus", out var s) && s.TryGetProperty("scanning", out var b) && b.ValueKind == JsonValueKind.True;

    /// <summary><c>startScan</c>: asks the server to read its library again (some servers allow it to administrators only).</summary>
    public async Task StartScanAsync(CancellationToken ct = default) => await CallAsync("startScan", ct: ct);

    /// <summary><c>getSong</c>: one song (picked in a search or among the starred ones).</summary>
    public async Task<SubsonicSong> SongAsync(string id, CancellationToken ct = default) =>
        Song((await CallAsync("getSong", [new("id", id)], ct)).GetProperty("song"));

    public async Task<SubsonicFound> SearchAsync(string query, int count = 50, CancellationToken ct = default)
    {
        var n = count.ToString(CultureInfo.InvariantCulture);
        var r = await CallAsync("search3", [new("query", query), new("artistCount", n), new("albumCount", n), new("songCount", n)], ct);
        return Found(r.TryGetProperty("searchResult3", out var x) ? x : default);
    }

    public async Task<SubsonicFound> StarredAsync(CancellationToken ct = default)
    {
        var r = await CallAsync("getStarred2", ct: ct);
        return Found(r.TryGetProperty("starred2", out var x) ? x : default);
    }

    public async Task<IReadOnlyList<SubsonicPlaylist>> PlaylistsAsync(CancellationToken ct = default)
    {
        var r = await CallAsync("getPlaylists", ct: ct);
        return r.TryGetProperty("playlists", out var p) ? Items(p, "playlist").Select(Playlist).ToList() : [];
    }

    /// <summary>The playlist and its songs, in the playlist's order.</summary>
    public async Task<(SubsonicPlaylist Playlist, IReadOnlyList<SubsonicSong> Songs)> PlaylistAsync(string id, CancellationToken ct = default)
    {
        var r = await CallAsync("getPlaylist", [new("id", id)], ct);
        var p = r.GetProperty("playlist");
        return (Playlist(p), Items(p, "entry").Select(Song).Where(s => !s.IsVideo).ToList());
    }

    /// <summary>
    /// The original file (<c>download</c>, never <c>stream</c>) written to <paramref name="destination"/> through a
    /// temporary name. An error answer instead of audio (XML or JSON, whatever the HTTP status) throws
    /// <see cref="SubsonicException"/>; so does an empty file.
    /// </summary>
    public async Task DownloadAsync(string id, string destination, Action<double>? progress = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Address("download", [new("id", id)]));
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException ex) { throw new SubsonicException(-1, L.T("The server cannot be reached: {0}", ex.Message)); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SubsonicException(-1, L.T("The server did not answer in time.")); }
        using (response)
        {
            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (IsErrorType(type) || !response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw ErrorOf(body, (int)response.StatusCode);
            }
            long total = response.Content.Headers.ContentLength ?? 0;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination)!, MusicRunner.TempPrefix + System.IO.Path.GetFileName(destination) + ".part");
            try
            {
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                await using (var output = File.Create(temp))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int n;
                    while ((n = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, n), ct);
                        done += n;
                        if (total > 0) progress?.Invoke(Math.Min(1, (double)done / total));
                    }
                    if (done == 0) throw new SubsonicException(-1, L.T("The server sent an empty file."));
                }
                File.Move(temp, destination, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>The cover picture (<c>getCoverArt</c>, full size); null when the server has none.</summary>
    public async Task<(byte[] Bytes, string MediaType)?> CoverArtAsync(string id, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(Address("getCoverArt", [new("id", id)]), ct);
            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!response.IsSuccessStatusCode || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > 0 ? (bytes, type) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>An answer that is an API error rather than a file.</summary>
    internal static bool IsErrorType(string mediaType) =>
        mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase) || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("""<error[^>]*\bcode\s*=\s*"(\d+)"(?:[^>]*\bmessage\s*=\s*"([^"]*)")?""")]
    private static partial Regex XmlError();

    /// <summary>The error of a JSON or XML answer said plainly.</summary>
    internal static SubsonicException ErrorOf(string body, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("subsonic-response", out var r) && r.TryGetProperty("error", out var e))
            {
                var code = e.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                return new SubsonicException(code, Explain(code, Str(e, "message")));
            }
        }
        catch (JsonException) { }
        if (XmlError().Match(body) is { Success: true } m)
            return new SubsonicException(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                Explain(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), System.Net.WebUtility.HtmlDecode(m.Groups[2].Value)));
        return new SubsonicException(-1, status is >= 200 and < 300
            ? L.T("The server sent a page instead of the music file.")
            : L.T("The server answered HTTP {0}: not a Subsonic answer (wrong address?).", status));
    }

    // ---------------------------------------------------------------- answers

    /// <summary>An array of the answer (classic Subsonic's JSON sends a single item as an object, not as an array).</summary>
    private static IEnumerable<JsonElement> Items(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return [];
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList(),
            JsonValueKind.Object => [v],
            _ => [],
        };
    }

    private static SubsonicFound Found(JsonElement e) =>
        new(Items(e, "artist").Select(Artist).ToList(), Items(e, "album").Select(Album).ToList(), Items(e, "song").Select(Song).Where(s => !s.IsVideo).ToList());

    private static int? Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var j)) return j;
        return null;
    }

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)
            || v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) ? l : 0;

    private static SubsonicArtist Artist(JsonElement a) => new(Str(a, "id") ?? "", Str(a, "name") ?? "", Int(a, "albumCount") ?? 0, Str(a, "coverArt"));

    private static SubsonicAlbum Album(JsonElement a) =>
        new(Str(a, "id") ?? "", Str(a, "name") ?? Str(a, "title") ?? Str(a, "album") ?? "", Str(a, "artist"), Str(a, "artistId"), Int(a, "year"),
            Int(a, "songCount") ?? 0, Int(a, "duration") ?? 0, Str(a, "coverArt")) { Genre = Str(a, "genre"), Created = Str(a, "created") };

    private static SubsonicSong Song(JsonElement s) =>
        new(Str(s, "id") ?? "", Str(s, "title") ?? "", Str(s, "album"), Str(s, "albumId"), Str(s, "artist"), Int(s, "track"), Int(s, "discNumber"),
            Int(s, "year"), Int(s, "duration") ?? 0, Long(s, "size"), Str(s, "suffix"), Str(s, "contentType"), Int(s, "bitRate") ?? 0,
            Int(s, "bitDepth") ?? 0, Int(s, "samplingRate") ?? 0, Int(s, "channelCount") ?? 0, Str(s, "path"), Str(s, "coverArt"),
            s.TryGetProperty("isVideo", out var v) && v.ValueKind == JsonValueKind.True);

    private static SubsonicPlaylist Playlist(JsonElement p) =>
        new(Str(p, "id") ?? "", Str(p, "name") ?? "", Str(p, "owner"), Int(p, "songCount") ?? 0, Int(p, "duration") ?? 0);
}
