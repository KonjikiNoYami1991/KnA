using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>How KnA signs in to a Subsonic server.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubsonicAuth>))]
public enum SubsonicAuth
{
    /// <summary>User and password: sent as the API's token + salt (md5(password + salt), API 1.13.0+), never in clear.</summary>
    Password,
    /// <summary>OpenSubsonic's "apiKeyAuthentication" extension: <c>apiKey=…</c> alone, no user.</summary>
    ApiKey,
}

/// <summary>
/// A library exposed through the Subsonic / OpenSubsonic API (Navidrome, gonic, Airsonic-Advanced, Ampache, LMS…).
/// The password or API key is in the system's keychain on the desktop; on the server it is kept in the server's own
/// settings (<see cref="Secret"/>) and never sent to browsers.
/// </summary>
public sealed record SubsonicAccount
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    /// <summary>The name shown in KnA ("Navidrome at home"); empty = the address.</summary>
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string User { get; init; } = "";
    public SubsonicAuth Auth { get; init; } = SubsonicAuth.Password;
    /// <summary>The password or API key, only where there is no keychain (the KnA server's settings).</summary>
    public string? Secret { get; init; }
    /// <summary>
    /// The library's music folder as KnA sees it (a mounted share, a Docker volume…), to write results back next to the
    /// originals; empty = results are only downloaded.
    /// </summary>
    public string? WriteFolder { get; init; }
    /// <summary>The library's music folder over SFTP / SMB, when KnA cannot mount it (used instead of <see cref="WriteFolder"/>).</summary>
    public SubsonicRemote? Remote { get; init; }

    /// <summary>Without any password or key (as browsers and other accounts see it).</summary>
    public SubsonicAccount WithoutSecrets() => this with { Secret = null, Remote = Remote is null ? null : Remote with { Secret = null, Key = null } };

    /// <summary>Whether results can be written back: a folder of this machine or an SFTP / SMB folder is set.</summary>
    [JsonIgnore] public bool CanWriteBack => !string.IsNullOrWhiteSpace(WriteFolder) || Remote is { Host.Length: > 0 };

    [JsonIgnore] public string Display => Name.Length > 0 ? Name : Url;

    /// <summary>The keychain entry of this account.</summary>
    [JsonIgnore] public string KeychainKey => KnA.Core.Remote.SecretStores.Key("subsonic:" + Url.TrimEnd('/'), Auth == SubsonicAuth.ApiKey ? "apikey" : User);
}

/// <summary>An error the server answered with (the API's error codes, OpenSubsonic's included).</summary>
public sealed class SubsonicException(int code, string message, string? helpUrl = null) : Exception(message)
{
    /// <summary>The API's error code; -1 = not a Subsonic answer (network, HTTP, not JSON).</summary>
    public int Code { get; } = code;
    public string? HelpUrl { get; } = helpUrl;
}

/// <summary>What the server says of itself in every answer (OpenSubsonic adds type, serverVersion, openSubsonic).</summary>
public sealed record SubsonicServer(string ApiVersion, string? Type, string? ServerVersion, bool OpenSubsonic);

/// <summary>An entry of <c>getOpenSubsonicExtensions</c>.</summary>
public sealed record SubsonicExtension(string Name, IReadOnlyList<int> Versions);

/// <summary>
/// A client of the Subsonic REST API with JSON answers (<c>f=json</c>). Checked against the Subsonic API page
/// (subsonic.org/pages/api.jsp: parameters u, p, t, s, v, c, f; token = md5(password + salt) since 1.13.0; error codes)
/// and the OpenSubsonic docs (opensubsonic.github.io: response fields, getOpenSubsonicExtensions, apiKeyAuthentication
/// with errors 42–44), 2026-12-09. With a password it signs in with token + salt; a server that refuses tokens (error
/// 41, LDAP users; 42) or speaks an API older than 1.13.0 gets the password hex-encoded ("enc:"), by itself.
/// </summary>
public sealed partial class SubsonicClient
{
    public const string ClientName = "KnA";
    /// <summary>The newest API version of the Subsonic page (1.16.1, Subsonic 6.1.4).</summary>
    public const string DefaultVersion = "1.16.1";

