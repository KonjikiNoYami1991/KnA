using System.Diagnostics;
using System.Globalization;
using System.Text;
using KnA.Core.Accounts;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using KnA.Server;

// Release packaging: KnA.Server --bundle <portable folder> ffmpeg,nvencc,model:realesr-animevideov3,…
if (args is ["--bundle", var bundleRoot, var bundleIds])
    return await ComponentManager.BundleAsync(Path.GetFullPath(bundleRoot),
        bundleIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), Console.Out);

// Headless encoding (scripts, scheduled tasks): KnA-server --encode <files> [--preset …] — see --help-cli.
if (KnA.Core.Queue.CommandLine.Handles(args))
{
    using var cliCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cliCts.Cancel(); };
    return await KnA.Core.Queue.CommandLine.RunAsync(args, Console.Out, cliCts.Token);
}

// Lost the administrator's password: kna-server --reset-password NAME (asks for the new one; an unknown NAME becomes a
// new administrator). Run it as the service user, with the same KNA_DATA_DIR.
if (args is ["--reset-password", var resetName, ..])
    return ResetPassword(resetName);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Serve the UI from next to the executable, whatever the current directory is.
    ContentRootPath = AppContext.BaseDirectory,
});

// Windows service (deploy/install-windows-server.ps1): start/stop from the Service Control Manager, events in the
// Windows log. Does nothing when started from a console.
builder.Host.UseWindowsService(o => o.ServiceName = "KnA");

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) && !args.Any(a => a.StartsWith("--urls")))
    builder.WebHost.UseUrls(AppEnv.Get("URLS") ?? "http://0.0.0.0:8585");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 4 << 20);

// the log of every request would hold the webhooks' keys (ArrEndpoints: ?key=…)
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = SettingsStore.Json.PropertyNamingPolicy;
    foreach (var c in SettingsStore.Json.Converters) o.SerializerOptions.Converters.Add(c);
});
var store = new SettingsStore();
var uploadsService = new UploadService(store);
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(uploadsService);
builder.Services.AddSingleton<QueueService>();
builder.Services.AddSingleton<EventHub>();
builder.Services.AddSingleton(_ => new FileBrowser(AppEnv.Get("MEDIA_ROOTS"), AppEnv.Get("READONLY_ROOTS"), [uploadsService.DefaultFolder]));
var accounts = new AccountStore(store.DataDirectory);
// Single sign-on through the reverse proxy (KNA_SSO…, headers believed only from KNA_TRUSTED_PROXIES).
var sso = Auth.Disabled ? null : SsoConfig.From(AppEnv.Get) is { } ssoConfig ? new ProxySso(ssoConfig, accounts) : null;
var throttle = new LoginThrottle();
builder.Services.AddSingleton<WatchFolderService>();

var app = builder.Build();
var queue = app.Services.GetRequiredService<QueueService>();
AutoUpdateResult autoUpdate = new(AutoUpdateState.UpToDate, "", new UpdateCheck(AppUpdater.CurrentVersion, null, false, null, ""));
var hub = app.Services.GetRequiredService<EventHub>();
var check = new KnA.Core.Queue.HardwareCheckHost(store, () => queue.IsRunning);
check.Changed += () => hub.ToAdmins("check", check.Status);
// KnA looks after itself (programs, folders, disks, graphics card): administrators see it, and the log says it.
var self = new SelfCheck(queue, () => check.Status.Running, () => app.Services.GetRequiredService<FileBrowser>().WritableRoots);
self.Changed += () => hub.ToAdmins("self", new { });   // each page reads it in its own language
self.Noticed += notices =>
{
    foreach (var n in notices)
        app.Logger.Log(n.State == CheckState.Ok ? LogLevel.Information : LogLevel.Warning, "Self-check: {Notice}", string.Join(" ", new[] { n.Title + ".", n.Detail, n.Advice }.Where(x => x is not null)));
};
// Each account's own presets and settings (users); administrators use the shared ones.
var userData = new UserDataStore(store.DataDirectory, queue.Presets);
// Guards the shared Subsonic list (administrators' saves, a promoted user's libraries joining it).
var subsonicLock = new object();
var musicPresetLock = new object();
JobDto.OwnerNames = id => accounts.Find(id)?.Name;
IReadOnlyList<Preset> PresetsFor(AppUser u) => userData.Visible(u.Id, u.HasOwnData);
Preset? PresetOf(AppUser u, string name) => userData.Get(u.Id, u.HasOwnData, name);
PresetStore PresetStoreOf(AppUser u) => u.HasOwnData ? userData.PresetsOf(u.Id) : queue.Presets;
JobSettings DefaultsFor(AppUser u) => u.HasOwnData && userData.SettingsOf(u.Id).Defaults is { } d ? d : queue.Settings.Defaults;
KnA.Core.Music.MusicSettings MusicFor(AppUser u) => u.HasOwnData && userData.SettingsOf(u.Id).Music is { } m ? m : queue.Settings.Music;
// The audio converter's saved presets: a user's own, then the ones the administrators share.
List<KnA.Core.Music.MusicPreset> MusicPresetsOf(AppUser u) => u.HasOwnData ? userData.SettingsOf(u.Id).MusicPresets ?? [] : queue.Settings.MusicPresets;
IReadOnlyList<MusicDestination> MusicDestinationsOf(AppUser u) =>
    KnA.Core.Music.MusicPresets.Destinations(MusicPresetsOf(u), u.HasOwnData ? queue.Settings.MusicPresets : null);
void PresetsChanged() => hub.BroadcastEach("presets", PresetsFor);
// The quality profiles follow what the compatibility test measured.
check.Ended += results => { if (queue.KeepProfileSpeeds(results)) PresetsChanged(); };
// The server's settings as an account sees them: a user's own quick-form defaults and theme in place of the shared ones.
System.Text.Json.Nodes.JsonNode? SettingsFor(AppUser u)
{
    var node = Mapping.PublicSettings(queue.Settings, SettingsStore.Json);
    if (u.HasOwnData && node is System.Text.Json.Nodes.JsonObject o)
    {
        var mine = userData.SettingsOf(u.Id);
        if (mine.Defaults is { } d) o["defaults"] = System.Text.Json.JsonSerializer.SerializeToNode(d, SettingsStore.Json);
        if (mine.Theme is { } th) o["theme"] = th;
        if (mine.Pro is { } pro) o["pro"] = pro;
        if (mine.Quick is { } quick) o["quick"] = System.Text.Json.JsonSerializer.SerializeToNode(quick, SettingsStore.Json);
        if (mine.Music is { } music) o["music"] = System.Text.Json.JsonSerializer.SerializeToNode(music, SettingsStore.Json);
    }
    // Settings written before quick mode existed stay Pro.
    if (node is System.Text.Json.Nodes.JsonObject n && n["pro"] is null) n["pro"] = queue.Settings.IsPro;
    return node;
}
// A job the signed-in account may see and manage (users: their own; administrators: everybody's).
QueueJob? JobOf(HttpContext ctx, Guid id) => queue.Find(id) is { } j && ctx.CurrentUser().Sees(j) ? j : null;
List<Guid> OwnIds(HttpContext ctx, IEnumerable<Guid> ids) => ids.Where(id => JobOf(ctx, id) is not null).ToList();
var browser = app.Services.GetRequiredService<FileBrowser>();
var userBrowsers = new UserBrowsers(browser);
// The folders the signed-in account may use (administrators: all of the server's).
FileBrowser B(HttpContext ctx) => userBrowsers.For(ctx.CurrentUser());
var uploads = app.Services.GetRequiredService<UploadService>();
var watch = app.Services.GetRequiredService<WatchFolderService>();
watch.StatusChanged += st => hub.ToAdmins("watch", st);
watch.JobsQueued += jobs => hub.ToAdmins("toast", new { text = L.T("Watch folder: {0} file(s) queued", jobs.Count) });
var log = app.Logger;
// Results waiting for the desktop apps in client mode: kept for a set time / up to a quota (Settings → Outbox).
var outbox = new Outbox(queue, uploads.DefaultFolder, browser.IsWritable, line => log.LogInformation("{Line}", line));
JobDto.OutboxDeadline = outbox.Deadline;
var swept = new System.Collections.Concurrent.ConcurrentDictionary<Guid, bool>();
// A new result may push its account over the quota: the oldest go at once, not at the next periodic sweep.
queue.JobChanged += j =>
{
    if (Outbox.Waiting(j) && swept.TryAdd(j.Id, true)) _ = Task.Run(() => outbox.Sweep());
};
queue.JobRemoved += id => swept.TryRemove(id, out _);
// Streaming mode: sources the server has no room for are read from the client computer while it encodes.
var relay = new KnA.Core.Remote.StreamRelay(Path.Combine(store.DataDirectory, "streams-state"), line => log.LogInformation("{Line}", line));
bool SourceInUse(string placeholder) => queue.Jobs.Any(j => string.Equals(j.SourcePath, placeholder, StringComparison.Ordinal));
queue.JobRemoved += _ => relay.DropUnused(SourceInUse);
relay.DropUnused(SourceInUse);
// The client went away long enough to make its encode fail, and is back: the encode goes on from its last finished piece.
relay.Returned += st => _ = Task.Run(() =>
{
    foreach (var j in queue.Jobs.Where(j => j.SourcePath == st.Placeholder))
    {
        for (int i = 0; i < 300 && j == queue.CurrentJob; i++) Thread.Sleep(200);   // it may still be closing down
        if (j == queue.CurrentJob || j.Status != JobStatus.Error) continue;
        log.LogInformation("{Name}: its client is back, the encode goes on", j.FileName);
        queue.Reset([j.Id]);
        try { queue.Start(x => x == j); }
        catch (InvalidOperationException ex) { log.LogWarning("{Name}: {Message}", j.FileName, ex.Message); }
    }
});
JobDto.Streams = j => relay.ByPlaceholder(j.SourcePath) is { } st
    ? new KnA.Core.Remote.StreamState(st.Id, relay.Throughput(st.Id), relay.ClientSeen(st.Id),
        j.Status == JobStatus.Running && relay.ClientSeen(st.Id) is { } seen && DateTimeOffset.Now - seen > TimeSpan.FromSeconds(45))
    : null;

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    log.LogCritical("Crash log: {Path}", queue.Store.WriteCrashLog((Exception)e.ExceptionObject, "server"));

bool advancedAllowed = Env("KNA_ALLOW_ADVANCED");
bool powerActionsAllowed = Env("KNA_ALLOW_POWER_ACTIONS");
bool componentsLocked = Env("KNA_LOCK_COMPONENTS");

// ---------------------------------------------------------------- accounts: migration of the old shared password
// KNA_PASSWORD (HTTP Basic, any user name) becomes the first administrator; after that the variable is not used.
if (Auth.Disabled)
    log.LogWarning("KNA_AUTH=off: no sign-in, everybody who reaches KnA is an administrator.");
else if (accounts.EnsureFromEnvironment(AppEnv.Get("PASSWORD"), AppEnv.Get("ADMIN_USER")) is { } migrated)
    log.LogInformation("KNA_PASSWORD: administrator account \"{Name}\" created with that password. Accounts and passwords are now managed in Settings → Accounts.", migrated.Name);
else if (AppEnv.Get("PASSWORD") is not null && !accounts.SetupRequired)
    log.LogInformation("KNA_PASSWORD is set but accounts already exist: it is not used any more (Settings → Accounts).");

// ---------------------------------------------------------------- reverse proxy: real client and scheme, base path
app.UseReverseProxy();
app.UseRouting();   // after the base path, so routes see the path without it

// ---------------------------------------------------------------- language: Italian browsers get Italian
app.Use(async (ctx, next) =>
{
    var lang = ctx.Request.Query["lang"].ToString();
    if (string.IsNullOrEmpty(lang)) lang = ctx.Request.Headers.AcceptLanguage.ToString();
    var culture = lang.StartsWith("it", StringComparison.OrdinalIgnoreCase) ? new CultureInfo("it-IT") : new CultureInfo("en-US");
    CultureInfo.CurrentUICulture = culture;
    await next();
});

// ---------------------------------------------------------------- errors → JSON problem details
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException or IOException or ArgumentException
                               && !ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = ex switch { KeyNotFoundException => 404, UnauthorizedAccessException => 403, _ => 400 };
        await ctx.Response.WriteAsJsonAsync(new { title = ex.Message, detail = ex.Message });
    }
});

app.UseAccounts(accounts, throttle, sso);
if (sso is { Config: var sc })
{
    log.LogInformation("Single sign-on ({Provider}): user name from the {Header} header of KNA_TRUSTED_PROXIES{Groups}.", sc.Provider, sc.UserHeader,
        sc.AdminGroup is null ? "" : $", administrators = group \"{sc.AdminGroup}\"");
    if (sc.Secret is null && ReverseProxy.TrustsNetworks(AppEnv.Get("TRUSTED_PROXIES")))
        log.LogWarning("Single sign-on trusts whole networks (KNA_TRUSTED_PROXIES) without KNA_SSO_SECRET: anybody there who reaches KnA's port " +
                       "directly could send {Header} and be signed in. Set KNA_SSO_SECRET (and have the proxy send it), or trust only the proxy's address.", sc.UserHeader);
}
// Every /api/jobs/{id}/… and /api/ocr/{session}/… request: a user reaches only their own jobs (another account's
// job answers as if it did not exist).
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    QueueJob? job = null;
    if (Segment(path, "/api/jobs/") is { } jid) job = queue.Find(jid);
    else if (Segment(path, "/api/ocr/") is { } sid && queue.OcrSessions.TryGetValue(sid, out var session)) job = session.Job;
    if (job is not null && !ctx.CurrentUser().Sees(job))
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsJsonAsync(new { title = L.T("Not found."), detail = L.T("Not found.") });
        return;
    }
    await next();

    static Guid? Segment(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(path[prefix.Length..].Split('/')[0], out var g) ? g : null;
});
app.UseDefaultFiles();
app.UseStaticFiles();
// A deleted account's presets, settings and waiting jobs go with it (a file being encoded finishes).
app.MapAuth(accounts, throttle, userBrowsers.For, id =>
{
    userData.Delete(id);
    queue.Remove(queue.Jobs.Where(j => j.Owner == id).Select(j => j.Id));
    PresetsChanged();
}, sso, (id, before, after) =>
{
    // A user who becomes an administrator sees the shared libraries: their own ones join that list instead of
    // vanishing from view. An administrator who becomes a user starts with their own (empty) list; the shared ones stay.
    if (after != AccountRole.Admin) return;
    if (userData.TakeMusicPresets(id) is { Count: > 0 } music)
    {
        lock (musicPresetLock)
        {
            queue.Settings.MusicPresets = KnA.Core.Music.MusicPresets.Adopt(queue.Settings.MusicPresets, music);
            queue.SaveSettings();
        }
        PresetsChanged();
    }
    if (userData.TakeSubsonic(id) is not { Count: > 0 } own) return;
    var ownRules = userData.TakeSubsonicRules(id);
    lock (subsonicLock)
    {
        // the rules follow their libraries (one the shared list already had keeps its id there)
        queue.Settings.SubsonicRules = KnA.Core.Music.SubsonicRules.Adopt(queue.Settings.SubsonicRules, queue.Settings.Subsonic, own, ownRules);
        queue.Settings.Subsonic = KnA.Core.Music.SubsonicAccounts.Adopt(queue.Settings.Subsonic, own);
        queue.SaveSettings();
    }
});

// Hand-written scripts and arguments run on the server: an account without advanced mode may keep those already in
// the presets, the defaults or the job, never bring in new ones.
IResult? DenyAdvanced(HttpContext ctx, JobSettings? settings, JobEdit? edit = null, IEnumerable<QueueJob>? jobs = null, IEnumerable<string>? paths = null)
{
    var user = ctx.CurrentUser();
    if (user.MayUseAdvanced) return null;
    if (paths?.FirstOrDefault(AdvancedContent.IsScriptSource) is { } script)
        return Results.Problem(AdvancedContent.Denied(new(L.T("a script as the source"), script)), statusCode: 403);
    var allowed = PresetsFor(user).SelectMany(p => AdvancedContent.Of(p.Settings))
        .Concat(AdvancedContent.Of(queue.Settings.Defaults)).Concat(AdvancedContent.Of(DefaultsFor(user)))
        .Concat((jobs ?? []).SelectMany(j => AdvancedContent.Of(j.Settings, j.Edit)));
    return AdvancedContent.FirstNew(settings, edit, allowed) is { } item ? Results.Problem(AdvancedContent.Denied(item), statusCode: 403) : null;
}

