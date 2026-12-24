using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KnA.Core.Arr;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.Server;

public sealed record ArrSaveRequest(ArrInstance Instance);
public sealed record ArrApplyRequest(int Max = 25);
public sealed record ArrConnectRequest(string Address);
public sealed record ArrDecideRequest(bool Replace);

/// <summary>
/// Radarr, Sonarr and Lidarr (point 8.2): <see cref="ArrHost"/> for the web page and for a desktop app in client mode, administrators
/// only, and the webhook the *arr calls. The API keys never leave the server; a webhook only says "look now": what was
/// imported is read from the *arr itself.
/// </summary>
public static class ArrEndpoints
{
    public static void MapArr(this WebApplication app, QueueService queue, FileBrowser browser)
    {
        // no redirects: the API key is sent to the address the administrator typed, nowhere else
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(100) };
        var env = new ArrEnvironment(http, () => queue.Settings.Arr, i => i.ApiKey, () => browser.Roots, browser.IsAllowed, browser.IsWritable);
        var service = new ArrService(queue, env);
        app.Lifetime.ApplicationStopping.Register(service.Dispose);
        var host = new ArrHost(queue, service, env, webhooks: true);

        static async Task<IResult> Answer<T>(Task<T> work)
        {
            try { return Results.Ok(await work); }
            catch (ArrException ex) { return Results.Problem(ex.Message, statusCode: ex.Status == 404 ? 404 : 400); }
        }
        var g = app.MapGroup("/api/arr").AdminOnly();
        g.MapGet("", (CancellationToken ct) => Answer(host.LoadAsync(ct)));
        g.MapPut("", (ArrSaveRequest r, CancellationToken ct) => Answer(Task.Run(() => host.SaveAsync(r.Instance, ct), ct)));
        g.MapDelete("/{id}", (string id) => Answer(host.DeleteAsync(id)));
        g.MapPost("/{id}/test", (string id, CancellationToken ct) => Answer(Task.Run(() => host.TestAsync(id, ct), ct)));
        g.MapPost("/{id}/check", (string id, CancellationToken ct) => Answer(host.CheckNowAsync(id, ct)));
        g.MapPost("/{id}/propose", (string id, CancellationToken ct) => Answer(host.ProposeAsync(id, ct)));
        g.MapPost("/{id}/dryrun", (string id, CancellationToken ct) => Answer(host.TryAsync(id, ct)));
        g.MapPost("/{id}/apply", (string id, ArrApplyRequest r, CancellationToken ct) => Answer(Task.Run(async () => new { queued = await host.ApplyAsync(id, r.Max, ct) }, ct)));
        g.MapPost("/{id}/connect", (string id, ArrConnectRequest r, CancellationToken ct) => Answer(Task.Run(async () => { await host.ConnectAsync(id, r.Address, ct); return new { ok = true }; }, ct)));
        g.MapPost("/held/{id}", (string id, ArrDecideRequest r, CancellationToken ct) => Answer(host.DecideAsync(id, r.Replace, ct)));

        app.MapPost(ArrHost.HookPath + "{id}", async (string id, HttpContext ctx) =>
        {
            var shown = ctx.Request.Headers[ArrClient.HookHeader].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault() ?? "";
            // the same answer for a wrong key and an app that does not exist
            var i = host.Find(id);
            var right = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(shown)), SHA256.HashData(Encoding.UTF8.GetBytes(i?.HookKey ?? "-")));
            if (i?.HookKey is not { Length: > 0 } || !right) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            ArrHook? hook = null;
            try { using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted); hook = ArrHook.Parse(doc.RootElement); }
            catch (JsonException) { }   // whatever it is, it has the key: KnA just looks
            if (hook?.EventType == "Test") service.Store.Of(id, s => s.Write(L.T("The webhook works: {0} reached KnA.", i.Display)));
            else service.Poke(id);
            return Results.Ok();
        });
    }
}