    private readonly HttpClient _http;
    private readonly SubsonicAuth _auth;
    private readonly string _user, _secret;
    private string _version = DefaultVersion;
    private bool _hexPassword;

    public Uri BaseUri { get; }
    /// <summary>The last server identity seen.</summary>
    public SubsonicServer? Server { get; private set; }
    /// <summary>How the password went in the end: "token" or "hex" (or "apikey").</summary>
    public string AuthUsed => _auth == SubsonicAuth.ApiKey ? "apikey" : _hexPassword ? "hex" : "token";

    public SubsonicClient(HttpClient http, string url, SubsonicAuth auth, string user, string secret)
    {
        _http = http;
        BaseUri = NormalizeUrl(url);
        _auth = auth;
        _user = user.Trim();
        _secret = secret;
    }

    /// <summary>"192.168.1.10:4533", "music.example.com", "https://…/rest" → the server's base address, ending in "/".</summary>
    public static Uri NormalizeUrl(string url)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0) throw new SubsonicException(-1, L.T("Enter the address of the Subsonic server."));
        if (!u.Contains("://", StringComparison.Ordinal))
            u = (Remote.KnaClient.IsLocalHost(u.Split('/')[0].Split(':')[0]) ? "http://" : "https://") + u;
        u = u.TrimEnd('/');
        if (u.EndsWith("/rest", StringComparison.OrdinalIgnoreCase)) u = u[..^5];
        if (!Uri.TryCreate(u + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new SubsonicException(-1, L.T("\"{0}\" is not a valid address (e.g. 192.168.1.10:4533 or https://music.example.com).", url));
        return uri;
    }

    /// <summary>md5(password + salt) in lowercase hex, as the API wants it.</summary>
    public static string Token(string password, string salt) =>
        Convert.ToHexStringLower(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(password + salt)));

    /// <summary>The address of a call, with the authentication parameters.</summary>
    public Uri Address(string method, IEnumerable<KeyValuePair<string, string>>? args = null, bool authenticate = true)
    {
        var q = new List<KeyValuePair<string, string>>();
        if (authenticate)
        {
            if (_auth == SubsonicAuth.ApiKey) q.Add(new("apiKey", _secret));
            else
            {
                q.Add(new("u", _user));
                if (_hexPassword) q.Add(new("p", "enc:" + Convert.ToHexStringLower(System.Text.Encoding.UTF8.GetBytes(_secret))));
                else
                {
                    var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
                    q.Add(new("t", Token(_secret, salt)));
                    q.Add(new("s", salt));
                }
            }
        }
        q.Add(new("v", _version));
        q.Add(new("c", ClientName));
        q.Add(new("f", "json"));
        if (args is not null) q.AddRange(args);
        var query = string.Join("&", q.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        return new Uri(BaseUri, "rest/" + method + "?" + query);
    }

    /// <summary>Calls a method and returns the inside of "subsonic-response"; an error answer throws <see cref="SubsonicException"/>.</summary>
    public async Task<JsonElement> CallAsync(string method, IEnumerable<KeyValuePair<string, string>>? args = null, CancellationToken ct = default, bool authenticate = true)
    {
        var list = args?.ToList();
        for (var attempt = 0; ; attempt++)
        {
            try { return await SendAsync(method, list, authenticate, ct); }
            catch (SubsonicException ex) when (attempt < 2 && _auth == SubsonicAuth.Password && authenticate && Fallback(ex)) { }
        }
    }

    /// <summary>Whether a refusal is worth one more try in another way (the way is then kept for the next calls).</summary>
    private bool Fallback(SubsonicException ex)
    {
        // 41: token authentication not supported for LDAP users; 42 (OpenSubsonic): mechanism not supported.
        if (ex.Code is 41 or 42 && !_hexPassword) { _hexPassword = true; return true; }
        // 30: the server's API is older than ours: speak its version (and before 1.13.0 there are no tokens).
        if (ex.Code == 30 && Server?.ApiVersion is { Length: > 0 } sv && sv != _version)
        {
            _version = sv;
            if (Version.TryParse(sv, out var v) && v < new Version(1, 13, 0)) _hexPassword = true;
            return true;
        }
        return false;
    }

    private async Task<JsonElement> SendAsync(string method, List<KeyValuePair<string, string>>? args, bool authenticate, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await _http.GetAsync(Address(method, args, authenticate), ct); }
        catch (HttpRequestException ex) { throw new SubsonicException(-1, L.T("The server cannot be reached: {0}", ex.Message)); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SubsonicException(-1, L.T("The server did not answer in time.")); }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(body);
                root = doc.RootElement.TryGetProperty("subsonic-response", out var r) ? r.Clone() : default;
            }
            catch (JsonException) { root = default; }
            if (root.ValueKind != JsonValueKind.Object)
                throw new SubsonicException(-1, response.IsSuccessStatusCode
                    ? L.T("This address does not answer as a Subsonic server (wrong address or port?).")
                    : L.T("The server answered HTTP {0}: not a Subsonic answer (wrong address?).", (int)response.StatusCode));
            Server = new SubsonicServer(Str(root, "version") ?? "", Str(root, "type"), Str(root, "serverVersion"),
                root.TryGetProperty("openSubsonic", out var os) && os.ValueKind == JsonValueKind.True);
            if (Str(root, "status") == "ok") return root;
            var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
            var message = error.ValueKind == JsonValueKind.Object ? Str(error, "message") : null;
            throw new SubsonicException(code, Explain(code, message), error.ValueKind == JsonValueKind.Object ? Str(error, "helpUrl") : null);
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Number ? v.GetRawText() : null : null;

    /// <summary>The API's error codes said plainly (with the server's own words after them).</summary>
    public static string Explain(int code, string? serverMessage)
    {
        var text = code switch
        {
            10 => L.T("A required parameter is missing."),
            20 => L.T("The server speaks a newer API: KnA must be updated."),
            30 => L.T("The server speaks an older API than KnA: the server must be updated."),
            40 => L.T("Wrong user name or password."),
            41 => L.T("The server does not accept tokens for this user (LDAP)."),
            42 => L.T("The server does not accept this way of signing in."),
            43 => L.T("Conflicting ways of signing in were sent."),
            44 => L.T("Invalid API key."),
            50 => L.T("This user may not do that on the server."),
            60 => L.T("The Subsonic server's trial period is over."),
            70 => L.T("Not found on the server."),
            _ => L.T("The server answered with an error."),
        };
        return string.IsNullOrWhiteSpace(serverMessage) ? text : $"{text} ({serverMessage.Trim()})";
    }

    /// <summary><c>ping</c>: checks the address and the credentials.</summary>
    public async Task<SubsonicServer> PingAsync(CancellationToken ct = default)
    {
        await CallAsync("ping", ct: ct);
        return Server!;
    }

    /// <summary>
    /// <c>getOpenSubsonicExtensions</c> (public on OpenSubsonic servers, so asked without credentials); null when the
    /// server is not an OpenSubsonic one (error, 404 or no list).
    /// </summary>
    public async Task<IReadOnlyList<SubsonicExtension>?> ExtensionsAsync(CancellationToken ct = default)
    {
        JsonElement r;
        try { r = await CallAsync("getOpenSubsonicExtensions", ct: ct, authenticate: false); }
        catch (SubsonicException) { return null; }
        if (!r.TryGetProperty("openSubsonicExtensions", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        return list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out _))
            .Select(x => new SubsonicExtension(x.GetProperty("name").GetString() ?? "",
                x.TryGetProperty("versions", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Number).Select(n => n.GetInt32()).ToList() : []))
            .Where(x => x.Name.Length > 0).ToList();
    }
}