// ---------------------------------------------------------------- the desktop app in client mode: the engine it works with
// Which programs there are (names only: the windows only check that each one is there), the hardware test, the GPU
// benchmarks, the AI runtime, the AI and OCR defaults (never the AI key).
app.MapGet("/api/engine", () =>
{
    var t = queue.Tools;
    string? N(string? path) => path is null ? null : Path.GetFileName(path);
    var tools = t is null ? null : new FfmpegTools(N(t.Ffmpeg)!, N(t.Ffprobe)!, N(t.Scxvid), N(t.DoviTool), N(t.Hdr10PlusTool), N(t.VsPipe))
    {
        Fdkaac = N(t.Fdkaac), Qaac = N(t.Qaac), NvencC = N(t.NvencC), QsvencC = N(t.QsvencC), VceencC = N(t.VceencC), Mkvmerge = N(t.Mkvmerge),
        SacdExtract = N(t.SacdExtract),
    };
    var ai = queue.Settings.Ai;
    return Results.Ok(new
    {
        tools, capabilities = queue.Settings.Capabilities, gpuBenchmarks = queue.Settings.GpuBenchmarks,
        aiRuntime = File.Exists(ComponentManager.VenvPython(queue.Store.DataDirectory)),
        ai = ai with { ApiKey = null }, ocr = queue.Settings.Ocr,
    });
});

// ---------------------------------------------------------------- quick mode
// The destinations (WhatsApp, Discord…) with their limits, and what KnA would do for a choice: the settings of the
// encode on this server's hardware and a sentence saying so.
app.MapGet("/api/quick", (HttpContext ctx) => Results.Ok(QuickDto.Catalog(QuickMode.Catalog, MusicDestinationsOf(ctx.CurrentUser()))));
app.MapPost("/api/quick/plan", (QuickChoice choice, HttpContext ctx) =>
{
    var plan = QuickMode.Build(choice, queue.Settings.Capabilities, DefaultsFor(ctx.CurrentUser()));
    var u = ctx.CurrentUser();
    return Results.Ok(new { settings = plan.Settings, summary = plan.Summary, sizeMb = plan.SizeMb, limitSource = QuickMode.LimitSource(plan.Limit),
        changed = SettingsOverview.Compare(choice, MusicFor(u), MusicDestinationsOf(u)) });
});
// The side column in Pro: what will come out, and what differs from the preset (or the defaults) the page started from.
app.MapPost("/api/settings/overview", (OverviewRequest r) => Results.Ok(new
{
    summary = SettingsOverview.Sentence(r.Settings), changed = SettingsOverview.Compare(r.Settings, r.Start, r.Preset),
}));
app.MapPost("/api/music/overview", (MusicOverviewRequest r) => Results.Ok(new
{
    summary = SettingsOverview.Sentence(r.Settings), changed = SettingsOverview.Compare(r.Settings, r.Start, r.Preset),
}));
// Corrected limits come from the repository's copy of the file (at most once a week), without a new release.
_ = Task.Run(() => QuickMode.RefreshAsync(store.DataDirectory));

// ---------------------------------------------------------------- state, i18n & events
app.MapGet("/api/state", (HttpContext ctx) =>
{
    var u = ctx.CurrentUser();
    return new StateDto(AppInfo.Version, Platform(), L.Language, SettingsFor(u), OptionsDto.Create(),
        Mapping.Tools(queue), Mapping.QueueState(queue, u.Sees), queue.Jobs.Where(u.Sees).Select(j => JobDto.From(j, u.IsAdmin)).ToList(), powerActionsAllowed, PresetsFor(u));
});

// What this server is (the desktop app checks it before signing in: API version, name, platform).
app.MapGet("/api/version", () => new KnA.Core.Remote.ServerInfo("KnA", AppInfo.Version, ApiVersion, Platform(), Environment.MachineName));

app.MapGet("/api/i18n", () => new { lang = L.Language, table = L.IsItalian() ? L.ItalianTable : new Dictionary<string, string>() });

// The overview page: what finished lately and the room on the disks of the account's folders. Asked when something ends
// and once a minute, not more: it reads the disks (a sleeping NAS would never rest).
app.MapGet("/api/overview", (HttpContext ctx) =>
{
    var u = ctx.CurrentUser();
    return Results.Ok(new { recent = ServerOverview.Recent(queue.Jobs.Where(u.Sees), 8), disks = ServerOverview.Disks(B(ctx).Roots) });
});
var machine = new KnA.Core.Platform.MachineLoad();
app.MapGet("/api/machine", () => Results.Ok(machine.Read())).AdminOnly();

app.MapGet("/api/events", (HttpContext ctx, CancellationToken ct) => hub.StreamAsync(ctx, ct));

app.MapGet("/api/frameserver/templates", () => KnA.Core.Media.Frameserver.Templates.Select(t => new { t.Name, Kind = t.Kind.ToString(), t.Body }));
app.MapGet("/api/info", (HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    var b = B(ctx);
    return new
    {
        // advancedAllowed: the server's advanced settings (paths, commands), administrators only.
        advancedAllowed = advancedAllowed && user.IsAdmin, powerActionsAllowed, componentsLocked, roots = b.Roots, writableRoots = b.WritableRoots,
        uploadDir = uploads.DefaultFolder, maxUploadBytes = uploads.MaxFileBytes == long.MaxValue ? (long?)null : uploads.MaxFileBytes,
        vspipe = queue.Tools?.VsPipe, fdkaac = queue.Tools?.Fdkaac,
        dataDirectory = user.IsAdmin ? queue.Store.DataDirectory : null, version = AppInfo.Version, platform = Platform(),
        user = new { user.Name, user.IsAdmin, advanced = user.MayUseAdvanced, user.AuthDisabled },
    };
});

// ---------------------------------------------------------------- files
app.MapGet("/api/browse", (string? path, bool? external, string? mode, bool? hidden, HttpContext ctx) =>
{
    try { return Results.Ok(B(ctx).Browse(path, mode ?? (external == true ? "external" : "video"), hidden ?? false)); }
    catch (UnauthorizedAccessException ex) { return Results.Problem(ex.Message, statusCode: 403); }
    catch (IOException ex) { return Results.Problem(ex.Message, statusCode: 400); }
});

// Downloads: a file (resumable, range requests) or a whole folder as a ZIP streamed on the fly.
app.MapGet("/api/files/download", (string path, HttpContext ctx, CancellationToken ct) => Download(path, ctx, ct));
app.MapGet("/api/jobs/{id:guid}/download", (Guid id, HttpContext ctx, CancellationToken ct) =>
    queue.Find(id)?.OutputPath is { } o ? Download(o, ctx, ct) : Task.FromResult(Results.NotFound()));

