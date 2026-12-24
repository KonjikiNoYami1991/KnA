using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KnA.Core.Localization;

namespace KnA.Core.Arr;

/// <summary>The *arr could not be reached, refused the key or answered with an error; the message is for the user.</summary>
public sealed class ArrException(string message, int status = 0) : Exception(message)
{
    /// <summary>HTTP status; 0 = no answer.</summary>
    public int Status { get; } = status;
}

/// <summary>
/// The API of Radarr / Sonarr (v3) and Lidarr (v1), key in <c>X-Api-Key</c>. Field and command names were read from the
/// answers of real Radarr 7.1.2, Sonarr 4.0.20 and Lidarr 3.1.6 (linuxserver images in CI, 2026-12-24), see docs/ARR.md.
/// </summary>
public sealed class ArrClient
{
    private readonly HttpClient _http;
    private readonly string _key;
    public ArrKind Kind { get; }
    public Uri BaseUri { get; }

    public ArrClient(HttpClient http, ArrKind kind, string url, string apiKey)
    {
        _http = http;
        Kind = kind;
        BaseUri = Normalize(url);
        _key = apiKey.Trim();
    }

    /// <summary>"192.168.1.10:7878", "https://home.example/radarr" → the base address, ending in "/".</summary>
    public static Uri Normalize(string url)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0) throw new ArrException(L.T("Enter the address of the app."));
        if (!u.Contains("://", StringComparison.Ordinal))
            u = (Remote.KnaClient.IsLocalHost(u.Split('/')[0].Split(':')[0]) ? "http://" : "https://") + u;
        return Uri.TryCreate(u.TrimEnd('/') + "/", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
            ? uri : throw new ArrException(L.T("This address is not valid: {0}", url ?? ""));
    }

    private string Api => Kind == ArrKind.Lidarr ? "api/v1/" : "api/v3/";

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, new Uri(BaseUri, Api + path));
        req.Headers.Add("X-Api-Key", _key);
        req.Headers.Accept.ParseAdd("application/json");
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        try
        {
            using var res = await _http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new ArrException(L.T("{0} refused the API key (Settings → General → Security → API Key).", Kind), (int)res.StatusCode);
            if (!res.IsSuccessStatusCode) throw new ArrException($"{Kind}: {(int)res.StatusCode} {ErrorOf(text)}".TrimEnd(), (int)res.StatusCode);
            if (string.IsNullOrWhiteSpace(text)) return default;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { throw new ArrException(L.T("This address does not answer as {0}.", Kind)); }
        catch (HttpRequestException ex) { throw new ArrException(L.T("{0} cannot be reached: {1}", Kind, ex.Message)); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ArrException(L.T("{0} cannot be reached: {1}", Kind, L.T("no answer in time"))); }
    }

    /// <summary>The validation messages of an error answer, never the whole body.</summary>
    private static string ErrorOf(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Array) return string.Join(" · ", r.EnumerateArray().Select(e => e.Str("errorMessage")).OfType<string>());
            return r.Str("message") ?? "";
        }
        catch (JsonException) { return ""; }
    }

    public Task<JsonElement> GetAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Get, path, null, ct);

    /// <summary>The app's version; an address of another *arr is refused.</summary>
    public async Task<string> TestAsync(CancellationToken ct = default)
    {
        var s = await GetAsync("system/status", ct);
        if (s.ValueKind != JsonValueKind.Object || s.Str("appName") is not { } app) throw new ArrException(L.T("This address does not answer as {0}.", Kind));
        if (!app.Equals(Kind.ToString(), StringComparison.OrdinalIgnoreCase)) throw new ArrException(L.T("This is {0}, not {1}.", app, Kind));
        return s.Str("version") ?? "?";
    }

    private async Task<Dictionary<int, string>> TagsAsync(CancellationToken ct) =>
        (await GetAsync("tag", ct)).Items().ToDictionary(t => t.Int("id"), t => t.Str("label") ?? "");

    // ---------------------------------------------------------------- library

    /// <summary>Every film / episode / album with files, for a dry run and for proposing rules.</summary>
    public async Task<IReadOnlyList<ArrItem>> LibraryAsync(CancellationToken ct = default)
    {
        var tags = await TagsAsync(ct);
        var all = new List<ArrItem>();
        if (Kind == ArrKind.Radarr)
        {
            foreach (var m in (await GetAsync("movie", ct)).Items())
                if (m.TryGetProperty("movieFile", out var f) && f.ValueKind == JsonValueKind.Object) all.Add(Video(m, f, tags));
            return all;
        }
        foreach (var it in (await GetAsync(Kind == ArrKind.Sonarr ? "series" : "artist", ct)).Items())
            all.AddRange(await OfItemAsync(it, tags, ct));
        return all;
    }

    /// <summary>The files of one film, series or artist (each file, or each album, one item).</summary>
    public async Task<IReadOnlyList<ArrItem>> ItemAsync(int itemId, CancellationToken ct = default)
    {
        var tags = await TagsAsync(ct);
        var it = await GetAsync((Kind switch { ArrKind.Radarr => "movie/", ArrKind.Sonarr => "series/", _ => "artist/" }) + itemId, ct);
        return await OfItemAsync(it, tags, ct);
    }

    private async Task<List<ArrItem>> OfItemAsync(JsonElement it, Dictionary<int, string> tags, CancellationToken ct)
    {
        var id = it.Int("id");
        if (Kind == ArrKind.Radarr) return [.. (await GetAsync($"moviefile?movieId={id}", ct)).Items().Select(f => Video(it, f, tags))];
        if (Kind == ArrKind.Sonarr) return [.. (await GetAsync($"episodefile?seriesId={id}", ct)).Items().Select(f => Video(it, f, tags))];
        var files = (await GetAsync($"trackfile?artistId={id}", ct)).Items().ToList();
        if (files.Count == 0) return [];
        var albums = (await GetAsync($"album?artistId={id}", ct)).Items().ToDictionary(a => a.Int("id"));
        var tracks = (await GetAsync($"track?artistId={id}", ct)).Items().ToLookup(t => t.Int("trackFileId"), t => t.Int("id"));
        return [.. files.GroupBy(f => f.Int("albumId")).Where(g => albums.ContainsKey(g.Key)).Select(g => Album(it, albums[g.Key], [.. g], tracks, tags))];
    }

    private ArrItem Video(JsonElement it, JsonElement f, Dictionary<int, string> tags)
    {
        var mi = f.Obj("mediaInfo");
        var (w, h) = Resolution(mi.Str("resolution"));
        var range = (mi.Str("videoDynamicRangeType") ?? "") + " " + (mi.Str("videoDynamicRange") ?? "");
        return new ArrItem
        {
            Kind = Kind, ItemId = it.Int("id"), Title = it.Str("title") ?? "", Year = it.Int("year"), Tags = TagNames(it, tags),
            Genres = it.Strings("genres"), OriginalLanguage = it.Obj("originalLanguage").Str("name"), SeriesType = it.Str("seriesType"),
            Folder = it.Str("path") ?? "",
            Files = [new ArrFile(f.Int("id"), f.Str("path") ?? "", f.Long("size")) { Known = f.GetRawText() }],
            Quality = f.Obj("quality").Obj("quality").Str("name"), ReleaseGroup = f.Str("releaseGroup"),
            CustomFormats = [.. f.Arr("customFormats").Select(c => c.Str("name")).OfType<string>()], FormatScore = f.Int("customFormatScore"),
            VideoCodec = ArrNames.VideoCodec(mi.Str("videoCodec")), Width = w, Height = h,
            Hdr = range.Trim().Length > 0, DolbyVision = range.Contains("DV", StringComparison.Ordinal),
            Minutes = RunTime(mi.Str("runTime")), AudioCodec = mi.Str("audioCodec"), Channels = mi.Dbl("audioChannels"),
            AudioLanguages = Split(mi.Str("audioLanguages")), SubtitleLanguages = Split(mi.Str("subtitles")),
        };
    }

    private static ArrItem Album(JsonElement artist, JsonElement album, List<JsonElement> files, ILookup<int, int> tracks, Dictionary<int, string> tags)
    {
        var first = files[0];
        var date = album.Str("releaseDate") ?? "";
        return new ArrItem
        {
            Kind = ArrKind.Lidarr, ItemId = artist.Int("id"), AlbumId = album.Int("id"),
            Title = $"{artist.Str("artistName")} - {album.Str("title")}", Year = date.Length >= 4 && int.TryParse(date[..4], out var y) ? y : 0,
            Tags = TagNames(artist, tags), Genres = [.. album.Strings("genres").Concat(artist.Strings("genres")).Distinct()], AlbumType = album.Str("albumType"),
            Folder = artist.Str("path") ?? "",
            Files = [.. files.Select(f => new ArrFile(f.Int("id"), f.Str("path") ?? "", f.Long("size")) { TrackIds = [.. tracks[f.Int("id")]], Known = f.GetRawText() }).OrderBy(f => f.Path, StringComparer.Ordinal)],
            Quality = first.Obj("quality").Obj("quality").Str("name"), ReleaseGroup = first.Str("releaseGroup"),
            CustomFormats = [.. first.Arr("customFormats").Select(c => c.Str("name")).OfType<string>()], FormatScore = first.Int("customFormatScore"),
            AudioCodec = first.Obj("mediaInfo").Str("audioCodec"), Channels = first.Obj("mediaInfo").Dbl("audioChannels"),
        };
    }

    private static List<string> TagNames(JsonElement it, Dictionary<int, string> tags) =>
        [.. it.Arr("tags").Where(t => t.ValueKind == JsonValueKind.Number).Select(t => tags.GetValueOrDefault(t.GetInt32())).OfType<string>()];

    private static (int, int) Resolution(string? s) =>
        s?.Split('x') is [var a, var b] && int.TryParse(a, out var w) && int.TryParse(b, out var h) ? (w, h) : (0, 0);

    /// <summary>"6:40" or "1:52:07" in minutes.</summary>
    private static double RunTime(string? s)
    {
        double seconds = 0;
        foreach (var p in (s ?? "").Split(':'))
            if (double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) seconds = seconds * 60 + v; else return 0;
        return seconds / 60;
    }

    private static string[] Split(string? s) => (s ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---------------------------------------------------------------- imports

    /// <summary>
    /// The imports after a moment, read from the history: nothing is lost when a webhook did not arrive or KnA was off,
    /// and a webhook's own content never has to be trusted. <c>Upgrade</c>: a file was deleted for it just before.
    /// </summary>
    public async Task<IReadOnlyList<ArrImport>> ImportsSinceAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var wanted = Kind == ArrKind.Lidarr ? "trackFileImported" : "downloadFolderImported";
        var id = Kind switch { ArrKind.Radarr => "movieId", ArrKind.Sonarr => "seriesId", _ => "artistId" };
        var part = Kind switch { ArrKind.Radarr => "movieId", ArrKind.Sonarr => "episodeId", _ => "albumId" };
        var list = (await GetAsync("history/since?date=" + Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)), ct)).Items().ToList();
        var replaced = list.Where(e => e.Str("eventType")?.EndsWith("FileDeleted", StringComparison.Ordinal) == true
                                       && "upgrade".Equals(e.Obj("data").Str("reason"), StringComparison.OrdinalIgnoreCase)).ToList();
        return [.. list.Where(e => e.Str("eventType") == wanted && e.Date("date") > since && e.Obj("data").Str("importedPath") is { Length: > 0 })
            .Select(e => new ArrImport(e.Int(id), e.Obj("data").Str("importedPath")!, e.Date("date"),
                replaced.Any(d => d.Int(part) == e.Int(part) && (d.Date("date") - e.Date("date")).Duration() < TimeSpan.FromMinutes(2))))
            .OrderBy(i => i.Date)];
    }

    /// <summary>The moment of the newest history entry, by the *arr's own clock (KnA's may differ).</summary>
    public async Task<DateTimeOffset> NewestAsync(CancellationToken ct = default) =>
        (await GetAsync("history?page=1&pageSize=1&sortKey=date&sortDirection=descending", ct)).Arr("records").FirstOrDefault() is { ValueKind: JsonValueKind.Object } r
            ? r.Date("date") : new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// What must stay "monitored" after the file is replaced: with "Unmonitor Deleted …" on, the *arr stops monitoring an item whose
    /// file it finds gone. Radarr: the film; Sonarr: the file's episodes; Lidarr monitors albums, which a rescan leaves alone.
    /// </summary>
    public async Task<IReadOnlyList<int>> MonitoredAsync(ArrItem item, CancellationToken ct = default) => Kind switch
    {
        ArrKind.Radarr => (await GetAsync("movie/" + item.ItemId, ct)).Bool("monitored") ? [item.ItemId] : [],
        ArrKind.Sonarr => [.. (await GetAsync("episode?episodeFileId=" + item.Files[0].Id, ct)).Items().Where(e => e.Bool("monitored")).Select(e => e.Int("id"))],
        _ => [],
    };

    /// <summary>Monitors again those of <paramref name="ids"/> (see <see cref="MonitoredAsync"/>) that no longer are.</summary>
    public async Task MonitorAgainAsync(IReadOnlyList<int> ids, CancellationToken ct = default)
    {
        var lost = new List<int>();
        foreach (var id in ids)
            if (!(await GetAsync((Kind == ArrKind.Radarr ? "movie/" : "episode/") + id, ct)).Bool("monitored")) lost.Add(id);
        if (lost.Count == 0) return;
        var list = new JsonArray([.. lost.Select(i => (JsonNode)i)]);
        if (Kind == ArrKind.Radarr) await SendAsync(HttpMethod.Put, "movie/editor", new JsonObject { ["movieIds"] = list, ["monitored"] = true }, ct);
        else await SendAsync(HttpMethod.Put, "episode/monitor", new JsonObject { ["episodeIds"] = list, ["monitored"] = true }, ct);
    }

    // ---------------------------------------------------------------- after a conversion

    /// <summary>Runs a command and waits for its end; false when it failed or took longer than <paramref name="wait"/>.</summary>
    public async Task<bool> CommandAsync(JsonObject command, TimeSpan wait, CancellationToken ct = default)
    {
        var id = (await SendAsync(HttpMethod.Post, "command", command, ct)).Int("id");
        for (var end = DateTime.UtcNow + wait; DateTime.UtcNow < end;)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            var status = (await GetAsync("command/" + id, ct)).Str("status");
            if (status == "completed") return true;
            if (status is "failed" or "aborted" or "cancelled" or "orphaned") return false;
        }
        return false;
    }

    /// <summary>Makes the *arr look at the item's folder again (RescanMovie / RescanSeries / RescanFolders).</summary>
    public Task<bool> RescanAsync(ArrItem item, CancellationToken ct = default) => CommandAsync(Kind switch
    {
        ArrKind.Radarr => new JsonObject { ["name"] = "RescanMovie", ["movieId"] = item.ItemId },
        ArrKind.Sonarr => new JsonObject { ["name"] = "RescanSeries", ["seriesId"] = item.ItemId },
        _ => new JsonObject { ["name"] = "RescanFolders", ["folders"] = new JsonArray(item.Folder) },
    }, TimeSpan.FromMinutes(10), ct);

    /// <summary>
    /// The converted file keeps what the *arr knew of the imported one (quality, release group, languages, edition): read
    /// again from the file name alone they may come out lower, and the *arr would download the release once more.
    /// Returns false when the *arr does not list the file.
    /// </summary>
    public async Task<bool> KeepKnownAsync(ArrItem item, string newPath, string? known, CancellationToken ct = default)
    {
        var (list, one) = Kind == ArrKind.Radarr ? ("moviefile?movieId=", "moviefile/") : ("episodefile?seriesId=", "episodefile/");
        var now = (await GetAsync(list + item.ItemId, ct)).Items().FirstOrDefault(f => f.Str("path") == newPath);
        if (now.ValueKind != JsonValueKind.Object) return false;
        if (known is null || JsonNode.Parse(known) is not JsonObject old || JsonNode.Parse(now.GetRawText()) is not JsonObject n) return true;
        var changed = false;
        foreach (var field in new[] { "quality", "releaseGroup", "languages", "edition", "sceneName", "indexerFlags" })
            if (old[field] is { } v && !JsonNode.DeepEquals(v, n[field])) { n[field] = v.DeepClone(); changed = true; }
        if (changed) await SendAsync(HttpMethod.Put, one + now.Int("id"), n, ct);
        return true;
    }

    // ---------------------------------------------------------------- Lidarr: files given to their tracks

    /// <summary>Downloads finished but not imported (<c>trackedDownloadState</c> importFailed / importBlocked) of a known album.</summary>
    public async Task<IReadOnlyList<ArrStuck>> StuckAsync(CancellationToken ct = default) =>
        [.. (await GetAsync("queue?pageSize=200&includeUnknownArtistItems=false", ct)).Arr("records")
            .Where(r => r.Str("trackedDownloadState") is "importFailed" or "importBlocked" && r.Int("albumId") > 0 && r.Str("outputPath") is { Length: > 0 })
            .Select(r => new ArrStuck(r.Str("downloadId") ?? "", r.Int("artistId"), r.Int("albumId"), r.Str("title") ?? "", r.Str("outputPath")!))
            .DistinctBy(s => s.OutputPath)];

    /// <summary>The album as an item without files (for the rules), with its artist's folder.</summary>
    public async Task<ArrItem> AlbumAsync(int artistId, int albumId, CancellationToken ct = default)
    {
        var tags = await TagsAsync(ct);
        var artist = await GetAsync("artist/" + artistId, ct);
        var album = await GetAsync("album/" + albumId, ct);
        using var none = JsonDocument.Parse("{}");
        return Album(artist, album, [none.RootElement.Clone()], Array.Empty<int>().ToLookup(i => i), tags) with { Files = [] };
    }

    /// <summary>The album's releases with their tracks, the monitored one first; those with <paramref name="tracks"/> tracks only (0 = any).</summary>
    public async Task<IReadOnlyList<ArrRelease>> ReleasesAsync(int albumId, int tracks, CancellationToken ct = default)
    {
        var result = new List<ArrRelease>();
        foreach (var r in (await GetAsync("album/" + albumId, ct)).Arr("releases").OrderByDescending(r => r.Bool("monitored")))
        {
            if (tracks > 0 && r.Int("trackCount") != tracks) continue;
            var list = (await GetAsync($"track?albumReleaseId={r.Int("id")}", ct)).Items()
                .OrderBy(t => t.Int("mediumNumber")).ThenBy(t => t.Int("absoluteTrackNumber")).Select(t => (t.Int("id"), t.Dbl("duration") / 1000)).ToList();
            result.Add(new ArrRelease(r.Int("id"), r.Bool("monitored"), list));
        }
        return result;
    }

    /// <summary>
    /// Tells Lidarr which track each file is (command ManualImport): a rescan alone forgets converted files (tried on
    /// Lidarr 3.1.6). <paramref name="move"/>: Lidarr moves and names them; otherwise they stay where they are.
    /// </summary>
    public async Task<bool> ImportTracksAsync(string folder, int artistId, int albumId, int releaseId, IReadOnlyDictionary<string, (IReadOnlyList<int> Tracks, string? Known)> files,
        bool move, string? downloadId = null, CancellationToken ct = default)
    {
        var seen = (await GetAsync($"manualimport?folder={Uri.EscapeDataString(folder)}&artistId={artistId}&filterExistingFiles=false&replaceExistingFiles=true", ct)).Items().ToList();
        var give = new JsonArray();
        foreach (var f in seen)
        {
            if (f.Str("path") is not { } path || !files.TryGetValue(path, out var to) || to.Tracks.Count == 0) continue;
            var o = new JsonObject
            {
                ["path"] = path, ["artistId"] = artistId, ["albumId"] = albumId, ["albumReleaseId"] = releaseId,
                ["trackIds"] = new JsonArray([.. to.Tracks.Select(t => (JsonNode)t)]),
                // the quality it was imported with: otherwise Lidarr would look for the album again
                ["quality"] = (to.Known is { } k ? JsonNode.Parse(k)?["quality"]?.DeepClone() : null) ?? JsonNode.Parse(f.Obj("quality").ValueKind == JsonValueKind.Object ? f.Obj("quality").GetRawText() : "null"),
                ["indexerFlags"] = 0, ["disableReleaseSwitching"] = false,
            };
            if (downloadId is { Length: > 0 }) o["downloadId"] = downloadId;
            give.Add(o);
        }
        if (give.Count < files.Count) return false;
        return await CommandAsync(new JsonObject { ["name"] = "ManualImport", ["importMode"] = move ? "move" : "auto", ["replaceExistingFiles"] = true, ["files"] = give },
            TimeSpan.FromMinutes(10), ct);
    }

    // ---------------------------------------------------------------- webhook

    public const string HookHeader = "X-KnA-Key";

    /// <summary>
    /// Adds KnA's webhook to the *arr (Settings → Connect), or updates the one KnA made before: only imports and upgrades,
    /// the key in a header. The *arr tries the address first; its refusal comes back as the message.
    /// </summary>
    public async Task AddWebhookAsync(string url, string key, CancellationToken ct = default)
    {
        var mine = (await GetAsync("notification", ct)).Items().FirstOrDefault(n => n.Str("implementation") == "Webhook" && n.Str("name") == "KnA");
        var known = mine.ValueKind == JsonValueKind.Object;
        var from = known ? mine : (await GetAsync("notification/schema", ct)).Items().FirstOrDefault(n => n.Str("implementation") == "Webhook");
        if (from.ValueKind != JsonValueKind.Object) throw new ArrException(L.T("This {0} has no webhook connection.", Kind));
        var n = JsonNode.Parse(from.GetRawText())!.AsObject();
        n["name"] = "KnA";
        n.Remove("presets");
        foreach (var on in Kind == ArrKind.Lidarr ? new[] { "onReleaseImport", "onUpgrade", "onImportFailure" } : ["onDownload", "onUpgrade"]) n[on] = true;
        foreach (var f in n["fields"]!.AsArray().OfType<JsonObject>())
            switch ((string?)f["name"])
            {
                case "url": f["value"] = url; break;
                case "method": f["value"] = 1; break;
                case "headers": f["value"] = new JsonArray(new JsonObject { ["key"] = HookHeader, ["value"] = key }); break;
            }
        await SendAsync(known ? HttpMethod.Put : HttpMethod.Post, known ? "notification/" + mine.Int("id") : "notification", n, ct);
    }

}