/// <summary>The result of the test button: whether KnA can sign in, and what the server is and supports.</summary>
public sealed record SubsonicCheckResult(bool Ok, string Message, SubsonicServer? Server, IReadOnlyList<SubsonicExtension>? Extensions,
    string? AuthUsed, IReadOnlyList<string> Notes);

public static class SubsonicCheck
{
    /// <summary>The extension of OpenSubsonic's API keys.</summary>
    public const string ApiKeyExtension = "apiKeyAuthentication";

    /// <summary>Signs in (ping) and reads the extensions; says plainly what works and what does not.</summary>
    public static async Task<SubsonicCheckResult> TestAsync(HttpClient http, SubsonicAccount account, string? secret, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(secret))
            return new(false, account.Auth == SubsonicAuth.ApiKey ? L.T("Enter the API key.") : L.T("Enter the user name and the password."), null, null, null, []);
        if (account.Auth == SubsonicAuth.Password && string.IsNullOrWhiteSpace(account.User))
            return new(false, L.T("Enter the user name and the password."), null, null, null, []);
        SubsonicClient client;
        try { client = new SubsonicClient(http, account.Url, account.Auth, account.User, secret); }
        catch (SubsonicException ex) { return new(false, ex.Message, null, null, null, []); }

        var extensions = await client.ExtensionsAsync(ct);
        var notes = new List<string>();
        if (Remote.KnaClient.IsInsecure(client.BaseUri))
            notes.Add(L.T("Plain HTTP outside the local network: the music and the sign-in travel readable. Use the server's HTTPS address."));
        bool apiKeys = extensions?.Any(e => e.Name == ApiKeyExtension) == true;
        if (account.Auth == SubsonicAuth.ApiKey && extensions is not null && !apiKeys)
            notes.Add(L.T("The server does not list API keys among its extensions: sign in with user and password."));
        try
        {
            var server = await client.PingAsync(ct);
            if (client.AuthUsed == "hex")
                notes.Add(L.T("The server does not accept tokens: the password is sent hex-encoded (not encrypted) — use HTTPS."));
            if (account.Auth == SubsonicAuth.Password && apiKeys)
                notes.Add(L.T("The server also accepts API keys: one can be used instead of the password."));
            var name = server.Type is { Length: > 0 } t ? t + (server.ServerVersion is { Length: > 0 } v ? " " + v : "") : "Subsonic";
            var message = L.T("Connected to {0} (API {1}).", name, server.ApiVersion)
                + " " + (server.OpenSubsonic
                    ? L.T("OpenSubsonic: {0} extensions.", extensions?.Count ?? 0)
                    : L.T("Classic Subsonic API (no OpenSubsonic extensions)."));
            return new(true, message, server, extensions, client.AuthUsed, notes);
        }
        catch (SubsonicException ex)
        {
            return new(false, ex.Message, client.Server is { ApiVersion.Length: > 0 } s ? s : null, extensions, null, notes);
        }
    }
}