// Desktop app in client mode: is this file of the laptop also here (the same NAS share mounted on both)? The paths the
// laptop's mappings suggest are tried first, then the end of its path under each allowed root (and one folder below);
// the size and a sampled checksum must match. Nothing is scanned recursively.
app.MapPost("/api/files/locate", async (LocateRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var b = B(ctx);
    var segs = (req.Segments ?? []).Where(x => x.Length > 0 && x != "." && x != "..").ToList();
    async Task<bool> Matches(string p)
    {
        try
        {
            if (!b.IsAllowed(p) || !File.Exists(p) || new FileInfo(p).Length != req.Size) return false;
            return string.Equals(await KnA.Core.Remote.FileFingerprint.SampledAsync(p, ct), req.Hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    foreach (var c in (req.Candidates ?? []).Take(8))
        if (await Matches(c)) return Results.Ok(new { path = Path.GetFullPath(c) });
    if (segs.Count == 0) return Results.Ok(new { path = (string?)null });
    int tries = 0;
    foreach (var root in b.Roots)
    {
        var bases = new List<string> { root };
        try { bases.AddRange(Directory.EnumerateDirectories(root).Take(200)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var dir in bases)
            for (int k = segs.Count; k >= 1; k--)
            {
                var p = Path.Combine([dir, .. segs.Skip(segs.Count - k)]);
                if (++tries > 4000) return Results.Ok(new { path = (string?)null });
                if (await Matches(p)) return Results.Ok(new { path = Path.GetFullPath(p) });
            }
    }
    return Results.Ok(new { path = (string?)null });
});

// ---------------------------------------------------------------- file manager (Explorer / Dolphin-like)
// Reading needs an allowed folder, changing needs a writable one (the item's folder and, for a move, both ends).
var fileOps = new KnA.Core.Files.FileOperations(store.DataDirectory);
object FileOpDto(KnA.Core.Files.FileOperation o) => new
{
    o.Id, kind = o.Kind.ToString(), o.Title, o.Percent, o.DoneItems, o.TotalItems, o.DoneBytes, o.TotalBytes, o.Current, o.Finished, o.Error, o.Renamed,
};
fileOps.Changed += o => hub.BroadcastTo(u => u.Id == o.Owner, "fileop", FileOpDto(o));
string ParentOf(string p) => Path.GetDirectoryName(p.TrimEnd('/', '\\')) ?? p;
IResult? DenyWrite(HttpContext ctx, IEnumerable<string> paths)
{
    foreach (var p in paths)
        if (!B(ctx).IsWritable(p) || !B(ctx).IsWritable(ParentOf(p)))
            return Results.Problem(L.T("This folder is read-only for KnA: {0}", ParentOf(p)), statusCode: 403);
    return null;
}
app.MapPost("/api/files/folder", (NewFolderRequest req, HttpContext ctx) =>
{
    if (!B(ctx).IsWritable(req.Parent)) return Results.Problem(L.T("This folder is read-only for KnA."), statusCode: 403);
    return Results.Ok(new { path = KnA.Core.Files.FileOperations.CreateFolder(req.Parent, req.Name) });
});
app.MapPost("/api/files/rename", (RenameRequest req, HttpContext ctx) =>
{
    if (DenyWrite(ctx, [req.Path]) is { } denied) return denied;
    if (B(ctx).Roots.Contains(req.Path.TrimEnd('/', '\\'))) return Results.Problem(L.T("A root can't be renamed."), statusCode: 400);
    return Results.Ok(new { path = KnA.Core.Files.FileOperations.Rename(req.Path, req.Name) });
});
app.MapPost("/api/files/trash", (PathsRequest req, HttpContext ctx) =>
{
    if (DenyWrite(ctx, req.Paths) is { } denied) return denied;
    if (req.Paths.FirstOrDefault(p => B(ctx).Roots.Contains(p.TrimEnd('/', '\\'))) is { } root) return Results.Problem(L.T("A root can't be deleted: {0}", root), statusCode: 400);
    if (req.Paths.FirstOrDefault(p => queue.CurrentJob is { } c && (c.SourcePath == p || c.SourcePath.StartsWith(p.TrimEnd('/', '\\') + Path.DirectorySeparatorChar))) is { } busy)
        return Results.Problem(L.T("{0} is being encoded.", Path.GetFileName(busy)), statusCode: 409);
    return Results.Ok(new { trashed = fileOps.Trash(req.Paths, B(ctx).TrashRootOf) });
});
IReadOnlyList<KnA.Core.Files.TrashItem> TrashOf(HttpContext ctx) =>
    fileOps.TrashItems(B(ctx).WritableRoots.Select(B(ctx).TrashRootOf).Concat(B(ctx).WritableRoots), p => B(ctx).IsWritable(p))
        .Where(i => B(ctx).IsWritable(ParentOf(i.Original))).ToList();
app.MapGet("/api/files/trash", (HttpContext ctx) => Results.Ok(TrashOf(ctx).Select(i => new { i.Id, i.Name, i.Original, i.Deleted, i.IsDirectory, i.Size })));
app.MapPost("/api/files/trash/restore", (TrashIdsRequest req, HttpContext ctx) =>
    Results.Ok(new { paths = KnA.Core.Files.FileOperations.Restore(TrashOf(ctx).Where(i => req.Ids?.Contains(i.Id) ?? false)) }));
app.MapPost("/api/files/trash/empty", (TrashIdsRequest req, HttpContext ctx) =>
{
    var items = TrashOf(ctx).Where(i => req.Ids is null || req.Ids.Contains(i.Id)).ToList();
    return Results.Ok(FileOpDto(fileOps.Empty(items, ctx.CurrentUser().Id)));
});
app.MapPost("/api/files/transfer", (TransferRequest req, HttpContext ctx) =>
{
    if (!B(ctx).IsWritable(req.Destination) || !Directory.Exists(req.Destination)) return Results.Problem(L.T("This folder is read-only for KnA."), statusCode: 403);
    if (req.Paths.FirstOrDefault(p => !B(ctx).IsAllowed(p)) is { } bad) return Results.Problem(L.T("Outside the allowed media roots: {0}", bad), statusCode: 403);
    if (req.Move && DenyWrite(ctx, req.Paths) is { } denied) return denied;
    return Results.Ok(FileOpDto(fileOps.Transfer(req.Paths, req.Destination, req.Move, ctx.CurrentUser().Id)));
});
app.MapGet("/api/files/ops", (HttpContext ctx) => Results.Ok(fileOps.Operations(ctx.CurrentUser().Id).Select(FileOpDto)));
app.MapPost("/api/files/ops/{id:guid}/cancel", (Guid id, HttpContext ctx) => fileOps.CancelOperation(id, ctx.CurrentUser().Id) ? Results.Ok() : Results.NotFound());
app.MapGet("/api/files/search", (string path, string q, bool? hidden, HttpContext ctx, CancellationToken ct) =>
{
    if (!B(ctx).IsAllowed(path) || !Directory.Exists(path)) return Results.Problem(L.T("Outside the allowed media roots: {0}", path), statusCode: 403);
    return Results.Ok(KnA.Core.Files.FileOperations.Search(path, q, hidden ?? false, B(ctx).IsAllowed, ct: ct));
});
app.MapGet("/api/files/info", async (string path, HttpContext ctx, CancellationToken ct) =>
{
    if (!B(ctx).IsAllowed(path)) return Results.Problem(L.T("Outside the allowed media roots: {0}", path), statusCode: 403);
    var item = KnA.Core.Files.FileOperations.Item(path);
    long? folderSize = item.IsDirectory ? KnA.Core.Files.FileOperations.FolderSize(path) : null;
    FileDto? media = null;
    string? mediaError = null;
    if (item.Kind is "video" or "audio" or "subtitle" && queue.Tools is { } tools)
    {
        try { media = AnalysisDto.FileOf(await KnA.Core.Media.MediaProber.For(tools).ProbeAsync(path, ct, requireVideo: false)); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { mediaError = ex.Message; }
    }
    DateTime? created = null;
    try { created = item.IsDirectory ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    return Results.Ok(new { item, folderSize, created, media, mediaError, writable = B(ctx).IsWritable(path) });
});
var thumbsDir = Path.Combine(store.DataDirectory, "thumbnails");
app.MapGet("/api/files/thumb", async (string path, int? w, HttpContext ctx, CancellationToken ct) =>
{
    if (!B(ctx).IsAllowed(path) || queue.Tools is not { } tools) return Results.NotFound();
    var thumb = await KnA.Core.Files.FileThumbnails.GetAsync(tools.Ffmpeg, path, w ?? 256, thumbsDir, ct);
    if (thumb is null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "private, max-age=86400";
    return Results.File(thumb, "image/jpeg");
});

app.MapPost("/api/files/mkdir", (FolderRequest req, HttpContext ctx) =>
{
    if (!B(ctx).IsWritable(req.Path)) return Results.Problem(L.T("This folder is read-only for KnA."), statusCode: 403);
    Directory.CreateDirectory(req.Path);
    return Results.Ok(new { path = Path.GetFullPath(req.Path) });
});

// ---------------------------------------------------------------- uploads (chunked, resumable)
app.MapPost("/api/uploads", (UploadCreate req, HttpContext ctx) =>
{
    var folder = string.IsNullOrWhiteSpace(req.Folder) ? uploads.DefaultFolder : req.Folder;
    if (!B(ctx).IsWritable(folder)) return Results.Problem(L.T("This folder is read-only for KnA."), statusCode: 403);
    var u = uploads.Create(req.Name, req.Size, folder);
    return Results.Ok(new { u.Id, u.Offset, u.Name, chunk = 16 << 20 });
});
app.MapGet("/api/uploads/{id}", (string id, HttpContext ctx) => uploads.Get(id) is { } u ? Results.Ok(new { u.Id, u.Offset, u.Size })
    : uploads.FinishedUpload(id) is { } f && OwnIds(ctx, f.Jobs).Count > 0 ? Results.Ok(new { id, offset = f.Size, size = f.Size }) : Results.NotFound());
app.MapPut("/api/uploads/{id}", async (string id, long offset, HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f)
        f.MaxRequestBodySize = UploadService.MaxChunk;
    var (ok, current) = await uploads.AppendAsync(id, offset, ctx.Request.Body, ct);
    return ok ? Results.Ok(new { offset = current }) : Results.Json(new { offset = current }, statusCode: 409);
});
app.MapDelete("/api/uploads/{id}", (string id) => { uploads.Cancel(id); return Results.Ok(); });
app.MapPost("/api/uploads/{id}/complete", async (string id, UploadComplete req, HttpContext ctx, CancellationToken ct) =>
{
    if (req.Enqueue && DenyAdvanced(ctx, req.Settings, paths: [uploads.Get(id)?.Name ?? ""]) is { } denied) return denied;
    var user = ctx.CurrentUser();
    // asked again by an app that never got the answer
    if (req is { Enqueue: true, ForClient: true } && uploads.FinishedUpload(id) is { } before && OwnIds(ctx, before.Jobs) is { Count: > 0 } known)
        return Results.Ok(new { path = before.Path, added = known.Count, jobs = known });
    var path = uploads.Complete(id);
    int added = 0;
    var target = req.AttachTo is { } jid ? JobOf(ctx, jid)
        : req.AttachToSource is { Length: > 0 } src ? queue.Jobs.LastOrDefault(j => j.SourcePath == src && user.Sees(j)) : null;
    if (target is not null)
    {
        await queue.AttachExternalsAsync(target.Id, [path], ct);
        return Results.Ok(new { path, added = 0, attached = target.Id });
    }
    if (req.AttachTo is not null || req.AttachToSource is not null)
    {
        return Results.Ok(new { path, added = 0, attached = (Guid?)null });
    }
    else if (req.Enqueue && KnA.Core.Music.SacdImage.IsSacd(path))
    {
        // a SACD image is music: queued with the user's music settings
        var jobs = queue.AddMusic([path], MusicFor(user), user.OwnerId, req.ForClient);
        if (req.ForClient) uploads.Remember(id, new(path, new FileInfo(path).Length, jobs.Select(j => j.Id).ToList()));
        return Results.Ok(new { path, added = jobs.Count, jobs = jobs.Select(j => j.Id) });
    }
    else if (req.Enqueue && (MediaExtensions.IsVideo(path) || path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)))
    {
        var settings = req.Preset is { Length: > 0 } pn && PresetOf(user, pn) is { } preset
            ? preset.Settings with { PresetName = preset.Name } : req.Settings ?? DefaultsFor(user);
        var jobs = queue.AddPaths([path], settings, null, null, user.OwnerId, req.ForClient);
        if (req.ForClient) uploads.Remember(id, new(path, new FileInfo(path).Length, jobs.Select(j => j.Id).ToList()));
        return Results.Ok(new { path, added = jobs.Count, jobs = jobs.Select(j => j.Id) });
    }
    return Results.Ok(new { path, added });
});

// ---------------------------------------------------------------- streaming mode (the source stays on the client)
// The desktop app asks for room first: the whole upload when the source and its result fit, streaming otherwise.
app.MapGet("/api/space", () =>
{
    return Results.Ok(new KnA.Core.Remote.ServerSpace(WorkFolders.FreeSpace(uploads.DefaultFolder), true, KnA.Core.Remote.StreamRelay.DefaultBlock, Pieces: true));
});
// Bandwidth test (and the largest request a reverse proxy lets through): the body is read and thrown away.
app.MapPut("/api/speedtest", async (HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f)
        f.MaxRequestBodySize = KnA.Core.Remote.StreamRelay.DefaultBlock + 4096;
    var buffer = new byte[81920];
    long n = 0;
    int r;
    while ((r = await ctx.Request.Body.ReadAsync(buffer, ct)) > 0) n += r;
    return Results.Ok(new { bytes = n });
});
app.MapPost("/api/streams", (StreamCreate req, HttpContext ctx) =>
{
    if (DenyAdvanced(ctx, req.Settings, paths: [req.Name]) is { } denied) return denied;
    if (!MediaExtensions.IsVideo(req.Name)) return Results.Problem(L.T("{0} is not a video KnA can read.", req.Name), statusCode: 400);
    var user = ctx.CurrentUser();
    var settings = req.Preset is { Length: > 0 } pn && PresetOf(user, pn) is { } preset
        ? preset.Settings with { PresetName = preset.Name } : req.Settings ?? DefaultsFor(user);
    // Refused before anything is queued; what only the analysis can tell is said by the job when it starts.
    if (req.Pieces && ResultPieces.Blocker(settings) is { } blocker)
        return Results.Problem(L.T("the server has no room for the result, and this video can't be sent back in pieces: {0}", blocker), statusCode: 400);
    var st = relay.Create(req.Name, req.Size, uploads.DefaultFolder, user.OwnerId, req.Block ?? KnA.Core.Remote.StreamRelay.DefaultBlock);
    var jobs = queue.AddPaths([st.Placeholder], settings, null, null, user.OwnerId, forClient: req.ForClient, returnPieces: req.Pieces);
    if (jobs.Count == 0) { relay.Drop(st.Id); return Results.Problem(L.T("The server did not queue it."), statusCode: 400); }
    log.LogInformation("Streamed source {Name} ({Size} MB) from {User}", st.Name, st.Size >> 20, user.Name);
    return Results.Ok(new { id = st.Id, job = jobs[0].Id, block = st.Block, path = st.Placeholder });
});
// The account's streamed sources (the web page serves one again when the same file is dropped after a reload).
app.MapGet("/api/streams", (HttpContext ctx) => Results.Ok(relay.All
    .Where(st => st.Owner == ctx.CurrentUser().OwnerId || ctx.CurrentUser().IsAdmin)
    .Select(st => new { id = st.Id, name = st.Name, size = st.Size, block = st.Block, path = st.Placeholder,
        job = queue.Jobs.FirstOrDefault(j => j.SourcePath == st.Placeholder)?.Id,
        status = queue.Jobs.FirstOrDefault(j => j.SourcePath == st.Placeholder)?.Status })));
KnA.Core.Remote.StreamInfo? StreamOf(HttpContext ctx, string id) =>
    relay.Get(id) is { } st && (st.Owner == ctx.CurrentUser().OwnerId || ctx.CurrentUser().IsAdmin) ? st : null;
// What the server wants now (long poll): block indexes; 410 when the source is no longer needed.
app.MapGet("/api/streams/{id}/wants", async (string id, int? max, HttpContext ctx, CancellationToken ct) =>
{
    if (StreamOf(ctx, id) is not { } st) return Results.StatusCode(410);
    var blocks = await relay.WantsAsync(id, Math.Clamp(max ?? 4, 1, 16), TimeSpan.FromSeconds(20), ct);
    return Results.Ok(new { blocks, size = st.Size, block = st.Block });
});
app.MapPut("/api/streams/{id}/blocks/{index:long}", async (string id, long index, HttpContext ctx, CancellationToken ct) =>
{
    if (StreamOf(ctx, id) is not { } st) return Results.StatusCode(410);
    if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f)
        f.MaxRequestBodySize = st.Block + 4096;
    using var ms = new MemoryStream(st.Block);
    await ctx.Request.Body.CopyToAsync(ms, ct);
    return relay.Put(id, index, ms.ToArray()) ? Results.Ok() : Results.Problem(L.T("Not a block of this file."), statusCode: 400);
});
app.MapDelete("/api/streams/{id}", (string id, HttpContext ctx) =>
{
    if (StreamOf(ctx, id) is null) return Results.NotFound();
    relay.Drop(id);
    return Results.Ok();
});

// ---------------------------------------------------------------- smart drag & drop (server paths)
app.MapPost("/api/drop/classify", (DropRequest req, HttpContext ctx) =>
{
    if (req.Paths.FirstOrDefault(p => !B(ctx).IsAllowed(p)) is { } bad)
        return Results.Problem(L.T("Outside the allowed media roots: {0}", bad), statusCode: 403);
    return Results.Ok(DropClassifier.Classify(req.Paths, queue, req.TargetJob, ctx.CurrentUser().Sees));
});
app.MapPost("/api/drop/apply", async (DropRequest req, HttpContext ctx, CancellationToken ct) =>
{
    if (req.Paths.FirstOrDefault(p => !B(ctx).IsAllowed(p)) is { } bad)
        return Results.Problem(L.T("Outside the allowed media roots: {0}", bad), statusCode: 403);
    if (DenyAdvanced(ctx, req.Settings, paths: req.Paths) is { } denied) return denied;
    var user = ctx.CurrentUser();
    var plan = DropClassifier.Classify(req.Paths, queue, req.TargetJob, user.Sees);
    // Preset files bring their settings in: the same check as a preset saved from the editor.
    foreach (var item in plan.Items.Where(i => i.Kind == DropKind.Preset))
        if (DropClassifier.ReadPreset(item.Path) is { } dropped && DenyAdvanced(ctx, dropped.Settings) is { } deniedPreset) return deniedPreset;
    if (req.Music?.OutputFolder is { Length: > 0 } mo && !B(ctx).IsWritable(mo))
        return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    var r = await DropClassifier.ApplyAsync(plan, queue, req.Settings ?? DefaultsFor(user), ct, user.OwnerId, PresetStoreOf(user), req.Music ?? MusicFor(user), req.ForClient);
    if (r.Presets > 0) PresetsChanged();
    return Results.Ok(r);
});

// ---------------------------------------------------------------- AI: LLM assistant and neural upscaler
app.MapGet("/api/ai/models", async (CancellationToken ct) =>
{
    try { return Results.Ok(await new KnA.Core.Ai.LlmClient(queue.Settings.Ai).ListModelsAsync(ct)); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
    {
        return Results.Problem(L.T("Cannot reach the LLM server at {0}: {1}", queue.Settings.Ai.EffectiveUrl, ex.Message), statusCode: 502);
    }
});
// AI assistant guided set-up: install steps, connection check with a plain diagnosis, a test question to a model.
// The browser never receives the stored key: an empty key in the request means "the stored one".
KnA.Core.Ai.AiSettings WithStoredKey(KnA.Core.Ai.AiSettings ai) => ai with { ApiKey = string.IsNullOrEmpty(ai.ApiKey) ? queue.Settings.Ai.ApiKey : ai.ApiKey == "-" ? null : ai.ApiKey };
app.MapGet("/api/ai/setup/guide", (string provider) =>
{
    var (text, vision) = KnA.Core.Ai.AiSetup.Suggested(provider);
    return Results.Ok(new { steps = KnA.Core.Ai.AiSetup.Install(provider), needsKey = KnA.Core.Ai.AiSetup.NeedsKey(provider), suggestedText = text, suggestedVision = vision,
        url = (KnA.Core.Ai.AiSettings.Providers.FirstOrDefault(p => p.Id == provider)?.DefaultUrl) });
});
app.MapPost("/api/ai/setup/check", async (KnA.Core.Ai.AiSettings ai, CancellationToken ct) => Results.Ok(await KnA.Core.Ai.AiSetup.CheckAsync(WithStoredKey(ai), ct))).AdminOnly();
app.MapPost("/api/ai/setup/test", async (AiTestRequest req, CancellationToken ct) => Results.Ok(new { error = await KnA.Core.Ai.AiSetup.TestAsync(WithStoredKey(req.Ai), req.Model, ct) })).AdminOnly();
app.MapPost("/api/ai/suggest", async (AiSuggestRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var media = req.JobId is { } jid ? JobOf(ctx, jid)?.Media : null;
    try { return Results.Ok(await new KnA.Core.Ai.Assistant(queue.Settings.Ai, queue.Settings.Capabilities).SuggestAsync(req.Prompt, req.Settings, media, ct)); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
    {
        return Results.Problem(ex.Message, statusCode: 502);
    }
});
app.MapPost("/api/jobs/{id:guid}/ai/analyze", async (Guid id, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    var a = await queue.AnalyzeAsync(j, ct);
    var frames = new List<byte[]>();
    foreach (var f in new[] { 0.12, 0.37, 0.62, 0.87 })
        frames.Add(await File.ReadAllBytesAsync(await queue.Preview.ThumbnailAsync(id, a.Source.Duration.TotalSeconds * f, 768, ct), ct));
    try { return Results.Ok(await new KnA.Core.Ai.Assistant(queue.Settings.Ai, queue.Settings.Capabilities).AnalyzeAsync(a.Source, j.Settings, frames, ct)); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
    {
        return Results.Problem(ex.Message, statusCode: 502);
    }
});
app.MapGet("/api/ai/runtime", async (CancellationToken ct) =>
{
    var py = KnA.Core.Ai.UpscaleSidecar.Python(queue.Settings.Ai, queue.Store.DataDirectory);
    var script = KnA.Core.Ai.UpscaleSidecar.Script();
    if (py is null || script is null) return Results.Ok(new { python = py, script, info = (object?)null });
    var r = await KnA.Core.Processing.ProcessRunner.RunAsync(py, [script, "--check"], timeout: TimeSpan.FromMinutes(1), ct: ct);
    object? info = KnA.Core.Ai.LlmClient.ExtractJson(r.StdOut);
    return Results.Ok(new { python = py, script, info, error = r.ExitCode == 0 ? null : r.StdErr.Trim() });
}).AdminOnly();

// ---------------------------------------------------------------- watch folders
app.MapGet("/api/watch", () => new { folders = watch.Folders, status = watch.Status, doneFolder = WatchFolderService.DoneFolderName }).AdminOnly();
app.MapPut("/api/watch", (List<WatchFolder> folders) =>
{
    foreach (var f in folders)
    {
        if (!browser.IsAllowed(f.Path)) return Results.Problem(L.T("Outside the allowed media roots: {0}", f.Path), statusCode: 403);
        if (f.OutputFolder is { Length: > 0 } o && !browser.IsWritable(o)) return Results.Problem(L.T("This folder is read-only for KnA."), statusCode: 403);
        if (f.AfterSuccess != WatchAfterSuccess.Keep && !browser.IsWritable(f.Path))
            return Results.Problem(L.T("Moving or deleting sources needs a writable folder: {0}", f.Path), statusCode: 403);
    }
    watch.Save(folders);
    return Results.Ok(new { folders = watch.Folders, status = watch.Status });
}).AdminOnly();
app.MapPost("/api/watch/{id}/scan", (string id) => { watch.ScanNow(id); return Results.Ok(); }).AdminOnly();

// ---------------------------------------------------------------- jobs
app.MapPost("/api/jobs", (AddJobsRequest req, HttpContext ctx) =>
{
    var denied = req.Paths.Where(p => !B(ctx).IsAllowed(p)).ToList();
    if (denied.Count > 0) return Results.Problem(L.T("Outside the allowed media roots: {0}", denied[0]), statusCode: 403);
    if (DenyAdvanced(ctx, req.Settings, paths: req.Paths) is { } noAdvanced) return noAdvanced;
    var jobs = uploads.Once(req.Request, ids => OwnIds(ctx, ids),
        () => queue.AddPaths(req.Paths, req.Settings ?? new JobSettings(), req.Extensions, null, ctx.CurrentUser().OwnerId, req.ForClient).Select(j => j.Id));
    return Results.Ok(new { added = jobs.Count, jobs });
});
// ---------------------------------------------------------------- music (the audio converter)
app.MapPost("/api/music", (AddMusicRequest req, HttpContext ctx) =>
{
    var denied = req.Paths.Where(p => !B(ctx).IsAllowed(p)).ToList();
    if (denied.Count > 0) return Results.Problem(L.T("Outside the allowed media roots: {0}", denied[0]), statusCode: 403);
    var settings = req.Settings ?? MusicFor(ctx.CurrentUser());
    if (settings.OutputFolder is { Length: > 0 } of && !B(ctx).IsWritable(of))
        return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    var jobs = uploads.Once(req.Request, ids => OwnIds(ctx, ids),
        () => queue.AddMusic(req.Paths, settings, ctx.CurrentUser().OwnerId, req.ForClient, req.Picked).Select(j => j.Id));
    return Results.Ok(new { added = jobs.Count, tracks = jobs.Sum(id => queue.Find(id)?.Music?.Tracks.Count ?? 0), jobs });
});
app.MapPost("/api/music/settings", (UpdateMusicRequest req, HttpContext ctx) =>
{
    if (req.Settings.OutputFolder is { Length: > 0 } of && !B(ctx).IsWritable(of))
        return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    queue.UpdateMusic(OwnIds(ctx, req.Ids), req.Settings);
    return Results.Ok();
});
// What the albums lose with their settings, or the selected ones with those of the side column (said before Start).
app.MapPost("/api/music/advice", (MusicAdviceRequest req, HttpContext ctx) =>
{
    bool tried = req is { Settings: not null, Ids.Count: > 0 };
    var jobs = tried ? OwnIds(ctx, req.Ids!).Select(queue.Find).OfType<QueueJob>() : queue.Jobs.Where(ctx.CurrentUser().Sees);
    return Results.Ok(new { advice = KnA.Core.Music.MusicAdvice.ForQueue(jobs, tried ? req.Settings : null) });
});
// ---------------------------------------------------------------- Subsonic libraries (point 7)
// Each account with its own data keeps its own; administrators (and a server without accounts) the shared list.
List<KnA.Core.Music.SubsonicAccount> SubsonicOf(AppUser u) => u.HasOwnData ? userData.SettingsOf(u.Id).Subsonic ?? [] : queue.Settings.Subsonic;
var subsonicHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
app.MapGet("/api/subsonic", (HttpContext ctx) => Results.Ok(new { accounts = KnA.Core.Music.SubsonicAccounts.Public(SubsonicOf(ctx.CurrentUser())),
    clientMode = true }));   // converts for the desktop apps too (ForClient below): an app asks before it relies on it
app.MapPut("/api/subsonic", (SubsonicSaveRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    // the folder results are written back into: inside the folders this account may write, like any output folder
    if (req.Accounts.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.WriteFolder) && !B(ctx).IsWritable(a.WriteFolder!.Trim())) is { } outside)
        return Results.Problem(L.T("The music folder of {0} is outside the folders KnA may write.", outside.Display), statusCode: 403);
    // Read, merge and save in one step: two saves at the same time never lose each other's change.
    List<KnA.Core.Music.SubsonicAccount> merged = [];
    if (user.HasOwnData)
        userData.UpdateSettings(user.Id, s => s with { Subsonic = merged = KnA.Core.Music.SubsonicAccounts.Merge(s.Subsonic ?? [], req.Accounts) });
    else lock (subsonicLock)
    {
        merged = KnA.Core.Music.SubsonicAccounts.Merge(queue.Settings.Subsonic, req.Accounts);
        queue.Settings.Subsonic = merged;
        queue.SaveSettings();
    }
    return Results.Ok(new { accounts = KnA.Core.Music.SubsonicAccounts.Public(merged) });
});
// The test makes the server contact any address typed: administrators only (asked by the user, 2026-12-12).
app.MapPost("/api/subsonic/test", async (KnA.Core.Music.SubsonicAccount account, HttpContext ctx, CancellationToken ct) =>
    Results.Ok(await KnA.Core.Music.SubsonicCheck.TestAsync(subsonicHttp, account,
        KnA.Core.Music.SubsonicAccounts.SecretFor(SubsonicOf(ctx.CurrentUser()), account), ct))).AdminOnly();
// Browsing and converting: the server contacts the library saved in the account. Whether a user's own address may be
// contacted is decided here and only here (SubsonicDenied), so a rule (administrators only, allowed addresses) fits in one place.
var subsonicDownloads = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
// Default (2026-12-19, to confirm with the user): administrators' libraries are not limited; a user's own library is
// read only when an administrator allowed its server in Settings → Subsonic libraries (empty list: none).
string? SubsonicRefusal(bool admin, string url) => admin || KnA.Core.Music.SubsonicAccess.Allowed(url, queue.Settings.SubsonicAllowedHosts) ? null
    : L.T("An administrator has not allowed this Subsonic server for users: ask them to add {0} in Settings → Subsonic libraries.", SubsonicHost(url));
static string SubsonicHost(string url) { try { return KnA.Core.Music.SubsonicClient.NormalizeUrl(url).Authority; } catch (KnA.Core.Music.SubsonicException) { return url; } }
IResult? SubsonicDenied(HttpContext ctx, KnA.Core.Music.SubsonicAccount account) =>
    SubsonicRefusal(ctx.CurrentUser().IsAdmin, account.Url) is { } why ? Results.Problem(why, statusCode: 403) : null;
app.MapGet("/api/subsonic/allowed", () => Results.Ok(new { hosts = queue.Settings.SubsonicAllowedHosts })).AdminOnly();
app.MapPut("/api/subsonic/allowed", (SubsonicAllowedRequest req) =>
{
    queue.Settings.SubsonicAllowedHosts = req.Hosts.Select(h => h.Trim()).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    queue.SaveSettings();
    return Results.Ok(new { hosts = queue.Settings.SubsonicAllowedHosts });
}).AdminOnly();
KnA.Core.Music.SubsonicClient? SubsonicClientOf(IReadOnlyList<KnA.Core.Music.SubsonicAccount> list, string id, HttpClient http) =>
    list.FirstOrDefault(a => a.Id == id) is { Secret: { Length: > 0 } secret } a ? new KnA.Core.Music.SubsonicClient(http, a.Url, a.Auth, a.User, secret) : null;
// a job converts with its owner's library (the shared ones for administrators' jobs)
queue.SubsonicClients = (job, id) =>
{
    var owner = job.Owner is { } o ? accounts.Find(o) is { } acc ? AppUser.From(acc) : null : AppUser.Everybody;
    if (owner is null) return null;
    var list = SubsonicOf(owner);
    if (list.FirstOrDefault(a => a.Id == id) is { } account && SubsonicRefusal(owner.IsAdmin, account.Url) is { } why) throw new InvalidOperationException(why);
    return SubsonicClientOf(list, id, subsonicDownloads);
};
// Can KnA write into a library's music folder (a folder of the server, or one over SFTP / SMB)? A temporary file, made
// and removed. For SFTP the host key seen is returned, to be pinned when the library is saved.
app.MapPost("/api/subsonic/writetest", async (KnA.Core.Music.SubsonicAccount account, HttpContext ctx, CancellationToken ct) =>
{
    var user = ctx.CurrentUser();
    if (account.Remote is { Host.Length: > 0 } remote)
    {
        if (SubsonicRefusal(user.IsAdmin, remote.Host + ":" + remote.EffectivePort) is { } refused) return Results.Ok(new { ok = false, message = refused });
        remote = KnA.Core.Music.SubsonicAccounts.RemoteFor(SubsonicOf(user), account)!;
        if (string.IsNullOrEmpty(remote.Secret) && !remote.UsesKey) return Results.Ok(new { ok = false, message = L.T("Enter the password of the SFTP / SMB account.") });
        await using var folder = KnA.Core.Music.SubsonicFolders.Of(null, remote, remote.Secret)!;
        var why = await folder.TestAsync(ct);
        return Results.Ok(new { ok = why is null, message = why ?? L.T("KnA can write into this folder."), hostKey = (folder as KnA.Core.Music.SftpSubsonicFolder)?.SeenHostKey });
    }
    if (account.WriteFolder is not { Length: > 0 } f || !B(ctx).IsWritable(f.Trim()))
        return Results.Ok(new { ok = false, message = L.T("Outside the folders KnA may write."), hostKey = (string?)null });
    var local = KnA.Core.Music.SubsonicWriteBack.Test(f.Trim());
    return Results.Ok(new { ok = local is null, message = local ?? L.T("KnA can write into this folder."), hostKey = (string?)null });
});
// a job writes back with its owner's library folder: over SFTP / SMB only to servers that owner may reach
queue.SubsonicFolders = (job, id) =>
{
    var owner = job.Owner is { } o ? accounts.Find(o) is { } acc ? AppUser.From(acc) : null : AppUser.Everybody;
    if (owner is null || SubsonicOf(owner).FirstOrDefault(a => a.Id == id) is not { } account) return null;
    if (account.Remote is { Host.Length: > 0 } r && SubsonicRefusal(owner.IsAdmin, r.Host + ":" + r.EffectivePort) is { } why) throw new InvalidOperationException(why);
    return KnA.Core.Music.SubsonicFolders.Of(account.WriteFolder, account.Remote, account.Remote?.Secret);
};
app.MapGet("/api/subsonic/{account}/browse", async (string account, string view, string? id, string? q, HttpContext ctx, CancellationToken ct) =>
{
    var list = SubsonicOf(ctx.CurrentUser());
    if (list.FirstOrDefault(a => a.Id == account) is not { } acc) return Results.NotFound();
    if (SubsonicDenied(ctx, acc) is { } denied) return denied;
    if (SubsonicClientOf(list, account, subsonicHttp) is not { } c)
        return Results.Problem(L.T("No password is saved for this library: edit it and enter it again."), statusCode: 409);
    try
    {
        return view switch
        {
            "artists" => Results.Ok(new { artists = await c.ArtistsAsync(ct) }),
            "artist" when id is not null => await c.ArtistAsync(id, ct) is var (artist, albums) ? Results.Ok(new { title = artist.Name, albums }) : Results.NotFound(),
            "album" when id is not null => await c.AlbumAsync(id, ct) is var (album, songs) ? Results.Ok(new { title = album.Name, album, songs }) : Results.NotFound(),
            "search" => await c.SearchAsync(q ?? "", 50, ct) is var f ? Results.Ok(new { artists = f.Artists, albums = f.Albums, songs = f.Songs }) : Results.NotFound(),
            "starred" => await c.StarredAsync(ct) is var s ? Results.Ok(new { artists = s.Artists, albums = s.Albums, songs = s.Songs }) : Results.NotFound(),
            "playlists" => Results.Ok(new { playlists = await c.PlaylistsAsync(ct) }),
            "playlist" when id is not null => await c.PlaylistAsync(id, ct) is var (pl, entries) ? Results.Ok(new { title = pl.Name, playlist = pl, songs = entries }) : Results.NotFound(),
            _ => Results.BadRequest(),
        };
    }
    catch (KnA.Core.Music.SubsonicException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});
app.MapPost("/api/subsonic/{account}/convert", async (string account, SubsonicConvertRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var user = ctx.CurrentUser();
    var list = SubsonicOf(user);
    if (list.FirstOrDefault(a => a.Id == account) is not { } acc) return Results.NotFound();
    if (SubsonicDenied(ctx, acc) is { } denied) return denied;
    if (SubsonicClientOf(list, account, subsonicHttp) is not { } c)
        return Results.Problem(L.T("No password is saved for this library: edit it and enter it again."), statusCode: 409);
    var settings = req.Settings ?? MusicFor(user);
    if (settings.OutputFolder is { Length: > 0 } of && !B(ctx).IsWritable(of))
        return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    if (req.Delivery != KnA.Core.Music.SubsonicDelivery.Download)
    {
        if (!acc.CanWriteBack || acc.Remote is null && !B(ctx).IsWritable(acc.WriteFolder!))
            return Results.Problem(L.T("Set the library's music folder (as KnA sees it) to write results back."), statusCode: 400);
        if (acc.Remote is { Host.Length: > 0 } r && SubsonicRefusal(user.IsAdmin, r.Host + ":" + r.EffectivePort) is { } refused)
            return Results.Problem(refused, statusCode: 403);
        if (KnA.Core.Music.SubsonicImport.DeliveryProblem(acc, req.Delivery) is { } why) return Results.Problem(why, statusCode: 409);
    }
    var staging = KnA.Core.Music.SubsonicImport.StagingRoot(store.DataDirectory);
    try
    {
        var jobs = await KnA.Core.Music.SubsonicImport.JobsAsync(c, staging, acc, req.Kind, req.Ids, settings, ct, req.Delivery);
        if (req.ForClient) KnA.Core.Music.SubsonicImport.ForClient(jobs, uploads.DefaultFolder);
        var added = queue.AddSubsonic(jobs, user.OwnerId);
        return Results.Ok(new { added = added.Count, tracks = added.Sum(j => j.Music!.Tracks.Count), jobs = added.Select(j => j.Id),
            home = added.Where(j => j.ForClient).Select(j => new { j.Id, name = j.FileName }) });
    }
    catch (KnA.Core.Music.SubsonicException ex) { return Results.Problem(ex.Message, statusCode: 502); }
    catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
});
// ---------------------------------------------------------------- Subsonic automatic rules (slice 7.S5)
// Each account's rules work on its own libraries (administrators: the shared ones) and queue jobs as that account.
List<KnA.Core.Music.SubsonicRule> RulesOf(AppUser u) => u.HasOwnData ? userData.SettingsOf(u.Id).SubsonicRules ?? [] : queue.Settings.SubsonicRules;
var subsonicRules = new KnA.Core.Music.SubsonicRuleService(queue, new KnA.Core.Music.SubsonicRuleStore(store.DataDirectory), () =>
{
    var shared = queue.Settings.Subsonic;
    var entries = queue.Settings.SubsonicRules.Select(r => new KnA.Core.Music.SubsonicRuleService.Entry(null, r, shared.FirstOrDefault(a => a.Id == r.AccountId), queue.Settings.Music, KnA.Core.Music.MusicPresets.Destinations(queue.Settings.MusicPresets))).ToList();
    foreach (var v in accounts.All.Where(v => !v.IsAdmin && !v.Disabled))
    {
        if (accounts.Find(v.Id) is not { } acc) continue;
        var user = AppUser.From(acc);
        var mine = userData.SettingsOf(v.Id);
        foreach (var r in mine.SubsonicRules ?? [])
            entries.Add(new(v.Id, r, (mine.Subsonic ?? []).FirstOrDefault(a => a.Id == r.AccountId), MusicFor(user), MusicDestinationsOf(user)));
    }
    return entries;
}, (owner, account) =>
{
    // a user's library: only from the servers an administrator allowed (the same rule as browsing it)
    if (owner is not null && SubsonicRefusal(false, account.Url) is { } why) throw new InvalidOperationException(why);
    return account.Secret is { Length: > 0 } secret ? new KnA.Core.Music.SubsonicClient(subsonicHttp, account.Url, account.Auth, account.User, secret) : null;
});
app.Lifetime.ApplicationStopping.Register(subsonicRules.Dispose);
KnA.Core.Music.SubsonicRuleService.Entry EntryOf(AppUser u, KnA.Core.Music.SubsonicRule r) =>
    new(u.OwnerId is { } o && u.HasOwnData ? o : null, r, SubsonicOf(u).FirstOrDefault(a => a.Id == r.AccountId), MusicFor(u), MusicDestinationsOf(u));
object RulesView(AppUser u)
{
    var rules = RulesOf(u);
    return new
    {
        rules,
        states = rules.ToDictionary(r => r.Id, r => subsonicRules.Store.Peek(r.Id) is { } st
            ? new { st.LastRun, st.LastMessage, st.LastFailed, log = st.Log.Take(50), done = st.Done.Count } : null),
    };
}
// a rule's problem as this account would save it (null: fine)
string? RuleProblem(HttpContext ctx, KnA.Core.Music.SubsonicRule r)
{
    var user = ctx.CurrentUser();
    var list = SubsonicOf(user);
    if (KnA.Core.Music.SubsonicRules.Problem(r, list, MusicDestinationsOf(user)) is { } why) return why;
    var acc = list.First(a => a.Id == r.AccountId);
    if (SubsonicRefusal(user.IsAdmin, acc.Url) is { } refused) return refused;
    if (r.Delivery != KnA.Core.Music.SubsonicDelivery.Download)
    {
        if (acc.Remote is null && !B(ctx).IsWritable(acc.WriteFolder!)) return L.T("Set the library's music folder (as KnA sees it) to write results back.");
        if (acc.Remote is { Host.Length: > 0 } rm && SubsonicRefusal(user.IsAdmin, rm.Host + ":" + rm.EffectivePort) is { } no) return no;
    }
    return null;
}
app.MapGet("/api/subsonic/rules", (HttpContext ctx) => Results.Ok(RulesView(ctx.CurrentUser())));
app.MapPut("/api/subsonic/rules", (SubsonicRulesRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    var old = RulesOf(user).Select(r => System.Text.Json.JsonSerializer.Serialize(r)).ToHashSet();
    // only the rules that changed are checked again (a library offline must not block removing another rule)
    foreach (var r in req.Rules.Where(r => !old.Contains(System.Text.Json.JsonSerializer.Serialize(r))))
        if (RuleProblem(ctx, r) is { } why) return Results.Problem($"{r.Name}: {why}", statusCode: 400);
    if (req.Rules.Select(r => r.Id).Distinct().Count() != req.Rules.Count) return Results.Problem("Duplicate rule id.", statusCode: 400);
    if (user.HasOwnData) userData.UpdateSettings(user.Id, s => s with { SubsonicRules = req.Rules });
    else lock (subsonicLock) { queue.Settings.SubsonicRules = req.Rules; queue.SaveSettings(); }
    return Results.Ok(RulesView(user));
});
app.MapPost("/api/subsonic/rules/dryrun", async (KnA.Core.Music.SubsonicRule rule, HttpContext ctx, CancellationToken ct) =>
{
    var user = ctx.CurrentUser();
    if (RuleProblem(ctx, rule) is { } why) return Results.Problem(why, statusCode: 400);
    // a rule being edited keeps what its saved version did, so the dry run shows what turning it on would do
    var run = await subsonicRules.RunAsync(EntryOf(user, rule), dryRun: true, ct);
    return Results.Ok(new
    {
        run.Message, run.Looked, run.Existing,
        albums = run.Matches.Select(m => new { m.Album.Id, m.Album.Name, m.Album.Artist, m.Album.Year, songs = m.Songs.Count, m.Why }),
    });
});
app.MapPost("/api/subsonic/rules/{id}/run", async (string id, HttpContext ctx, CancellationToken ct) =>
{
    var user = ctx.CurrentUser();
    if (RulesOf(user).FirstOrDefault(r => r.Id == id) is not { } rule) return Results.NotFound();
    var run = await subsonicRules.RunAsync(EntryOf(user, rule), dryRun: false, CancellationToken.None);
    return Results.Ok(new { run.Message, queued = run.Matches.Count, view = RulesView(user) });
});
app.MapArr(queue, browser);   // Radarr, Sonarr, Lidarr (point 8)
// ---------------------------------------------------------------- Autotagger (slice 7.A1b): MusicBrainz review list
// KNA_MUSICBRAINZ_URL: a MusicBrainz mirror of your own (the default is musicbrainz.org)
var musicBrainz = new KnA.Core.Music.MusicBrainzClient(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, Environment.GetEnvironmentVariable("KNA_MUSICBRAINZ_URL") is { Length: > 0 } mbUrl ? mbUrl : null);
var coverArt = new KnA.Core.Music.CoverArtClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, Environment.GetEnvironmentVariable("KNA_COVERART_URL") is { Length: > 0 } caaUrl ? caaUrl : null);
// each account undoes only its own writes (administrators: the shared list)
KnA.Core.Music.TagUndoStore UndoOf(AppUser u) => new(u.HasOwnData ? userData.FolderOf(u.Id) : store.DataDirectory);
// the formats only foobar2000 reads, or every one when an administrator asked for it (Settings → foobar2000)
KnA.Core.Music.FoobarTags FoobarTagsNow() => new(queue.Settings.Foobar2000Path, queue.Settings.Foobar2000Tags);
object CandidateView(KnA.Core.Music.TagCandidate c) => new
{
    c.Release.Id, c.Release.Title, c.Release.Artist, c.Release.Date, c.Release.Country, c.Release.Status, c.Release.Label,
    c.Release.CatalogNumber, c.Release.Barcode, c.Release.Disambiguation, c.Release.HasFront, formats = c.Release.Formats, tracks = c.Release.Tracks.Count(),
    c.Score, c.Certain, c.Notes,
    pairs = c.Pairs.Select(p => new
    {
        p.Local.Path, name = Path.GetFileName(p.Local.Path), current = p.Local.Title, seconds = p.Local.Seconds,
        title = p.Track?.Title, artist = p.Track?.Artist, disc = p.Track?.Disc, number = p.Track?.Number, difference = p.LengthDifference,
    }),
};
// AcoustID (slice 7.A2b): the application key (admins / $ACOUSTID_CLIENT_KEY / the release's), each account's user key
var acoustIdHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
var acoustIdUrl = Environment.GetEnvironmentVariable("KNA_ACOUSTID_URL") is { Length: > 0 } aidUrl ? aidUrl : null;
string? AcoustIdUserKeyOf(AppUser u) => u.HasOwnData ? userData.SettingsOf(u.Id).AcoustIdUserKey : queue.Settings.AcoustIdUserKey;
void SetAcoustIdUserKey(AppUser u, string? key)
{
    if (u.HasOwnData) userData.UpdateSettings(u.Id, s => s with { AcoustIdUserKey = key });
    else lock (subsonicLock) { queue.Settings.AcoustIdUserKey = key; queue.SaveSettings(); }
}
string? Fpcalc() => KnA.Core.Tools.FfmpegLocator.LocateFpcalc(store.DataDirectory);
KnA.Core.Music.FingerprintSource? FingerprintsFor(AppUser u) =>
    KnA.Core.Music.AcoustIdClient.ClientKey(queue.Settings.AcoustIdClientKey) is { } client && (Fpcalc() is not null || queue.Tools is not null)
        ? new(new KnA.Core.Music.AcoustIdClient(acoustIdHttp, client, AcoustIdUserKeyOf(u), acoustIdUrl), Fpcalc(), queue.Tools?.Ffmpeg) : null;
var acoustIdLinks = new System.Collections.Concurrent.ConcurrentDictionary<Guid, string>();   // pending user keys, per account
// a job's automatic tags use its owner's AcoustID link
queue.Fingerprints = job => (job.Owner is { } o ? accounts.Find(o) is { } acc ? AppUser.From(acc) : null : AppUser.Everybody) is { } owner ? FingerprintsFor(owner) : null;
app.MapGet("/api/tagger/acoustid", (HttpContext ctx) =>
{
    var u = ctx.CurrentUser();
    return Results.Ok(new
    {
        appKey = KnA.Core.Music.AcoustIdClient.ClientKey(queue.Settings.AcoustIdClientKey) is not null,
        ownAppKey = queue.Settings.AcoustIdClientKey is { Length: > 0 },
        linked = AcoustIdUserKeyOf(u) is { Length: > 0 },
        fingerprinter = Fpcalc() is not null ? "fpcalc" : queue.Tools is not null ? "ffmpeg" : null,
    });
});
app.MapPut("/api/tagger/acoustid", (AcoustIdKeyRequest req) =>
{
    queue.Settings.AcoustIdClientKey = req.ClientKey?.Trim() is { Length: > 0 } k ? k : null;
    queue.SaveSettings();
    return Results.Ok();
}).AdminOnly();
// ---- foobar2000 (point 7, slice 7.F1): the user's own install on the server's machine, never shipped by KnA
async Task<object> Foobar2000State()
{
    var fb = KnA.Core.Tools.Foobar2000.Find(queue.Settings.Foobar2000Path);
    var hello = await new KnA.Core.Music.Foobar2000Companion(KnA.Core.Settings.AppEnv.Get("FOOBAR2000_PIPE")).HelloAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
    return new
    {
        path = queue.Settings.Foobar2000Path,
        tags = queue.Settings.Foobar2000Tags,
        companion = hello?.Component,
        companionInstalled = fb?.UserComponents.Contains("foo_kna", StringComparer.OrdinalIgnoreCase) == true,
        companionOutdated = fb is not null && KnA.Core.Tools.Foobar2000.BundledCompanion() is { } bundled && KnA.Core.Tools.Foobar2000.CompanionOutdated(fb, bundled),
        companionPackage = KnA.Core.Tools.Foobar2000.BundledCompanion() is not null,
        found = fb is null ? null : new
        {
            fb.Folder, fb.Version, fb.Architecture, fb.Portable, fb.Profile, fb.Bundled, fb.UserComponents, fb.ExtraFormats, fb.Source,
        },
    };
}
app.MapGet("/api/foobar2000", async () => Results.Ok(await Foobar2000State())).AdminOnly();
// the DSP choices for the music panel (any signed-in user: the presets' names only)
app.MapGet("/api/foobar2000/dsp", async () =>
{
    var hello = await new KnA.Core.Music.Foobar2000Companion(KnA.Core.Settings.AppEnv.Get("FOOBAR2000_PIPE")).HelloAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
    return Results.Ok(new { available = hello is not null, presets = hello?.DspPresets ?? [] });
});
app.MapPost("/api/foobar2000/install", async () =>
{
    if (KnA.Core.Tools.Foobar2000.Find(queue.Settings.Foobar2000Path) is not { } fb) return Results.Problem(L.T("foobar2000 was not found (Settings → foobar2000)."), statusCode: 409);
    if (KnA.Core.Tools.Foobar2000.BundledCompanion() is not { } package) return Results.Problem(L.T("foo_kna comes with KnA's Windows and macOS packages; this copy of KnA does not have it."), statusCode: 409);
    try { KnA.Core.Tools.Foobar2000.InstallCompanion(fb, package); }
    catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException) { return Results.Problem(ex.Message, statusCode: 409); }
    return Results.Ok(await Foobar2000State());
}).AdminOnly();
// foobar2000's own converter presets, added to the administrators' music presets (slice 7.F5)
app.MapGet("/api/foobar2000/presets", () => Results.Ok(
    KnA.Core.Music.FoobarPresets.List(KnA.Core.Tools.Foobar2000.Find(queue.Settings.Foobar2000Path))
        .Select(p => new { p.Name, p.Problem, p.Notes, label = p.Settings?.Label }))).AdminOnly();
app.MapPost("/api/foobar2000/presets", (FoobarImportRequest req) =>
{
    var presets = KnA.Core.Music.FoobarPresets.List(KnA.Core.Tools.Foobar2000.Find(queue.Settings.Foobar2000Path));
    int added;
    lock (musicPresetLock)
    {
        (queue.Settings.MusicPresets, added) = KnA.Core.Music.FoobarPresets.Import(queue.Settings.MusicPresets, presets, req.Names);
        queue.SaveSettings();
    }
    PresetsChanged();
    return Results.Ok(new { added });
}).AdminOnly();
app.MapPut("/api/foobar2000", async (Foobar2000Request req) =>
{
    queue.Settings.Foobar2000Path = req.Path?.Trim() is { Length: > 0 } p ? p : null;
    if (req.Tags is { } tags) queue.Settings.Foobar2000Tags = tags;
    queue.SaveSettings();
    return Results.Ok(await Foobar2000State());
}).AdminOnly();
app.MapPost("/api/tagger/acoustid/link", async (HttpContext ctx, CancellationToken ct) =>
{
    if (KnA.Core.Music.AcoustIdClient.ClientKey(queue.Settings.AcoustIdClientKey) is not { } client)
        return Results.Problem(L.T("No AcoustID application key: an administrator enters one first."), statusCode: 409);
    try
    {
        var link = await new KnA.Core.Music.AcoustIdClient(acoustIdHttp, client, null, acoustIdUrl).RequestLinkAsync("KnA " + Environment.MachineName, ct);
        acoustIdLinks[ctx.CurrentUser().Id] = link.UserKey;
        return Results.Ok(new { link.Code, link.Url, link.Expires });
    }
    catch (KnA.Core.Music.AcoustIdException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});
app.MapGet("/api/tagger/acoustid/link", async (HttpContext ctx, CancellationToken ct) =>
{
    var u = ctx.CurrentUser();
    if (!acoustIdLinks.TryGetValue(u.Id, out var key) || KnA.Core.Music.AcoustIdClient.ClientKey(queue.Settings.AcoustIdClientKey) is not { } client)
        return Results.Ok(new { state = AcoustIdUserKeyOf(u) is { Length: > 0 } ? "approved" : "unknown" });
    try
    {
        var state = await new KnA.Core.Music.AcoustIdClient(acoustIdHttp, client, null, acoustIdUrl).LinkStatusAsync(key, ct);
        if (state == "approved") SetAcoustIdUserKey(u, key);
        if (state != "pending") acoustIdLinks.TryRemove(u.Id, out _);
        return Results.Ok(new { state });
    }
    catch (KnA.Core.Music.AcoustIdException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});
app.MapDelete("/api/tagger/acoustid/link", (HttpContext ctx) => { SetAcoustIdUserKey(ctx.CurrentUser(), null); return Results.Ok(); });
app.MapPost("/api/tagger/lookup", async (TaggerLookupRequest req, HttpContext ctx, CancellationToken ct) =>
{
    if (!B(ctx).IsAllowed(req.Folder) || !Directory.Exists(req.Folder)) return Results.Problem(L.T("Folder not found or not allowed."), statusCode: 403);
    var problems = new List<string>();
    var tracks = await KnA.Core.Music.AutoTagger.ReadAsync(KnA.Core.Music.AutoTagger.FilesOf(req.Folder), problems, FoobarTagsNow(), ct);
    if (tracks.Count == 0) return Results.Problem(L.T("No music files found") + (problems.Count > 0 ? " · " + string.Join("; ", problems) : ""), statusCode: 404);
    var (album, artist) = KnA.Core.Music.AutoTagger.Query(tracks);
    try
    {
        var candidates = await KnA.Core.Music.AutoTagger.LookupAsync(musicBrainz, tracks, ct: ct, fingerprints: FingerprintsFor(ctx.CurrentUser()), problems: problems);
        return Results.Ok(new
        {
            album, artist, problems, writable = B(ctx).IsWritable(req.Folder),
            files = tracks.Select(t => new { t.Path, name = Path.GetFileName(t.Path), t.Title, t.Artist, t.Album, t.Track, t.Disc, t.Seconds }),
            candidates = candidates.Select(CandidateView),
        });
    }
    catch (KnA.Core.Music.MusicBrainzException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});
app.MapPost("/api/tagger/write", async (TaggerWriteRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var user = ctx.CurrentUser();
    if (!B(ctx).IsWritable(req.Folder) || !Directory.Exists(req.Folder)) return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    var foobar = FoobarTagsNow();
    var tracks = await KnA.Core.Music.AutoTagger.ReadAsync(KnA.Core.Music.AutoTagger.FilesOf(req.Folder), null, foobar, ct);
    try
    {
        var candidate = KnA.Core.Music.AutoTagger.Score(tracks, await musicBrainz.ReleaseAsync(req.ReleaseId, ct));
        var plan = KnA.Core.Music.AutoTagger.Plan(candidate);
        KnA.Core.Music.AutoTagger.Edit(plan, req.Edits);
        var label = $"{candidate.Release.Artist} - {req.Edits?.Album ?? candidate.Release.Title}";
        // the front cover where the album has none (a missing or unreachable cover never stops the tags)
        byte[]? cover = null;
        var notes = new List<string>();
        if ((req.Edits?.Cover ?? true) && candidate.Release.HasFront)
            try { cover = await coverArt.FrontAsync(candidate.Release.Id, ct); }
            catch (KnA.Core.Music.MusicBrainzException ex) { notes.Add(ex.Message); }
        var problems = await KnA.Core.Music.AutoTagger.WriteAsync(plan, UndoOf(user), label, CancellationToken.None, cover, foobar);
        var written = plan.Count - problems.Count;
        problems.AddRange(notes);
        if (foobar.Note is { } note) problems.Add(note);
        return Results.Ok(new { written, problems });
    }
    catch (KnA.Core.Music.MusicBrainzException ex) { return Results.Problem(ex.Message, statusCode: 502); }
});
app.MapGet("/api/tagger/undo", (HttpContext ctx) => Results.Ok(UndoOf(ctx.CurrentUser()).List().Select(e => new { e.Id, e.When, e.Label, files = e.Files.Count })));
app.MapPost("/api/tagger/undo/{id}", async (string id, HttpContext ctx) =>
{
    var undo = UndoOf(ctx.CurrentUser());
    // the files must still be where this account may write
    if (undo.List().FirstOrDefault(e => e.Id == id) is { } e && e.Files.Any(f => !B(ctx).IsWritable(f.Path)))
        return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
    var problems = await undo.UndoAsync(id, FoobarTagsNow());
    return Results.Ok(new { problems, list = undo.List().Select(x => new { x.Id, x.When, x.Label, files = x.Files.Count }) });
});
app.MapPost("/api/jobs/remove", (IdsRequest req, HttpContext ctx) => { queue.Remove(OwnIds(ctx, req.Ids)); return Results.Ok(); });
app.MapPost("/api/jobs/clear", (ClearRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    queue.Remove(queue.Jobs.Where(j => user.Sees(j) && req.Statuses.Contains(j.Status)).Select(j => j.Id));
    return Results.Ok();
});
app.MapPost("/api/jobs/reset", (IdsRequest req, HttpContext ctx) => { queue.Reset(OwnIds(ctx, req.Ids)); return Results.Ok(); });
app.MapPost("/api/jobs/settings", (UpdateJobsRequest req, HttpContext ctx) =>
{
    var ids = OwnIds(ctx, req.Ids);
    if (DenyAdvanced(ctx, req.Settings, jobs: ids.Select(queue.Find).OfType<QueueJob>()) is { } denied) return denied;
    queue.UpdateSettings(ids, _ => req.Settings);
    return Results.Ok();
});
app.MapPost("/api/jobs/{id:guid}/move", (Guid id, MoveRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    queue.Move(id, req.Delta, user.IsAdmin ? null : user.Sees);   // a user moves past their own jobs
    return Results.Ok();
});
app.MapGet("/api/jobs/{id:guid}/log", (Guid id) => queue.Find(id) is { } j ? Results.Text(j.Log) : Results.NotFound());
app.MapGet("/api/jobs/{id:guid}/command", async (Guid id) =>
{
    if (queue.Find(id) is not { } j) return Results.NotFound();
    try { return Results.Text(j.CommandLine ?? await queue.PreviewCommandAsync(j)); }
    catch (Exception ex) { return Results.Text(L.T("Cannot build the command: {0}", ex.Message)); }
});

// Editor: analysis and edits (tracks, external files, trim, settings of this file).
// full=true: the whole analysis (media, tracks, plan) for the desktop app in client mode, which shares the engine's types.
app.MapGet("/api/jobs/{id:guid}/analysis", async (Guid id, bool? full, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    var analysis = await queue.AnalyzeAsync(j, ct);
    return full == true ? Results.Ok(analysis) : Results.Ok(AnalysisDto.From(analysis, j.SourcePath));
});
// Every option of the program that runs for a stream (read from its own help), for the parameter editors.
// "Use the GPU filter instead" (editor, Filters tab): a script filter replaced by the encoder's --vpp-* filter.
app.MapPost("/api/gpu-instead", (GpuInsteadRequest req) => Results.Ok(KnA.Core.Encoding.RigayaFilters.UseGpuInstead(req.Settings, req.Index)));
app.MapPost("/api/tools/options", async (ParameterOptionsRequest req, CancellationToken ct) =>
{
    var (program, options) = await queue.ParameterOptionsAsync(req.Tool, req.Settings, ct);
    return Results.Ok(new { program, options = options.Select(o => new { o.Name, o.Argument, o.Description, o.Values, o.Default, o.Category }),
        categories = KnA.Core.Tools.ToolHelp.Categories.Select(c => new { value = c, label = L.T(c) }) });
});
// Editor: the profile's automatic choices written into the fields (on open, after a profile or preset import).
app.MapPost("/api/jobs/{id:guid}/materialize", async (Guid id, MaterializeRequest req, bool? full, HttpContext ctx, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    var settings = req.Settings ?? j.Settings;
    var edit = req.Edit ?? j.Edit;
    var files = edit.ExternalFiles.Concat(edit.Tracks?.Select(t => t.File) ?? []).Distinct().Where(f => f != j.SourcePath && KnA.Core.Media.Frameserver.KindOf(f) == KnA.Core.Media.FrameserverKind.None);
    if (files.FirstOrDefault(f => !B(ctx).IsAllowed(f)) is { } bad)
        return Results.Problem(L.T("Outside the allowed media roots: {0}", bad), statusCode: 403);
    if (req.Profile is { } kind) (settings, edit) = EditorModel.ApplyProfile(settings, edit, kind);
    if (req.Preset is { Length: > 0 } name)
    {
        var preset = PresetOf(ctx.CurrentUser(), name) ?? throw new KeyNotFoundException(name);
        var parts = (req.Parts ?? []).Aggregate(PresetParts.None, (acc, x) => acc | x);
        (settings, edit) = EditorModel.ApplyPreset(settings, edit, preset, parts == PresetParts.None ? PresetParts.All : parts);
    }
    var (s2, e2, a) = await EditorModel.MaterializeAsync(queue, id, settings, edit, ct);
    return full == true ? Results.Ok(new { settings = s2, edit = e2, full = a })
        : Results.Ok(new { settings = s2, edit = e2, analysis = AnalysisDto.From(a, j.SourcePath) });
});
// Editor: the constant-quality value and speed KnA uses for the settings' quality level (rate control fields).
// Editor (rigaya encoders): expected time of the job with each profile, from the optional GPU benchmark.
app.MapPost("/api/jobs/{id:guid}/gpu-estimate", (Guid id, SizeRequest req) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    return Results.Ok(new { text = j.Media is null ? null : KnA.Core.Encoding.GpuBenchmark.EstimateFor(req.Settings, j.Media, req.Edit ?? j.Edit, queue.Settings.GpuBenchmarks) });
});
app.MapPost("/api/gpu/benchmark", async (GpuBenchmarkRequest req, CancellationToken ct) =>
{
    try { return Results.Ok(await KnA.Core.Encoding.GpuBenchmark.RunAsync(queue, req.Backend, req.Codec, null, ct)); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 400); }
}).AdminOnly();
app.MapPost("/api/jobs/{id:guid}/rate", (Guid id, SizeRequest req) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    var s = req.Settings;
    return Results.Ok(EditorModel.ExplicitRate(queue, s, j.Media?.PrimaryVideo, s.Container ?? s.EffectiveContainer));
});
// Editor: a preset from this file (per-track choices become the job-wide ones for other files).
app.MapPost("/api/jobs/{id:guid}/preset", (Guid id, PresetFromJobRequest req, HttpContext ctx) =>
{
    if (DenyAdvanced(ctx, req.Settings, req.Edit, jobs: queue.Find(id) is { } pj ? [pj] : null) is { } denied) return denied;
    var saved = PresetStoreOf(ctx.CurrentUser()).Save(new Preset(req.Name, null, EditorModel.ForPreset(req.Settings, req.Edit) with { PresetName = req.Name }));
    PresetsChanged();
    return Results.Ok(saved);
});
// The audio encoders available on this server for each codec (the editor's per-track encoder list).
app.MapGet("/api/audio/encoders", () =>
{
    var set = JobRunner.AudioEncodersFor(queue.Settings.Capabilities, queue.Tools);
    return Results.Ok(Enum.GetValues<AudioCodec>().Where(c => c is not (AudioCodec.Auto or AudioCodec.Copy))
        .ToDictionary(c => c.ToString(), c => set.Available(c).Select(e => new { value = e, label = AudioEncoderSet.Describe(e) })));
});
// VapourSynth / AviSynth filter catalogue and the script written from a chain.
app.MapGet("/api/frameserver/catalog", () => Results.Ok(new
{
    sources = KnA.Core.Media.FilterCatalog.Sources.Select(x => new { value = x.Id, label = x.Name }),
    filters = KnA.Core.Media.FilterCatalog.All.Select(f => new
    {
        f.Id, Kind = f.Kind.ToString(), Category = f.EnglishCategory, CategoryLabel = f.Category, f.Name, f.Description, f.Requires,
        f.Plugin, Available = KnA.Core.Tools.VapourSynthRuntime.Has(f.Plugin),
        About = KnA.Core.Media.FilterGuide.About(f.Id),
        Params = f.Params.Select(x => new { x.Name, x.Label, Type = x.Type.ToString(), x.Default, x.Min, x.Max, x.Choices, Help = KnA.Core.Media.FilterGuide.Help(x) }),
        Presets = KnA.Core.Media.FilterPresets.For(f.Id).Select(PresetDto),
    }),
}));
// Presets of the GPU encoder's own filters (--vpp-*); the editor offers those the installed encoder lists.
app.MapGet("/api/vpp/presets", (EncoderBackend? backend) => Results.Ok(VppPresets.All.Select(f => new
{
    f.Option, f.Name, Category = f.EnglishCategory, CategoryLabel = f.Category, f.Description, About = VppPresets.About(f.Option),
    Params = VppPresets.Params(f.Option, backend).Select(x => new { x.Name, x.Label, Type = x.Type.ToString(), x.Default, x.Min, x.Max, x.Choices, x.Help }),
    Presets = f.Presets.Select(p => new { p.Id, p.Name, p.Description, Cost = p.Cost.ToString(), p.CostLabel, p.Value }),
})));
// The recommended order of a catalogue chain and, for each filter out of it, which filter it should follow and why.
// insert: a filter id to add where it belongs first.
app.MapPost("/api/frameserver/order", (KnA.Core.Media.FrameserverSettings fs, string? insert) =>
{
    var chain = fs.Chain ?? [];
    if (insert is { Length: > 0 }) chain = KnA.Core.Media.FilterGuide.Insert(chain, new KnA.Core.Media.FrameserverFilter(insert));
    return Results.Ok(new
    {
        chain,
        recommended = KnA.Core.Media.FilterGuide.Recommended(chain),
        recommendedNames = KnA.Core.Media.FilterGuide.Recommended(chain).Select(x => KnA.Core.Media.FilterCatalog.Get(x.Id)?.Name ?? x.Id),
        isRecommended = KnA.Core.Media.FilterGuide.IsRecommended(chain),
        advice = KnA.Core.Media.FilterGuide.Advice(chain),
    });
});
static object PresetDto(KnA.Core.Media.FilterPreset p) => new { p.Id, p.Name, p.Description, Cost = p.Cost.ToString(), p.CostLabel, p.Values };
app.MapPost("/api/frameserver/script", (KnA.Core.Media.FrameserverSettings fs) => Results.Ok(new { script = fs.EffectiveScript ?? "" }));
// What a maximum file size leaves for each stream of a job.
app.MapPost("/api/jobs/{id:guid}/size", (Guid id, SizeRequest req) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    return queue.SizeBudget(j, req.Settings, req.Edit) is { } b
        ? Results.Ok(new { text = SizePlanner.Describe(b), b.VideoKbps, b.TooSmall })
        : Results.Ok(new { text = (string?)null, VideoKbps = 0, TooSmall = false });
});
// Subtitle OCR of one picture track (PGS) into an SRT next to the source, outside the queue.
app.MapPost("/api/jobs/{id:guid}/ocr", async (Guid id, OcrRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    if (!B(ctx).IsAllowed(req.File)) return Results.Problem(L.T("Outside the allowed media roots: {0}", req.File), statusCode: 403);
    var dir = Path.GetDirectoryName(j.SourcePath) ?? "";
    if (!B(ctx).IsWritable(dir)) return Results.Problem(L.T("Outside the allowed media roots: {0}", dir), statusCode: 403);
    try
    {
        var r = await queue.OcrTrackAsync(j, req.File, req.Stream, req.Language, null, null, ct);
        return Results.Ok(new { path = r.SrtPath, r.Subtitles, r.Pictures, r.Language });
    }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 400); }
});
// ---------------------------------------------------------------- OCR editor (Subtitle Edit's OCR window, in the browser)
object OcrLineDto(KnA.Core.Ocr.OcrLine l) => new { l.Index, start = l.Start.TotalSeconds, end = l.End.TotalSeconds, l.Text, l.Confidence, l.Italic, l.Forced, l.Edited };
app.MapPost("/api/ocr/sessions", async (OcrOpenRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var j = JobOf(ctx, req.JobId) ?? throw new KeyNotFoundException();
    if (!B(ctx).IsAllowed(req.File)) return Results.Problem(L.T("Outside the allowed media roots: {0}", req.File), statusCode: 403);
    var s = await KnA.Core.Ocr.OcrSession.OpenAsync(queue, j, req.File, req.Stream, ct, req.Copy);
    queue.OcrSessions[s.Id] = s;
    return Results.Ok(new { s.Id, count = s.Lines.Count, s.Language, s.Codec, options = queue.Settings.Ocr });
});
app.MapGet("/api/ocr/{sid:guid}", (Guid sid) => queue.OcrSessions.TryGetValue(sid, out var s)
    ? Results.Ok(new { s.Busy, s.Done, lines = s.Lines.Select(OcrLineDto), toCheck = s.Lines.Count(s.ToCheck) }) : Results.NotFound());
