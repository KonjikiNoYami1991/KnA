using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using KnA.Core.Localization;
using KnA.Core.Processing;

namespace KnA.Core.Music;

public sealed class AcoustIdException(string message, int code = 0) : Exception(message)
{
    /// <summary>AcoustID's error code (21: the person's user key is needed, 4 / 5: a key not valid…), 0 when none.</summary>
    public int Code { get; } = code;
}

/// <summary>A recording AcoustID knows for a fingerprint, and how sure it is (0–1).</summary>
public sealed record AcoustIdMatch(double Score, string RecordingId, string? Title);

/// <summary>A link that ties the person's AcoustID account to KnA: they open the URL (or type the code) and approve.</summary>
public sealed record AcoustIdLink(string UserKey, string Code, string Url, DateTimeOffset? Expires);

/// <summary>
/// AcoustID's web service (acoustid.org/webservice, checked 2026-12-19): an application key ("client", registered by
/// whoever ships the application), at most 3 requests a second (429 / code 14 when exceeded), free for non-commercial
/// and open source use. From 1 January 2027 a lookup also needs the person's own user key, which KnA gets with the
/// link flow (<c>user/request_link</c>, approved at acoustid.org/link, <c>user/link_status</c>).
/// </summary>
public sealed class AcoustIdClient(HttpClient http, string clientKey, string? userKey = null, string? baseUrl = null)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _next = DateTime.MinValue;
    public static TimeSpan Spacing { get; set; } = TimeSpan.FromMilliseconds(350);
    private readonly string _base = (baseUrl ?? "https://api.acoustid.org/v2/").TrimEnd('/') + "/";

    /// <summary>
    /// The application key: the one in the settings, else $ACOUSTID_CLIENT_KEY, else the one the release was built with
    /// (the ACOUSTID_CLIENT_KEY secret of the release workflow); null when none.
    /// </summary>
    public static string? ClientKey(string? fromSettings) =>
        fromSettings is { Length: > 0 } s ? s.Trim()
        : Environment.GetEnvironmentVariable("ACOUSTID_CLIENT_KEY") is { Length: > 0 } e ? e.Trim()
        : typeof(AcoustIdClient).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AcoustIdClientKey")?.Value is { Length: > 0 } b ? b : null;

    private async Task<JsonElement> PostAsync(string path, Dictionary<string, string> form, CancellationToken ct)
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
            form["client"] = clientKey;
            form["format"] = "json";
            using var req = new HttpRequestMessage(HttpMethod.Post, _base + path) { Content = new FormUrlEncodedContent(form) };
            req.Headers.UserAgent.ParseAdd(MusicBrainzClient.UserAgent);
            HttpResponseMessage res;
            try { res = await http.SendAsync(req, ct); }
            catch (HttpRequestException ex) { throw new AcoustIdException(L.T("AcoustID cannot be reached: {0}", ex.Message)); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new AcoustIdException(L.T("AcoustID did not answer in time.")); }
            using (res)
            {
                var text = await res.Content.ReadAsStringAsync(ct);
                JsonElement root;
                try { root = JsonDocument.Parse(text).RootElement.Clone(); }
                catch (JsonException) { throw new AcoustIdException(L.T("AcoustID answered {0}.", (int)res.StatusCode + " " + res.ReasonPhrase)); }
                if (root.TryGetProperty("status", out var st) && st.GetString() == "ok") return root;
                int code = root.TryGetProperty("error", out var err) && err.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : 0;
                if ((res.StatusCode == HttpStatusCode.TooManyRequests || code == 14) && attempt < 3) { await Task.Delay(Spacing * (4 << attempt), ct); continue; }
                var message = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) ? m.GetString() : null;
                throw new AcoustIdException(code switch
                {
                    21 => L.T("AcoustID now asks for your own user key: link your AcoustID account in Fix the tags."),
                    4 => L.T("The AcoustID application key is not valid."),
                    6 => L.T("Your AcoustID user key is not valid any more: link your account again."),
                    _ => L.T("AcoustID answered {0}.", message ?? ((int)res.StatusCode).ToString(CultureInfo.InvariantCulture)),
                }, code);
            }
        }
    }

    /// <summary>The recordings that sound like the fingerprint, best first.</summary>
    public async Task<IReadOnlyList<AcoustIdMatch>> LookupAsync(string fingerprint, int duration, CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["duration"] = duration.ToString(CultureInfo.InvariantCulture), ["fingerprint"] = fingerprint, ["meta"] = "recordings+releasegroups+compress",
        };
        if (userKey is { Length: > 0 }) form["user"] = userKey;
        var r = await PostAsync("lookup", form, ct);
        var list = new List<AcoustIdMatch>();
        if (r.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            foreach (var res in results.EnumerateArray())
            {
                double score = res.TryGetProperty("score", out var s) && s.TryGetDouble(out var d) ? d : 0;
                if (res.TryGetProperty("recordings", out var recs) && recs.ValueKind == JsonValueKind.Array)
                    foreach (var rec in recs.EnumerateArray())
                        if (rec.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } rid)
                            list.Add(new AcoustIdMatch(score, rid, rec.TryGetProperty("title", out var t) ? t.GetString() : null));
            }
        return list.OrderByDescending(m => m.Score).ToList();
    }

    /// <summary>Starts linking the person's AcoustID account: the user key comes at once, usable once approved.</summary>
    public async Task<AcoustIdLink> RequestLinkAsync(string device, CancellationToken ct = default)
    {
        var r = await PostAsync("user/request_link", new() { ["device"] = device.Length > 100 ? device[..100] : device }, ct);
        var u = r.GetProperty("user");
        var link = u.GetProperty("link");
        return new AcoustIdLink(u.GetProperty("apikey").GetString() ?? "", link.GetProperty("code").GetString() ?? "", link.GetProperty("url").GetString() ?? "",
            link.TryGetProperty("expires", out var e) && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var x) ? x : null);
    }

    /// <summary>pending, approved, declined, expired, revoked or unknown.</summary>
    public async Task<string> LinkStatusAsync(string key, CancellationToken ct = default)
    {
        var r = await PostAsync("user/link_status", new() { ["user"] = key }, ct);
        return r.TryGetProperty("key", out var k) && k.TryGetProperty("state", out var s) ? s.GetString() ?? "unknown" : "unknown";
    }
}