/// <summary>A file the *arr imported: its item, its path as the *arr names it.</summary>
public sealed record ArrImport(int ItemId, string Path, DateTimeOffset Date, bool Upgrade);

/// <summary>What a webhook call says: <c>eventType</c> "Test", "Download" (an import)…, the item and the files.</summary>
public sealed record ArrHook(string EventType, int ItemId, IReadOnlyList<string> Paths, bool Upgrade)
{
    public static ArrHook? Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || e.Str("eventType") is not { } type) return null;
        var item = new[] { "movie", "series", "artist" }.Select(n => e.Obj(n)).FirstOrDefault(o => o.ValueKind == JsonValueKind.Object);
        var paths = new[] { "movieFile", "episodeFile" }.Select(n => e.Obj(n).Str("path"))
            .Concat(e.Arr("episodeFiles").Concat(e.Arr("trackFiles")).Select(f => f.Str("path"))).OfType<string>().Distinct().ToList();
        return new ArrHook(type, item.Int("id"), paths, e.Bool("isUpgrade"));
    }
}

public static class ArrNames
{
    /// <summary>One name per codec: "x264", "AVC", "h264" are "h264".</summary>
    public static string? VideoCodec(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "x264" or "h264" or "h.264" or "avc" => "h264",
        "x265" or "h265" or "h.265" or "hevc" => "hevc",
        "mpeg2" or "mpeg2video" or "mpeg-2" => "mpeg2",
        "vc1" or "vc-1" or "wmv3" => "vc1",
        "xvid" or "divx" or "mpeg4" => "mpeg4",
        var o => o,
    };
}

/// <summary>Reading JSON that may lack anything: a missing or null field is just absent.</summary>
internal static class ArrJson
{
    public static JsonElement Obj(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
    public static string? Str(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static double Dbl(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    public static bool Bool(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    public static int Int(this JsonElement e, string n) => (int)e.Dbl(n);
    public static long Long(this JsonElement e, string n) => (long)e.Dbl(n);
    public static DateTimeOffset Date(this JsonElement e, string n) =>
        DateTimeOffset.TryParse(e.Str(n), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : default;
    public static IEnumerable<JsonElement> Items(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    public static IEnumerable<JsonElement> Arr(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) ? v.Items() : [];
    public static List<string> Strings(this JsonElement e, string n) => [.. e.Arr(n).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)];
}