app.MapGet("/api/ocr/{sid:guid}/image/{i:int}", (Guid sid, int i) => queue.OcrSessions.TryGetValue(sid, out var s)
    ? Results.File(s.Png(i), "image/png") : Results.NotFound());
app.MapPost("/api/ocr/{sid:guid}/run", (Guid sid, OcrRunRequest req, HttpContext ctx) =>
{
    if (!queue.OcrSessions.TryGetValue(sid, out var s)) return Results.NotFound();
    if (s.Busy) return Results.Ok(new { started = false });
    var options = req.Options ?? queue.Settings.Ocr;
    if (ctx.CurrentUser().IsAdmin)
    {
        queue.Settings.Ocr = options with { Language = null };   // remembered as the server's default (jobs use it too)
        queue.SaveSettings();
    }
    _ = Task.Run(async () => { try { await s.RecognizeAsync(queue, options, req.Only, null, CancellationToken.None); } catch (Exception ex) { Console.Error.WriteLine("OCR: " + ex.Message); } });
    return Results.Ok(new { started = true });
});
app.MapPut("/api/ocr/{sid:guid}/lines/{i:int}", (Guid sid, int i, OcrEditRequest req) =>
{
    if (!queue.OcrSessions.TryGetValue(sid, out var s)) return Results.NotFound();
    s.Edit(i, req.Text, req.Italic, req.Start is { } a ? TimeSpan.FromSeconds(a) : null, req.End is { } b ? TimeSpan.FromSeconds(b) : null);
    return s.Line(i) is { } l ? Results.Ok(OcrLineDto(l)) : Results.NotFound();
});
app.MapPost("/api/ocr/{sid:guid}/replace", (Guid sid, OcrReplaceRequest req) =>
{
    if (!queue.OcrSessions.TryGetValue(sid, out var s)) return Results.NotFound();
    try { return Results.Ok(new { changed = s.Replace(req.Find, req.Replace ?? "", req.Regex, false) }); }
    catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
});
app.MapPost("/api/ocr/{sid:guid}/save", async (Guid sid, bool? use, HttpContext ctx, CancellationToken ct) =>
{
    if (!queue.OcrSessions.TryGetValue(sid, out var s)) return Results.NotFound();
    var path = s.DefaultSrtPath();
    if (!B(ctx).IsWritable(Path.GetDirectoryName(path) ?? "")) return Results.Problem(L.T("Outside the allowed media roots: {0}", path), statusCode: 403);
    if (use == true) await s.UseInJobAsync(queue, path, ct); else await s.SaveAsync(path, ct);
    return Results.Ok(new { path });
});
// The desktop app's OCR editor: every picture of the session in one stream (width, height, length, RGBA — little endian).
app.MapGet("/api/ocr/{sid:guid}/images", async (Guid sid, HttpContext ctx, CancellationToken ct) =>
{
    if (!queue.OcrSessions.TryGetValue(sid, out var s)) return Results.NotFound();
    ctx.Response.ContentType = "application/octet-stream";
    var body = ctx.Response.Body;
    var head = new byte[12];
    foreach (var l in s.Lines)
    {
        BitConverter.TryWriteBytes(head.AsSpan(0, 4), l.Image.Width);
        BitConverter.TryWriteBytes(head.AsSpan(4, 4), l.Image.Height);
        BitConverter.TryWriteBytes(head.AsSpan(8, 4), l.Image.Rgba.Length);
        await body.WriteAsync(head, ct);
        await body.WriteAsync(l.Image.Rgba, ct);
    }
    return Results.Empty;
});
app.MapDelete("/api/ocr/{sid:guid}", (Guid sid) => { queue.OcrSessions.TryRemove(sid, out _); return Results.Ok(); });