/// <summary>Subsonic accounts kept on a KnA server: passwords stay there, browsers send them only when they change.</summary>
public static class SubsonicAccounts
{
    /// <summary>The accounts as sent to a browser: without the password or key, with whether one is kept.</summary>
    public static IEnumerable<object> Public(IEnumerable<SubsonicAccount> accounts) =>
        accounts.Select(a => new { a.Id, a.Name, a.Url, a.User, a.Auth, a.WriteFolder, Remote = a.Remote is null ? null : a.Remote with { Secret = null, Key = null },
            HasSecret = !string.IsNullOrEmpty(a.Secret), HasRemoteSecret = !string.IsNullOrEmpty(a.Remote?.Secret), HasRemoteKey = !string.IsNullOrEmpty(a.Remote?.Key) });

    /// <summary>
    /// The list a browser saved, with the kept passwords: an empty one keeps the stored password of the same account
    /// (by id, and only while address, user and kind of sign-in are the same), "-" removes it.
    /// </summary>
    public static List<SubsonicAccount> Merge(IReadOnlyList<SubsonicAccount> stored, IEnumerable<SubsonicAccount> incoming) =>
        incoming.Where(a => !string.IsNullOrWhiteSpace(a.Url)).Select(a =>
        {
            var old = stored.FirstOrDefault(o => o.Id == a.Id);
            var same = old is not null && old.Url == a.Url && old.User == a.User && old.Auth == a.Auth;
            var secret = a.Secret switch { null or "" => same ? old!.Secret : null, "-" => null, var s => s };
            return a with
            {
                Name = a.Name.Trim(), Url = a.Url.Trim(), User = a.User.Trim(), Secret = secret,
                WriteFolder = string.IsNullOrWhiteSpace(a.WriteFolder) ? null : a.WriteFolder.Trim(), Remote = MergeRemote(old?.Remote, a.Remote),
            };
        }).GroupBy(a => a.Id).Select(g => g.First()).ToList();