/// <summary>
/// Chromaprint fingerprints: with fpcalc (bundled; <c>fpcalc -json</c>, the first 120 s as it does by default) or, when
/// it is missing, FFmpeg's <c>chromaprint</c> muxer when the build has it (base64 compressed fingerprint, algorithm 1 —
/// the same as fpcalc's default; ffmpeg.org/ffmpeg-formats.html#chromaprint).
/// </summary>
public static class Fingerprint
{
    public static async Task<(string Fingerprint, int Duration)?> ComputeAsync(string file, string? fpcalc, string? ffmpeg, double duration, CancellationToken ct = default)
    {
        if (fpcalc is not null)
        {
            var r = await ProcessRunner.RunAsync(fpcalc, ["-json", file], ct: ct);
            if (r.ExitCode == 0)
                try
                {
                    var j = JsonDocument.Parse(r.StdOut).RootElement;
                    var fp = j.GetProperty("fingerprint").GetString();
                    var d = j.TryGetProperty("duration", out var dd) && dd.TryGetDouble(out var dv) ? dv : duration;
                    if (fp is { Length: > 0 }) return (fp, (int)Math.Round(d));
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        if (ffmpeg is not null)
        {
            var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-t", "120", "-i", file, "-map", "0:a:0", "-f", "chromaprint", "-fp_format", "base64", "-"], ct: ct);
            var fp = r.StdOut.Trim();
            if (r.ExitCode == 0 && fp.Length > 0) return (fp, (int)Math.Round(duration));
        }
        return null;
    }
}