// Compressibility check: short samples encoded with these settings predict the final size.
app.MapPost("/api/jobs/{id:guid}/estimate", async (Guid id, SizeRequest req, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    try
    {
        var e = await SizeEstimator.EstimateAsync(queue, j, req.Settings, req.Edit ?? j.Edit, ct: ct);
        return Results.Ok(new { text = e.Describe(), e.Bytes, estimate = e });
    }
    catch (InvalidOperationException ex) { return Results.Ok(new { text = ex.Message, Bytes = 0L }); }
});
// Quality check (Pro): VMAF / SSIM of a few encoded seconds against the picture before the encoder.
app.MapPost("/api/jobs/{id:guid}/quality", async (Guid id, SizeRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var j = JobOf(ctx, id) ?? throw new KeyNotFoundException();
    try
    {
        var r = await QualityCheck.RunAsync(queue, j, req.Settings, req.Edit ?? j.Edit, ct: ct);
        return Results.Ok(new { text = r.Describe(), report = r });
    }
    catch (InvalidOperationException ex) { return Results.Ok(new { text = ex.Message }); }
});
app.MapPut("/api/jobs/{id:guid}/edit", async (Guid id, EditRequest req, bool? full, HttpContext ctx, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    // The script KnA writes for the job itself (VapourSynth reading a CPU encode) is in its data folder, not a media root.
    var ownScript = Path.Combine(queue.Store.DataDirectory, "scripts", j.Id.ToString("N"));
    var files = req.Edit.ExternalFiles.Concat(req.Edit.Tracks?.Select(t => t.File) ?? []).Distinct()
        .Where(f => f != j.SourcePath && !(KnA.Core.Media.Frameserver.KindOf(f) != KnA.Core.Media.FrameserverKind.None
                                           && Path.ChangeExtension(Path.GetFullPath(f), null) == ownScript));
    if (files.FirstOrDefault(f => !B(ctx).IsAllowed(f)) is { } bad)
        return Results.Problem(L.T("Outside the allowed media roots: {0}", bad), statusCode: 403);
    if (req.Edit.OutputFolder is { Length: > 0 } of && !B(ctx).IsWritable(of))
        return Results.Problem(L.T("Outside the allowed media roots: {0}", of), statusCode: 403);
    if (DenyAdvanced(ctx, req.Settings, req.Edit, jobs: [j], paths: files) is { } denied) return denied;
    var a = await queue.SetEditAsync(id, req.Edit, ct, req.Settings);
    return full == true ? Results.Ok(a) : Results.Ok(AnalysisDto.From(a, j.SourcePath));
});

