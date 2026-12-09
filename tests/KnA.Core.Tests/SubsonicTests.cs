using System.Net;
using System.Text;
using System.Web;
using KnA.Core.Music;
using Xunit;

namespace KnA.Core.Tests;

public class SubsonicTests
{
    /// <summary>
    /// A fake Subsonic server: one user "anna" / "sesame", optionally an API key, an LDAP user (no tokens) or an old API.
    /// Answers as the docs show (subsonic.org api.jsp, opensubsonic.github.io).
    /// </summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public bool OpenSubsonic = true, Ldap, Html;
        public string ApiVersion = "1.16.1";
        public string? ApiKey;
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            if (Html) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>router</html>") });
            var q = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var method = request.RequestUri.AbsolutePath.Split('/').Last();
            if (method == "getOpenSubsonicExtensions")
                return OpenSubsonic
                    ? Ok($$"""{"openSubsonicExtensions":[{"name":"formPost","versions":[1]}{{(ApiKey is null ? "" : ",{\"name\":\"apiKeyAuthentication\",\"versions\":[1]}")}}]}""")
                    : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Version.Parse(q["v"]!) > Version.Parse(ApiVersion)) return Error(30, "Incompatible Subsonic REST protocol version. Server must upgrade.");
            if (q["apiKey"] is { } key)
            {
                if (ApiKey is null) return Error(42, "Provided authentication mechanism not supported");
                if (q["u"] is not null) return Error(43, "Multiple conflicting authentication mechanisms provided");
                return key == ApiKey ? Ok("") : Error(44, "Invalid API key");
            }
            if (q["u"] != "anna") return Error(40, "Wrong username or password");
            if (q["t"] is { } t)
            {
                if (Ldap) return Error(41, "Token authentication not supported for LDAP users.");
                return t == SubsonicClient.Token("sesame", q["s"]!) ? Ok("") : Error(40, "Wrong username or password");
            }
            var p = q["p"]!;
            var plain = p.StartsWith("enc:") ? System.Text.Encoding.UTF8.GetString(Convert.FromHexString(p[4..])) : p;
            return plain == "sesame" ? Ok("") : Error(40, "Wrong username or password");
        }

        private string Head(string status) => OpenSubsonic
            ? $"\"status\":\"{status}\",\"version\":\"{ApiVersion}\",\"type\":\"navidrome\",\"serverVersion\":\"0.53.3 (tag)\",\"openSubsonic\":true"
            : $"\"status\":\"{status}\",\"version\":\"{ApiVersion}\"";

        private Task<HttpResponseMessage> Ok(string body) => Json($"{{\"subsonic-response\":{{{Head("ok")}{(body.Length > 0 ? "," + body.Trim('{', '}') : "")}}}}}");
        private Task<HttpResponseMessage> Error(int code, string message) =>
            Json($"{{\"subsonic-response\":{{{Head("failed")},\"error\":{{\"code\":{code},\"message\":\"{message}\"}}}}}}");
        private static Task<HttpResponseMessage> Json(string s) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") });
    }

    private static SubsonicAccount Anna(SubsonicAuth auth = SubsonicAuth.Password) =>
        new() { Url = "192.168.1.20:4533", User = auth == SubsonicAuth.Password ? "anna" : "", Auth = auth };

    [Fact]
    public void Token_matches_the_api_page_example() =>
        Assert.Equal("26719a1196d2a940705a59634eb18eab", SubsonicClient.Token("sesame", "c19b2d"));

    [Theory]
    [InlineData("192.168.1.20:4533", "http://192.168.1.20:4533/")]
    [InlineData("music.example.com", "https://music.example.com/")]
    [InlineData("https://music.example.com/navidrome/rest/", "https://music.example.com/navidrome/")]
    [InlineData("http://nas:4747", "http://nas:4747/")]
    public void Addresses_are_normalised(string typed, string expected) =>
        Assert.Equal(expected, SubsonicClient.NormalizeUrl(typed).ToString());

    [Fact]
    public async Task Token_sign_in_reports_the_server_and_its_extensions()
    {
        var fake = new FakeServer { ApiKey = "k-123" };
        var r = await SubsonicCheck.TestAsync(new HttpClient(fake), Anna(), "sesame");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("token", r.AuthUsed);
        Assert.Equal("navidrome", r.Server!.Type);
        Assert.True(r.Server.OpenSubsonic);
        Assert.Contains(r.Extensions!, e => e.Name == SubsonicCheck.ApiKeyExtension);
        Assert.Contains(r.Notes, n => n.Contains("API keys"));
        var ping = fake.Requests.Single(u => u.AbsolutePath.EndsWith("/rest/ping"));
        var q = HttpUtility.ParseQueryString(ping.Query);
        Assert.Null(q["p"]);
        Assert.Equal(("KnA", "json", SubsonicClient.DefaultVersion), (q["c"], q["f"], q["v"]));
        // getOpenSubsonicExtensions is public: asked without credentials.
        Assert.Null(HttpUtility.ParseQueryString(fake.Requests.First(u => u.AbsolutePath.EndsWith("getOpenSubsonicExtensions")).Query)["u"]);
    }

    [Fact]
    public async Task Ldap_users_fall_back_to_the_hex_password()
    {
        var r = await SubsonicCheck.TestAsync(new HttpClient(new FakeServer { Ldap = true }), Anna(), "sesame");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("hex", r.AuthUsed);
        Assert.Contains(r.Notes, n => n.Contains("hex"));
    }

    [Fact]
    public async Task An_old_api_is_spoken_in_its_own_version()
    {
        var fake = new FakeServer { OpenSubsonic = false, ApiVersion = "1.12.0" };
        var r = await SubsonicCheck.TestAsync(new HttpClient(fake), Anna(), "sesame");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("hex", r.AuthUsed);
        Assert.Null(r.Extensions);
        Assert.Equal("1.12.0", HttpUtility.ParseQueryString(fake.Requests.Last().Query)["v"]);
    }

    [Fact]
    public async Task A_wrong_password_is_said_plainly()
    {
        var r = await SubsonicCheck.TestAsync(new HttpClient(new FakeServer()), Anna(), "nope");
        Assert.False(r.Ok);
        Assert.Contains("Wrong user name or password", r.Message);
    }

    [Fact]
    public async Task Api_keys_are_sent_alone()
    {
        var fake = new FakeServer { ApiKey = "k-123" };
        var r = await SubsonicCheck.TestAsync(new HttpClient(fake), Anna(SubsonicAuth.ApiKey), "k-123");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("apikey", r.AuthUsed);
        var q = HttpUtility.ParseQueryString(fake.Requests.Last().Query);
        Assert.Null(q["u"]); Assert.Null(q["t"]); Assert.Null(q["p"]);

        var bad = await SubsonicCheck.TestAsync(new HttpClient(fake), Anna(SubsonicAuth.ApiKey), "other");
        Assert.False(bad.Ok);
        Assert.Contains("Invalid API key", bad.Message);

        var none = await SubsonicCheck.TestAsync(new HttpClient(new FakeServer()), Anna(SubsonicAuth.ApiKey), "k-123");
        Assert.False(none.Ok);
        Assert.Contains(none.Notes, n => n.Contains("does not list API keys"));
    }

    [Fact]
    public async Task Something_else_at_the_address_is_not_taken_for_a_server()
    {
        var r = await SubsonicCheck.TestAsync(new HttpClient(new FakeServer { Html = true }), Anna(), "sesame");
        Assert.False(r.Ok);
        Assert.Contains("does not answer as a Subsonic server", r.Message);
    }

    [Fact]
    public void Server_side_passwords_are_kept_cleared_and_never_public()
    {
        var stored = new List<SubsonicAccount> { Anna() with { Id = "a", Secret = "sesame" }, Anna() with { Id = "b", Secret = "x" } };
        var merged = SubsonicAccounts.Merge(stored, [Anna() with { Id = "a", Name = " Home " }, Anna() with { Id = "b", Secret = "-" }]);
        Assert.Equal("sesame", merged[0].Secret);
        Assert.Equal("Home", merged[0].Name);
        Assert.Null(merged[1].Secret);
        // Another address: the old password is not carried to it.
        Assert.Null(SubsonicAccounts.Merge(stored, [Anna() with { Id = "a", Url = "evil.example.com" }])[0].Secret);
        Assert.Null(SubsonicAccounts.SecretFor(stored, Anna() with { Id = "a", Url = "evil.example.com" }));
        Assert.Equal("sesame", SubsonicAccounts.SecretFor(stored, Anna() with { Id = "a" }));
        var json = System.Text.Json.JsonSerializer.Serialize(SubsonicAccounts.Public(stored));
        Assert.DoesNotContain("sesame", json);
        Assert.Contains("HasSecret", json);
    }
}
