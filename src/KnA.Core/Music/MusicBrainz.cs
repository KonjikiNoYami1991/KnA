using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>A track of a MusicBrainz release (the recording is the song; the track is its place on this release).</summary>
public sealed record MbTrack(string Id, string RecordingId, int Disc, int Position, string Number, string Title, string Artist,
    IReadOnlyList<string> ArtistIds, double Seconds);

/// <summary>A medium of a release (a CD, a vinyl side pair, a digital medium…).</summary>
public sealed record MbMedium(int Position, string? Format, string? Title, IReadOnlyList<MbTrack> Tracks);

/// <summary>A MusicBrainz release as KnA uses it: what is shown to pick it and what is written into the tags.</summary>
public sealed record MbRelease(string Id, string Title, string Artist, IReadOnlyList<string> ArtistIds)
{
    public string? Date { get; init; }
    public string? Country { get; init; }
    public string? Status { get; init; }
    public string? Barcode { get; init; }
    public string? ReleaseGroupId { get; init; }
    public string? PrimaryType { get; init; }
    public IReadOnlyList<string> SecondaryTypes { get; init; } = [];
    public string? Label { get; init; }
    public string? CatalogNumber { get; init; }
    public string? Disambiguation { get; init; }
    /// <summary>The Cover Art Archive has a front image for it ("cover-art-archive": {"front": true}).</summary>
    public bool HasFront { get; init; }
    /// <summary>The search's own score (0–100); 0 for a release read by its id.</summary>
    public int SearchScore { get; init; }
    /// <summary>Tracks in all (from a search: the media's counts, before the tracks themselves are read).</summary>
    public int TrackCount { get; init; }
    public IReadOnlyList<MbMedium> Media { get; init; } = [];

    public IEnumerable<MbTrack> Tracks => Media.SelectMany(m => m.Tracks);
    public bool IsVariousArtists => ArtistIds.Contains(MusicBrainzClient.VariousArtists);
    public string Formats => string.Join(" + ", Media.GroupBy(m => m.Format ?? "?").Select(g => (g.Count() > 1 ? g.Count() + "×" : "") + g.Key));
}

public sealed class MusicBrainzException(string message) : Exception(message);

/// <summary>
/// The MusicBrainz web service (musicbrainz.org/ws/2, JSON). Its rules, checked on musicbrainz.org/doc/MusicBrainz_API
/// and …/Rate_Limiting on 2026-12-19: a meaningful User-Agent with a way to contact the maintainers, at most one request
/// per second on average from one address (otherwise every request gets 503 until the rate drops), free for
/// non-commercial use with no key. So every request of this process goes through one gate, a second apart, and a 503
/// is waited out and tried again before it is reported.
/// </summary>
public sealed class MusicBrainzClient(HttpClient http, string? baseUrl = null)
{
    public const string VariousArtists = "89ad4ac3-39f7-470e-963a-56509c546377";
    public static string UserAgent => $"KnA/{Queue.AppInfo.Version} ( https://github.com/{Tools.AppUpdater.Repository} )";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _next = DateTime.MinValue;
    /// <summary>Time between two requests (tests make it zero).</summary>
    public static TimeSpan Spacing { get; set; } = TimeSpan.FromSeconds(1.1);