// A server without room for the result: the encoded video goes back in pieces while it is written. The desktop app asks
// for the list, downloads each finished piece, checks it and says so; only then the piece is deleted here.
QueueJob? PiecesJob(HttpContext ctx, Guid id) => JobOf(ctx, id) is { ReturnPieces: true } j ? j : null;
app.MapGet("/api/jobs/{id:guid}/pieces", (Guid id, HttpContext ctx) =>
    PiecesJob(ctx, id) is { } j ? Results.Ok(ResultPieces.For(j, queue.Store).View) : Results.NotFound());
app.MapGet("/api/jobs/{id:guid}/pieces/{index:int}", (Guid id, int index, HttpContext ctx) =>
    PiecesJob(ctx, id) is { } j && ResultPieces.For(j, queue.Store).PathOf(index) is { } path
        ? Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true) : Results.NotFound());
app.MapPost("/api/jobs/{id:guid}/pieces/{index:int}/collected", (Guid id, int index, PieceCollected req, HttpContext ctx) =>
    PiecesJob(ctx, id) is not { } j ? Results.NotFound()
    : ResultPieces.For(j, queue.Store).Collected(req.Session, index) ? Results.Ok()
    : Results.Problem(L.T("Not a piece of this encode."), statusCode: 409));
// The desktop app lost pieces it had taken: the encode starts over (the only way to have them again).
app.MapPost("/api/jobs/{id:guid}/pieces/restart", async (Guid id, HttpContext ctx) =>
{
    if (PiecesJob(ctx, id) is not { } j) return Results.NotFound();
    if (j == queue.CurrentJob)
    {
        queue.StopJobs(x => x == j);
        for (int i = 0; i < 100 && j == queue.CurrentJob; i++) await Task.Delay(100);
        if (j == queue.CurrentJob) return Results.Problem(L.T("The file is being processed."), statusCode: 409);
    }
    ResultPieces.For(j, queue.Store).Restart();
    queue.Reset([id]);
    queue.Start(x => x == j);
    return Results.Ok();
});