    /// <summary>The SFTP / SMB folder saved: its password and SSH key kept while host, port, user and kind are the same ("-" removes
    /// them). A new key comes with its own passphrase. A key file's path is dropped: nobody makes the server sign in with a file of its own.</summary>
    public static SubsonicRemote? MergeRemote(SubsonicRemote? old, SubsonicRemote? incoming)
    {
        if (incoming is null || string.IsNullOrWhiteSpace(incoming.Host)) return null;
        var same = old is not null && old.Kind == incoming.Kind && old.Host == incoming.Host.Trim() && old.EffectivePort == incoming.EffectivePort && old.User == incoming.User.Trim();
        var key = incoming.Kind != SubsonicRemoteKind.Sftp ? null : incoming.Key switch { null or "" => same ? old!.Key : null, "-" => null, var k => k.Trim() };
        // a password is not a passphrase: the saved one stays only with the same way of signing in
        var secret = incoming.Secret switch { null or "" => same && old!.Key == key ? old.Secret : null, "-" => null, var x => x };
        return incoming with { Key = key, KeyFile = null, Host = incoming.Host.Trim(), User = incoming.User.Trim(), Share = incoming.Share?.Trim(), Folder = incoming.Folder.Trim(), Secret = secret };
    }

    /// <summary>The SFTP / SMB folder to test, with the password and key typed, else the stored ones of the same folder.</summary>
    public static SubsonicRemote? RemoteFor(IReadOnlyList<SubsonicAccount> stored, SubsonicAccount account) =>
        MergeRemote(stored.FirstOrDefault(o => o.Id == account.Id)?.Remote, account.Remote);

    /// <summary>
    /// The shared list with a promoted user's own libraries added: one already there (same id, or same address, user
    /// and kind of sign-in) is not added twice.
    /// </summary>
    public static List<SubsonicAccount> Adopt(IReadOnlyList<SubsonicAccount> shared, IEnumerable<SubsonicAccount> own)
    {
        var result = shared.ToList();
        foreach (var a in own)
            if (!result.Any(o => o.Id == a.Id || (Same(o.Url, a.Url) && o.User == a.User && o.Auth == a.Auth)))
                result.Add(a);
        return result;

        static bool Same(string x, string y) => string.Equals(x.TrimEnd('/'), y.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The password to test with: the one typed, else the stored one of the same account.</summary>
    public static string? SecretFor(IReadOnlyList<SubsonicAccount> stored, SubsonicAccount account) =>
        account.Secret is { Length: > 0 } s && s != "-" ? s
        : stored.FirstOrDefault(o => o.Id == account.Id && o.Url == account.Url && o.User == account.User && o.Auth == account.Auth)?.Secret;
}

/// <summary>
/// Which Subsonic servers a KnA server may contact for its users: an address a user typed would otherwise let them
/// reach anything the server reaches (SSRF). Administrators' libraries are not limited.
/// </summary>
public static class SubsonicAccess
{
    /// <summary>"music.example.com", "192.168.1.20:4533", "*.example.com" (any subdomain), one per entry.</summary>
    public static bool Allowed(string url, IEnumerable<string> rules)
    {
        Uri uri;
        try { uri = SubsonicClient.NormalizeUrl(url); }
        catch (SubsonicException) { return false; }
        foreach (var raw in rules)
        {
            var rule = raw.Trim().ToLowerInvariant();
            if (rule.Contains("://", StringComparison.Ordinal)) rule = rule[(rule.IndexOf("://", StringComparison.Ordinal) + 3)..];
            rule = rule.TrimEnd('/');
            if (rule.Length == 0) continue;
            int? port = null;
            var colon = rule.LastIndexOf(':');
            if (colon > 0 && !rule.EndsWith(']') && int.TryParse(rule[(colon + 1)..], out var p)) { port = p; rule = rule[..colon]; }
            if (port is { } pp && pp != uri.Port) continue;
            var host = uri.Host.ToLowerInvariant();
            if (rule.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(rule[1..], StringComparison.Ordinal) : host == rule.Trim('[', ']')) return true;
        }
        return false;
    }
}