    private readonly string _base = (baseUrl ?? "https://musicbrainz.org/ws/2/").TrimEnd('/') + "/";

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            await Gate.WaitAsync(ct);
            try
            {
                var wait = _next - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                _next = DateTime.UtcNow + Spacing;
            }
            finally { Gate.Release(); }
            using var req = new HttpRequestMessage(HttpMethod.Get, _base + path + (path.Contains('?') ? "&" : "?") + "fmt=json");
            req.Headers.UserAgent.ParseAdd(UserAgent);
            req.Headers.Accept.ParseAdd("application/json");
            HttpResponseMessage res;
            try { res = await http.SendAsync(req, ct); }
            catch (HttpRequestException ex) { throw new MusicBrainzException(L.T("MusicBrainz cannot be reached: {0}", ex.Message)); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new MusicBrainzException(L.T("MusicBrainz did not answer in time.")); }
            using (res)
            {
                if (res.StatusCode == HttpStatusCode.ServiceUnavailable && attempt < 3)
                {
                    await Task.Delay(Spacing * (2 << attempt), ct);
                    continue;
                }
                if (res.StatusCode == HttpStatusCode.NotFound) throw new MusicBrainzException(L.T("MusicBrainz does not know this release."));
                if (!res.IsSuccessStatusCode) throw new MusicBrainzException(L.T("MusicBrainz answered {0}.", (int)res.StatusCode + " " + res.ReasonPhrase));
                var text = await res.Content.ReadAsStringAsync(ct);
                try { return JsonDocument.Parse(text).RootElement.Clone(); }
                catch (JsonException) { throw new MusicBrainzException(L.T("MusicBrainz sent an answer KnA cannot read.")); }
            }
        }
    }

    /// <summary>A Lucene phrase: quotes and backslashes escaped (musicbrainz.org/doc/MusicBrainz_API/Search).</summary>
    public static string Phrase(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Releases by album title and artist (the artist dropped when nothing is found with it).</summary>
    public async Task<IReadOnlyList<MbRelease>> SearchAsync(string album, string? artist, int limit = 10, CancellationToken ct = default)
    {
        var query = "release:" + Phrase(album) + (artist is { Length: > 0 } a ? " AND artist:" + Phrase(a) : "");
        var found = await SearchQueryAsync(query, limit, ct);
        if (found.Count == 0 && artist is { Length: > 0 }) found = await SearchQueryAsync("release:" + Phrase(album), limit, ct);
        return found;
    }

    private async Task<IReadOnlyList<MbRelease>> SearchQueryAsync(string query, int limit, CancellationToken ct)
    {
        var r = await GetAsync($"release?query={Uri.EscapeDataString(query)}&limit={Math.Clamp(limit, 1, 100)}", ct);
        return r.TryGetProperty("releases", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(Release).ToList() : [];
    }

    /// <summary>The releases a recording is on (browse <c>release?recording=</c>), for a fingerprint's recording.</summary>
    public async Task<IReadOnlyList<MbRelease>> ReleasesOfRecordingAsync(string recordingId, CancellationToken ct = default)
    {
        var r = await GetAsync($"release?recording={Uri.EscapeDataString(recordingId)}&limit=50", ct);
        return r.TryGetProperty("releases", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(Release).ToList() : [];
    }

    /// <summary>A release with its media and tracks (<c>inc=recordings+artist-credits+release-groups+labels</c>).</summary>
    public async Task<MbRelease> ReleaseAsync(string id, CancellationToken ct = default) =>
        Release(await GetAsync($"release/{Uri.EscapeDataString(id)}?inc=recordings+artist-credits+release-groups+labels", ct));

    // ------------------------------------------------------------------ reading the JSON

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static int Int(JsonElement e, string name) =>
        !e.TryGetProperty(name, out var v) ? 0
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i
        : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var j) ? j : 0;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    /// <summary>An artist credit as printed ("A feat. B") and its artists' ids.</summary>
    private static (string Name, List<string> Ids) Credit(JsonElement e)
    {
        var sb = new StringBuilder();
        var ids = new List<string>();
        foreach (var c in Array(e, "artist-credit"))
        {
            sb.Append(Str(c, "name") ?? (c.TryGetProperty("artist", out var a) ? Str(a, "name") : null)).Append(Str(c, "joinphrase") ?? "");
            if (c.TryGetProperty("artist", out var art) && Str(art, "id") is { } id) ids.Add(id);
        }
        return (sb.ToString(), ids);
    }

    private static MbRelease Release(JsonElement r)
    {
        var (artist, ids) = Credit(r);
        var media = new List<MbMedium>();
        int count = Int(r, "track-count");
        foreach (var m in Array(r, "media"))
        {
            int disc = Int(m, "position");
            if (disc == 0) disc = media.Count + 1;
            var tracks = new List<MbTrack>();
            foreach (var t in Array(m, "tracks"))
            {
                var (tArtist, tIds) = Credit(t);
                if (tArtist.Length == 0 && t.TryGetProperty("recording", out var rec0)) (tArtist, tIds) = Credit(rec0);
                string recording = t.TryGetProperty("recording", out var rec) ? Str(rec, "id") ?? "" : "";
                int ms = Int(t, "length");
                if (ms == 0 && t.TryGetProperty("recording", out var rec2)) ms = Int(rec2, "length");
                tracks.Add(new MbTrack(Str(t, "id") ?? "", recording, disc, Int(t, "position"), Str(t, "number") ?? Int(t, "position").ToString(CultureInfo.InvariantCulture),
                    Str(t, "title") ?? "", tArtist.Length > 0 ? tArtist : artist, tIds.Count > 0 ? tIds : ids, ms / 1000.0));
            }
            media.Add(new MbMedium(disc, Str(m, "format"), Str(m, "title"), tracks));
        }
        if (count == 0) count = Array(r, "media").Sum(m => Int(m, "track-count"));
        var group = r.TryGetProperty("release-group", out var g) ? g : default;
        var label = Array(r, "label-info").FirstOrDefault();
        return new MbRelease(Str(r, "id") ?? "", Str(r, "title") ?? "", artist, ids)
        {
            Date = Str(r, "date"),
            Country = Str(r, "country"),
            Status = Str(r, "status"),
            Barcode = Str(r, "barcode"),
            Disambiguation = Str(r, "disambiguation"),
            HasFront = r.TryGetProperty("cover-art-archive", out var caa) && caa.ValueKind == JsonValueKind.Object
                && caa.TryGetProperty("front", out var front) && front.ValueKind == JsonValueKind.True,
            ReleaseGroupId = group.ValueKind == JsonValueKind.Object ? Str(group, "id") : null,
            PrimaryType = group.ValueKind == JsonValueKind.Object ? Str(group, "primary-type") : null,
            SecondaryTypes = group.ValueKind == JsonValueKind.Object ? Array(group, "secondary-types").Select(s => s.GetString() ?? "").Where(s => s.Length > 0).ToList() : [],
            Label = label.ValueKind == JsonValueKind.Object && label.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.Object ? Str(l, "name") : null,
            CatalogNumber = label.ValueKind == JsonValueKind.Object ? Str(label, "catalog-number") : null,
            SearchScore = Int(r, "score"),
            TrackCount = count,
            Media = media,
        };
    }
}

/// <summary>
/// The Cover Art Archive (coverartarchive.org, documented on musicbrainz.org/doc/Cover_Art_Archive/API, checked
/// 2026-12-19): <c>/release/{mbid}/front-1200</c> redirects (307) to the front image at 1200 px, 404 when the release has
/// none; <c>/front</c> is the original. No key; no rate limit stated, 503 answered when one is hit.
/// </summary>
public sealed class CoverArtClient(HttpClient http, string? baseUrl = null)
{
    private readonly string _base = (baseUrl ?? "https://coverartarchive.org/").TrimEnd('/') + "/";

    /// <summary>The release's front image (1200 px, else the original), null when it has none.</summary>
    public async Task<byte[]?> FrontAsync(string releaseId, CancellationToken ct = default)
    {
        foreach (var name in new[] { "front-1200", "front" })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_base}release/{Uri.EscapeDataString(releaseId)}/{name}");
            req.Headers.UserAgent.ParseAdd(MusicBrainzClient.UserAgent);
            try
            {
                using var res = await http.SendAsync(req, ct);
                if (res.StatusCode == HttpStatusCode.NotFound) continue;
                if (!res.IsSuccessStatusCode) throw new MusicBrainzException(L.T("The Cover Art Archive answered {0}.", (int)res.StatusCode + " " + res.ReasonPhrase));
                var bytes = await res.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length > 0 && (res.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) ?? true)) return bytes;
            }
            catch (HttpRequestException ex) { throw new MusicBrainzException(L.T("The Cover Art Archive cannot be reached: {0}", ex.Message)); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new MusicBrainzException(L.T("The Cover Art Archive did not answer in time.")); }
        }
        return null;
    }
}