// Desktop app in client mode: the result is home. The server forgets the job and deletes what it kept only for that
// client: the uploaded source and its result (files of the server's own folders stay).
app.MapPost("/api/jobs/{id:guid}/collected", (Guid id, HttpContext ctx) =>
{
    var j = JobOf(ctx, id) ?? throw new KeyNotFoundException();
    if (j == queue.CurrentJob) return Results.Problem(L.T("The file is being processed."), statusCode: 409);
    outbox.Forget(j, B(ctx).IsWritable);
    return Results.Ok();
});

// The account's outbox: the results its desktop apps have not collected yet, the policy, and what was deleted unclaimed.
app.MapGet("/api/outbox", (HttpContext ctx) => outbox.View(ctx.CurrentUser().Sees, id => accounts.Find(id)?.Name));
// The web UI deletes a waiting result by hand (its desktop app will not get it).
app.MapDelete("/api/outbox/{id:guid}", (Guid id, HttpContext ctx) =>
{
    var j = JobOf(ctx, id) ?? throw new KeyNotFoundException();
    if (!Outbox.Waiting(j)) return Results.Problem(L.T("This result is not waiting for a desktop app."), statusCode: 409);
    outbox.Forget(j, B(ctx).IsWritable);
    return Results.Ok();
});
// The desktop app has told its user about these deleted results.
app.MapPost("/api/outbox/acknowledge", (IdsRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    outbox.Acknowledge(req.Ids, e => user.IsAdmin || e.Owner == user.Id);
    return Results.Ok();
});

app.MapPost("/api/jobs/{id:guid}/split-segments", (Guid id) =>
    Results.Ok(queue.SplitSegments(id).Select(j => j.Id)));

// Previews (cached PNG/JPEG/MP4 files).
app.MapGet("/api/jobs/{id:guid}/preview/frame", async (Guid id, double t, bool? final, int? w, CancellationToken ct) =>
    Results.File(await queue.Preview.FrameAsync(id, t, final ?? true, Math.Clamp(w ?? 1280, 160, 3840), ct), "image/png"));
// Before / after one filter (the editor's comparison): a VapourSynth / AviSynth catalogue filter or a GPU filter (--vpp-*).
app.MapPost("/api/jobs/{id:guid}/preview/filter", async (Guid id, bool? after, FilterPreviewRequest req, HttpContext ctx, CancellationToken ct) =>
{
    var j = JobOf(ctx, id) ?? throw new KeyNotFoundException();
    // A hand-written custom line or GPU option runs on the server like in the job: the same rule as saving it.
    var s = req.Settings ?? j.Settings;
    var check = s with { Frameserver = req.Frameserver ?? s.Frameserver, Encoder = s.Encoder with { GpuFilters = req.Vpp ?? s.Encoder.GpuFilters } };
    if (DenyAdvanced(ctx, check, jobs: [j]) is { } denied) return denied;
    return Results.File(await queue.Preview.FilterFrameAsync(id, req, after ?? true, ct), "image/png");
});
app.MapGet("/api/jobs/{id:guid}/preview/thumb", async (Guid id, double t, int? w, CancellationToken ct) =>
    Results.File(await queue.Preview.ThumbnailAsync(id, t, Math.Clamp(w ?? 192, 64, 640), ct), "image/jpeg"));
app.MapGet("/api/jobs/{id:guid}/preview/waveform", async (Guid id, string file, int stream, int? w, int? h, CancellationToken ct) =>
{
    var j = queue.Find(id) ?? throw new KeyNotFoundException();
    if (file != j.SourcePath && !j.Edit.ExternalFiles.Contains(file)) return Results.Problem("Unknown file", statusCode: 403);
    return Results.File(await queue.Preview.WaveformAsync(id, file, stream, Math.Clamp(w ?? 1600, 200, 4000), Math.Clamp(h ?? 100, 40, 400), ct), "image/png");
});
app.MapGet("/api/jobs/{id:guid}/preview/clip", async (Guid id, double t, double? len, CancellationToken ct) =>
    Results.File(await queue.Preview.ClipAsync(id, t, len ?? 6, ct), "video/mp4", enableRangeProcessing: true));
app.MapGet("/api/jobs/{id:guid}/cropdetect", async (Guid id, CancellationToken ct) =>
    Results.Ok(await queue.Preview.DetectCropAsync(id, ct)));

// ---------------------------------------------------------------- queue control
// One engine encodes every account's jobs in queue order. A user starts it (their stopped jobs go on), stops only
// their own jobs (the others go on) and pauses only while their own file is being encoded; administrators control all.
app.MapPost("/api/queue/start", (HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    try { if (user.IsAdmin) queue.Start(); else queue.Start(user.Sees); return Results.Ok(); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 409); }
});
app.MapPost("/api/queue/stop", async (HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    if (user.IsAdmin) await queue.StopAsync(); else queue.StopJobs(user.Sees);
    return Results.Ok();
});
IResult? DenyOthersJob(HttpContext ctx) =>
    queue.CurrentJob is { } current && !ctx.CurrentUser().Sees(current)
        ? Results.Problem(L.T("The file being encoded belongs to another account: only an administrator can pause it."), statusCode: 403) : null;
app.MapPost("/api/queue/pause", (HttpContext ctx) => { if (DenyOthersJob(ctx) is { } d) return d; queue.Pause(); return Results.Ok(); });
app.MapPost("/api/queue/resume", (HttpContext ctx) => { if (DenyOthersJob(ctx) is { } d) return d; queue.Resume(); return Results.Ok(); });

// ---------------------------------------------------------------- presets & wizard
// Users save and delete their own presets (one with a shared preset's name takes its place for them); administrators
// manage the shared ones, which every account sees, and every account's own (Settings → Accounts).
app.MapGet("/api/presets", (HttpContext ctx) => PresetsFor(ctx.CurrentUser()));
app.MapPost("/api/presets", (Preset p, HttpContext ctx) =>
{
    if (DenyAdvanced(ctx, p.Settings) is { } denied) return denied;
    var saved = PresetStoreOf(ctx.CurrentUser()).Save(p);
    PresetsChanged();
    return Results.Ok(saved);
});
app.MapDelete("/api/presets/{name}", (string name, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    if (user.HasOwnData && !userData.PresetsOf(user.Id).User.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        && queue.Presets.User.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        return Results.Problem(L.T("\"{0}\" is a shared preset: only an administrator can delete it.", name), statusCode: 403);
    var ok = PresetStoreOf(user).Delete(name);
    PresetsChanged();
    return ok ? Results.Ok() : Results.NotFound();
});
// The audio converter's presets, by the same rule: each user's own, the administrators' shared with every account.
app.MapGet("/api/music/presets", (HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    var own = MusicPresetsOf(user).Select(p => new KnA.Core.Remote.RemoteMusicPreset(p, false));
    return user.HasOwnData ? own.Concat(queue.Settings.MusicPresets.Select(p => new KnA.Core.Remote.RemoteMusicPreset(p, true))) : own;
});
app.MapPost("/api/music/presets", (MusicPresetRequest req, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    KnA.Core.Music.MusicPreset? saved = null;
    try
    {
        if (user.HasOwnData)
            userData.UpdateSettings(user.Id, s => { (var list, saved) = KnA.Core.Music.MusicPresets.Save(s.MusicPresets ?? [], req.Name, req.Settings); return s with { MusicPresets = list }; });
        else lock (musicPresetLock)
        {
            (queue.Settings.MusicPresets, saved) = KnA.Core.Music.MusicPresets.Save(queue.Settings.MusicPresets, req.Name, req.Settings);
            queue.SaveSettings();
        }
    }
    catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
    PresetsChanged();
    return Results.Ok(saved);
});
app.MapDelete("/api/music/presets/{id}", (string id, HttpContext ctx) =>
{
    var user = ctx.CurrentUser();
    if (MusicPresetsOf(user).All(p => p.Id != id))
        return queue.Settings.MusicPresets.FirstOrDefault(p => p.Id == id) is { } shared
            ? Results.Problem(L.T("\"{0}\" is a shared preset: only an administrator can delete it.", shared.Name), statusCode: 403) : Results.NotFound();
    if (KnA.Core.Music.MusicPresets.InUse(id, RulesOf(user), queue.Settings.Arr) is { } why) return Results.Problem(why, statusCode: 409);
    if (user.HasOwnData) userData.UpdateSettings(user.Id, s => s with { MusicPresets = (s.MusicPresets ?? []).Where(p => p.Id != id).ToList() });
    else lock (musicPresetLock) { queue.Settings.MusicPresets = queue.Settings.MusicPresets.Where(p => p.Id != id).ToList(); queue.SaveSettings(); }
    PresetsChanged();
    return Results.Ok();
});
// Administrators: an account's own presets, queue and settings.
app.MapGet("/api/accounts/{id:guid}/data", (Guid id) => Results.Ok(new
{
    presets = userData.PresetsOf(id).User,
    settings = userData.SettingsOf(id).WithoutSecrets(),
    jobs = queue.Jobs.Count(j => j.Owner == id),
    waiting = queue.Jobs.Count(j => j.Owner == id && j.Status is JobStatus.Ready or JobStatus.Running or JobStatus.Paused),
})).AdminOnly();
app.MapDelete("/api/accounts/{id:guid}/presets/{name}", (Guid id, string name) =>
{
    var ok = userData.PresetsOf(id).Delete(name);
    PresetsChanged();
    return ok ? Results.Ok() : Results.NotFound();
}).AdminOnly();
app.MapPost("/api/accounts/{id:guid}/presets/{name}/share", (Guid id, string name) =>
{
    var p = userData.PresetsOf(id).User.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new KeyNotFoundException(name);
    var saved = queue.Presets.Save(p);
    PresetsChanged();
    return Results.Ok(saved);
}).AdminOnly();
app.MapDelete("/api/accounts/{id:guid}/settings", (Guid id) => { userData.ResetSettings(id); return Results.Ok(); }).AdminOnly();
// Preset wizard: the questions that apply to the answers so far (with their defaults), and the resulting settings.
app.MapPost("/api/presets/wizard/steps", (Dictionary<string, string> answers) =>
{
    var caps = queue.Settings.Capabilities;
    var audio = JobRunner.AudioEncodersFor(caps, queue.Tools);
    var a = new Dictionary<string, string>(answers);
    IReadOnlyList<WizardStep> steps = [];
    for (int round = 0; round < 4; round++)
    {
        steps = PresetWizard.Steps(a, caps, audio);
        bool added = false;
        foreach (var st in steps)
            if (st.Kind is WizardStepKind.Choice or WizardStepKind.Number && !a.ContainsKey(st.Key)) { a[st.Key] = st.Default; added = true; }
        if (!added) break;
    }
    foreach (var key in a.Keys.Except(answers.Keys).ToList()) if (steps.All(x => x.Key != key)) a.Remove(key);
    var settings = PresetWizard.Build(a, caps);
    return Results.Ok(new { steps, answers = a, summary = PresetWizard.Summary(settings), settings });
});
app.MapPost("/api/presets/wizard", (Dictionary<string, string> answers) => PresetWizard.Build(answers, queue.Settings.Capabilities));

// ---------------------------------------------------------------- settings
app.MapPut("/api/settings", (SettingsUpdate u, HttpContext ctx) =>
{
    var s = queue.Settings;
    // Users keep their own quick-form defaults and theme; everything else is the administrators' (server-wide).
    var user = ctx.CurrentUser();
    if (user.HasOwnData)
    {
        if (u.Defaults is not null && DenyAdvanced(ctx, u.Defaults) is { } denied) return denied;
        if (u.Music?.OutputFolder is { Length: > 0 } uo && !B(ctx).IsWritable(uo))
            return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
        // Read, change and save in one step (a Subsonic library saved at the same time is kept).
        userData.UpdateSettings(user.Id, mine =>
        {
            if (u.Defaults is not null) mine = mine with { Defaults = u.Defaults };
            if (u.Theme is not null) mine = mine with { Theme = u.Theme };
            if (u.Pro is { } upro) mine = mine with { Pro = upro };
            if (u.Quick is not null) mine = mine with { Quick = u.Quick };
            if (u.Music is not null) mine = mine with { Music = u.Music };
            return mine;
        });
        return Results.Ok(new { settings = SettingsFor(user), tools = Mapping.Tools(queue), advancedAllowed = false });
    }
    if (!user.IsAdmin) return Results.Problem(L.T("Only an administrator can do this."), statusCode: 403);
    if (u.OutputDirectory is not null)
    {
        if (u.OutputDirectory.Length > 0 && !browser.IsWritable(u.OutputDirectory))
            return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
        s.OutputDirectory = u.OutputDirectory.Length == 0 ? null : u.OutputDirectory;
    }
    if (u.Defaults is not null) s.Defaults = u.Defaults;
    if (u.PostAction is { } pa) s.PostAction = powerActionsAllowed ? pa : PostQueueAction.Nothing;
    if (u.FolderExtensions is not null) s.FolderExtensions = u.FolderExtensions;
    if (u.Theme is not null) s.Theme = u.Theme;
    if (u.Pro is { } pro) s.Pro = pro;
    if (u.Quick is not null) s.Quick = u.Quick;
    if (u.Music is not null)
    {
        if (u.Music.OutputFolder is { Length: > 0 } mo2 && !browser.IsWritable(mo2))
            return Results.Problem(L.T("Output folder outside the allowed media roots."), statusCode: 403);
        s.Music = u.Music;
    }
    if (u.CheckUpdatesOnStart is { } cu) s.CheckUpdatesOnStart = cu;
    if (u.AutoInstallUpdates is { } ai2) s.AutoInstallUpdates = ai2;
    if (u.Language is { } lg) s.Language = lg is "it" or "en" ? lg : "Auto";
    if (u.RestoreQueue is { } rq) s.RestoreQueue = rq;
    if (u.OutputNameTemplate is { } nt) s.OutputNameTemplate = string.IsNullOrWhiteSpace(nt) ? OutputNaming.DefaultTemplate : nt;
    if (u.Priority is { } pr) s.Priority = pr;
    if (u.WorkLocation is { } wl) s.WorkLocation = wl;
    if (u.HardwareDecoding is { } hd) s.HardwareDecoding = hd;
    if (u.ResumableEncoding is { } re) s.ResumableEncoding = re;
    if (u.VapourSynthForEncodes is { } vse) s.VapourSynthForEncodes = vse;
    if (u.StallTimeoutMinutes is { } st) s.StallTimeoutMinutes = Math.Clamp(st, 1, 600);
    if (u.KeepLogs is { } kl) s.KeepLogs = Math.Clamp(kl, 10, 100000);
    if (u.OutboxDays is { } od) s.OutboxDays = Math.Clamp(od, 0, 3650);
    if (u.OutboxQuotaGb is { } oq) s.OutboxQuotaGb = Math.Clamp(oq, 0, 1_000_000);
    if (u.TempDirectory is not null)
    {
        if (u.TempDirectory.Length > 0 && !advancedAllowed) return Results.Problem(L.T("Locked: set KNA_ALLOW_ADVANCED=true on the server to edit these from the browser."), statusCode: 403);
        s.TempDirectory = u.TempDirectory.Length == 0 ? null : u.TempDirectory;
    }
    if (u.VaapiDevice is not null) s.VaapiDevice = u.VaapiDevice.Length == 0 ? null : u.VaapiDevice;
    if (u.FfmpegChannel is { } ch) s.FfmpegChannel = ch == "master" ? "master" : "release";
    if (u.DiscAllTitles is { } dat) s.DiscAllTitles = dat;
    if (u.DiscMinMinutes is { } dmm) s.DiscMinMinutes = Math.Clamp(dmm, 0, 600);
    if (u.Ai is { } ai)
    {
        // The browser never receives the key: an empty value keeps the stored one, "-" clears it.
        var key = ai.ApiKey switch { null or "" => s.Ai.ApiKey, "-" => null, var k => k };
        // Python and model paths run programs on the server: advanced only.
        s.Ai = ai with { ApiKey = key, Python = advancedAllowed ? ai.Python : s.Ai.Python };
    }
    if (advancedAllowed)
    {
        if (u.FfmpegPath is not null) s.FfmpegPath = u.FfmpegPath.Length == 0 ? null : u.FfmpegPath;
        if (u.ExtraArguments is not null) s.ExtraArguments = u.ExtraArguments;
        // They run programs on the server: advanced only, like the paths above.
        if (u.AfterJobCommand is not null) s.AfterJobCommand = u.AfterJobCommand;
        if (u.AfterQueueCommand is not null) s.AfterQueueCommand = u.AfterQueueCommand;
        if (u.CustomFfmpegBuilds is not null) s.CustomFfmpegBuilds = u.CustomFfmpegBuilds.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
        if (u.ToolPaths is not null)
            s.ToolPaths = u.ToolPaths.Where(kv => ToolIds.All.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
    }
    queue.SaveSettings();
    queue.RefreshTools();
    if (u.OutboxDays is not null || u.OutboxQuotaGb is not null) _ = Task.Run(() => outbox.Sweep());
    return Results.Ok(new { settings = Mapping.PublicSettings(s, SettingsStore.Json), tools = Mapping.Tools(queue), advancedAllowed });
});

// ---------------------------------------------------------------- hardware, updates, components
app.MapPost("/api/hardware/detect", async (CancellationToken ct) =>
{
    var progress = new Progress<string>(line => hub.ToAdmins("detect", new { line }));
    var caps = await queue.DetectHardwareAsync(progress, ct);
    PresetsChanged();   // the profiles made for this server follow what was found
    return caps is null ? Results.Problem(L.T("FFmpeg was not found. Configure it in Settings."), statusCode: 409) : Results.Ok(caps);
}).AdminOnly();

// "Does KnA suit this server?": the check runs as a second process (HardwareCheckHost), its report is downloaded from here.
app.MapGet("/api/check", () => Results.Ok(check.Status)).AdminOnly();
app.MapPost("/api/check/start", (CheckRequest req) =>
{
    try { check.Start(req.Full); return Results.Ok(check.Status); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 409); }
}).AdminOnly();
app.MapPost("/api/check/stop", () => { check.Stop(); return Results.Ok(); }).AdminOnly();
app.MapGet("/api/check/report", () => check.ReportPath is { } p && File.Exists(p)
    ? Results.File(File.ReadAllBytes(p), "text/plain; charset=utf-8", Path.GetFileName(p)) : Results.NotFound()).AdminOnly();

// What KnA noticed by itself, about itself and this machine.
app.MapGet("/api/self", () => Results.Ok(self.Status)).AdminOnly();
app.MapPost("/api/self/check", async (CancellationToken ct) => { await self.RunAsync(ct); return Results.Ok(self.Status); }).AdminOnly();
app.MapPost("/api/self/hide", (SelfHideRequest req) => { self.Hide(req.Key); return Results.Ok(self.Status); }).AdminOnly();
app.MapPost("/api/self/show", () => { self.ShowHidden(); return Results.Ok(self.Status); }).AdminOnly();

app.MapGet("/api/updates", async (CancellationToken ct) =>
{
    try
    {
        var u = await AppUpdater.CheckAsync("server", ct);
        queue.Settings.LastUpdateCheck = DateTimeOffset.Now;
        queue.SaveSettings();
        var perm = AppUpdater.CheckPermission();
        return Results.Ok(new
        {
            current = AppInfo.Version, latest = u.Latest?.Tag, isNewer = u.IsNewer, message = u.Message,
            url = u.Latest?.HtmlUrl, notes = u.Latest?.Body,
            canInstall = perm.CanInstall && u.Asset is not null, reason = perm.Reason, isAdministrator = perm.IsAdministrator,
            autoInstall = queue.Settings.AutoInstallUpdates, lastAuto = autoUpdate.Message, installed = autoUpdate.State == AutoUpdateState.Installed,
            howTo = IsContainer() ? L.T("Update the container: git pull && docker compose up -d --build")
                                  : L.T("Update the service: sudo kna-update"),
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
    {
        return Results.Problem(L.T("Cannot reach GitHub: {0}", ex.Message), statusCode: 502);
    }
}).AdminOnly();

app.MapGet("/api/components", async (CancellationToken ct) =>
{
    try { return Results.Ok(await queue.Components.CheckAsync(queue.Tools, online: true, ct)); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return Results.Ok(await queue.Components.CheckAsync(queue.Tools, online: false, ct));
    }
}).AdminOnly();

app.MapPost("/api/components/{id}/install", async (string id, CancellationToken ct) =>
{
    if (componentsLocked) return Results.Problem(L.T("Component installation is disabled on this server (KNA_LOCK_COMPONENTS)."), statusCode: 403);
    bool isModel = id.StartsWith("model:", StringComparison.Ordinal) || id.StartsWith("llm:", StringComparison.Ordinal);
    if (queue.IsRunning && !isModel) return Results.Problem(L.T("Stop the queue before updating components."), statusCode: 409);
    var progress = new Progress<double>(p => hub.ToAdmins("component", new { id, percent = Math.Round(p, 1) }));
    var logger = new Progress<string>(l => hub.ToAdmins("component", new { id, line = l }));
    try
    {
        await queue.Components.InstallAsync(id, progress, logger, ct);
    }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or PlatformNotSupportedException)
    {
        return Results.Problem(ex.Message, statusCode: 502);
    }
    queue.RefreshTools();
    if (id == "ffmpeg")
    {
        await queue.DetectHardwareAsync(new Progress<string>(l => hub.ToAdmins("detect", new { line = l })), ct);
        PresetsChanged();
    }
    return Results.Ok(await queue.Components.CheckAsync(queue.Tools, online: false, ct));
}).AdminOnly();

// ---------------------------------------------------------------- discovery: desktop apps on the local network find this server
// UDP port 8585 whatever the HTTP port (KNA_DISCOVERY_PORT), the answer carries the address; KNA_DISCOVERY=off switches it
// off, KNA_PUBLIC_URL is the address to announce (e.g. behind a reverse proxy).
if (AppEnv.Get("DISCOVERY")?.Trim().ToLowerInvariant() is not ("off" or "false" or "0"))
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var first = app.Urls.Select(u => Uri.TryCreate(u.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("*", "localhost").Replace("+", "localhost"), UriKind.Absolute, out var x) ? x : null)
            .OfType<Uri>().FirstOrDefault();
        if (first is null) return;
        var answer = KnA.Core.Remote.ServerDiscovery.AnswerFor(System.Text.Encoding.ASCII.GetBytes(KnA.Core.Remote.ServerDiscovery.Question), Environment.MachineName,
            AppInfo.Version, Platform(), first.Port, first.Scheme, AppEnv.Get("PUBLIC_URL"))!;
        _ = Task.Run(async () =>
        {
            var udpPort = AppEnv.Int("DISCOVERY_PORT", KnA.Core.Remote.ServerDiscovery.DefaultPort);
            try { await KnA.Core.Remote.ServerDiscovery.RespondAsync(udpPort, () => answer, app.Lifetime.ApplicationStopping); }
            catch (System.Net.Sockets.SocketException ex) { log.LogInformation("Network discovery off: UDP port {Port} not available ({Message}).", udpPort, ex.Message); }
        });
    });

// ---------------------------------------------------------------- lifecycle
queue.QueueCompleted += action =>
{
    if (!powerActionsAllowed || action == PostQueueAction.Nothing) return;
    log.LogInformation("Queue finished, post action: {Action}", action);
    PowerActions.Run(action, () => app.Lifetime.StopApplication());
};

app.Lifetime.ApplicationStarted.Register(async () =>
{
    var urls = string.Join(", ", app.Urls);
    log.LogInformation("KnA {Version} web UI listening on {Urls}", AppInfo.Version, urls);
    log.LogInformation("Data directory: {Dir}", queue.Store.DataDirectory);
    log.LogInformation("Media roots: {Roots}", string.Join(", ", browser.Roots));
    log.LogInformation("FFmpeg: {Ffmpeg}", queue.Tools?.Ffmpeg ?? "NOT FOUND");
    if (Auth.Disabled && browser.Roots.Any(r => r == Path.GetPathRoot(r)))
        log.LogWarning("The whole file system is reachable from the browser and accounts are switched off (KNA_AUTH=off): set KNA_MEDIA_ROOTS.");
    if (accounts.SetupRequired && !Auth.Disabled)
        log.LogWarning("No account yet: the first person who opens {Url} creates the administrator.", app.Urls.FirstOrDefault());
    if (queue.HardwareTestNeeded() is { } why)
    {
        log.LogInformation("Detecting hardware encoders ({Why})…", why);
        try { await queue.DetectHardwareAsync(new Progress<string>(l => log.LogInformation("{Line}", l))); PresetsChanged(); }
        catch (Exception ex) { log.LogWarning(ex, "Hardware detection failed"); }
    }
    self.Start();
    if (args.Contains("--open"))
    {
        var url = app.Urls.FirstOrDefault()?.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost") ?? "http://localhost:8585";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception) { }
    }
});
app.Lifetime.ApplicationStopping.Register(() =>
{
    check.Dispose();
    self.Dispose();
    queue.StopAsync(closing: true).Wait(TimeSpan.FromSeconds(10));
    queue.SaveQueue();
});

// ---------------------------------------------------------------- automatic updates
// Every 6 hours (at most once a day against GitHub): a newer server package is installed in place when the program
// folder may be written (portable copy, Windows service in ProgramData); /opt/kna, Docker and read-only folders only
// get the message. Once installed, a service restarts itself as soon as the queue is idle (systemd Restart=on-failure,
// Windows service recovery: both restart a process that exits with an error code).
_ = Task.Run(async () =>
{
    await Task.Delay(TimeSpan.FromMinutes(2));
    while (true)
    {
        try
        {
            var st = queue.Settings;
            if (st.CheckUpdatesOnStart && !(st.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(20)) && autoUpdate.State != AutoUpdateState.Installed)
            {
                var r = await AppUpdater.AutoUpdateAsync("server", store.DataDirectory, st.AutoInstallUpdates);
                st.LastUpdateCheck = DateTimeOffset.Now;
                queue.SaveSettings();
                autoUpdate = r;
                if (r.State != AutoUpdateState.UpToDate) Console.WriteLine("[KnA] " + r.Message);
            }
            bool service = Environment.GetEnvironmentVariable("INVOCATION_ID") is not null
                           || (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService());
            if (autoUpdate.State == AutoUpdateState.Installed && service && !queue.IsRunning && !queue.OcrSessions.Values.Any(o => o.Busy))
            {
                Console.WriteLine("[KnA] Restarting into the new version.");
                Environment.Exit(75);   // EX_TEMPFAIL: the service manager starts it again, now the new files
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Console.Error.WriteLine("[KnA] update check: " + ex.Message); }
        await Task.Delay(autoUpdate.State == AutoUpdateState.Installed ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(6));
    }
});

app.Run();
return 0;

static bool Env(string name) => AppEnv.Flag(name.StartsWith("KNA_") ? name[4..] : name);

async Task<IResult> Download(string path, HttpContext ctx, CancellationToken ct)
{
    var browser = B(ctx);
    if (!browser.IsAllowed(path)) return Results.Problem(L.T("Outside the allowed media roots: {0}", path), statusCode: 403);
    if (File.Exists(path))
        return Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true);
    if (!Directory.Exists(path)) return Results.NotFound();
    var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) + ".zip";
    ctx.Response.ContentType = "application/zip";
    ctx.Response.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileNameStar = name }.ToString();
    // Videos don't compress: store them, deflate the small text files.
    using (var zip = new System.IO.Compression.ZipArchive(ctx.Response.BodyWriter.AsStream(), System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            ct.ThrowIfCancellationRequested();
            if (!browser.IsAllowed(f)) continue;
            var kind = FileBrowser.KindOf(f, false);
            var entry = zip.CreateEntry(Path.GetRelativePath(path, f).Replace('\\', '/'),
                kind is "text" or "subtitle" or "other" ? System.IO.Compression.CompressionLevel.Fastest : System.IO.Compression.CompressionLevel.NoCompression);
            await using var es = entry.Open();
            await using var fs = File.OpenRead(f);
            await fs.CopyToAsync(es, ct);
        }
    }
    return Results.Empty;
}

static int ResetPassword(string name)
{
    var dataStore = new SettingsStore();
    var pw = AppEnv.Get("NEW_PASSWORD");
    if (pw is null)
    {
        Console.Write($"New password for \"{name}\": ");
        pw = ReadSecret();
        Console.Write("Again: ");
        if (ReadSecret() != pw) { Console.Error.WriteLine("The two passwords differ."); return 1; }
    }
    try
    {
        var accountStore = new AccountStore(dataStore.DataDirectory);
        var a = accountStore.ResetPassword(name, pw ?? "");
        // Run as root (sudo, docker exec): give the files back to the owner of the data folder, the service user.
        if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
            try
            {
                using var chown = Process.Start(new ProcessStartInfo("chown", ["--reference=" + dataStore.DataDirectory, accountStore.AccountsPath, accountStore.SessionsPath])
                    { RedirectStandardError = true });
                chown?.WaitForExit(10_000);
            }
            catch (System.ComponentModel.Win32Exception) { }
        Console.WriteLine($"Password of \"{a.Name}\" ({a.Role}) set; its sessions were signed out. Data folder: {dataStore.DataDirectory}");
        return 0;
    }
    catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 1; }

    static string ReadSecret()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); return sb.ToString(); }
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
    }
}

static bool IsContainer() => File.Exists("/.dockerenv") || Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";

static string Platform() =>
    (OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux") + (IsContainer() ? " (container)" : "")
    + " · " + KnA.Core.Tools.CpuFeatures.Description;

public partial class Program
{
    /// <summary>The API the desktop app speaks with this server (raised when it changes incompatibly).</summary>
    public const int ApiVersion = 1;
}
