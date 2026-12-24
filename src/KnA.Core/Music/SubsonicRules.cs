using System.Collections.Concurrent;
using System.Text.Json;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>
/// An automatic rule on a Subsonic library: new albums that match its conditions are converted by themselves. The API
/// has no webhook, so KnA polls <c>getAlbumList2</c> by newest. A rule does nothing until the user turns it on (after
/// a dry run), and albums already in the library when it was turned on are left alone unless asked.
/// </summary>
public sealed record SubsonicRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public string AccountId { get; init; } = "";
    /// <summary>Off until the user confirms it.</summary>
    public bool Enabled { get; init; }
    /// <summary>Also the albums already there when the rule was turned on (otherwise only those added afterwards).</summary>
    public bool IncludeExisting { get; init; }

    // ------------------------------------------------------------ conditions (all must hold; empty = any)
    /// <summary>File types of the album's songs ("flac", "wav"…): at least one song of one of them.</summary>
    public List<string> Formats { get; init; } = [];
    /// <summary>At least this bit depth / sample rate (OpenSubsonic's fields: a server without them never matches).</summary>
    public int MinBitDepth { get; init; }
    public int MinSampleRate { get; init; }
    /// <summary>The album's genre contains this text (case ignored).</summary>
    public string? Genre { get; init; }
    /// <summary>The album's artist contains this text (case ignored).</summary>
    public string? Artist { get; init; }
    /// <summary>Only albums with a song in this playlist.</summary>
    public string? PlaylistId { get; init; }

    // ------------------------------------------------------------ action
    /// <summary>A destination of the music converter (phone, car…) or a saved preset; empty = the music settings of the moment.</summary>
    public string? DestinationId { get; init; }
    public SubsonicDelivery Delivery { get; init; } = SubsonicDelivery.Download;
    /// <summary>The converted albums' tags fixed from MusicBrainz when the match is sure.</summary>
    public bool AutoTag { get; init; }
    /// <summary>How often the library is looked at, in minutes (15 at least).</summary>
    public int IntervalMinutes { get; init; } = 60;

    /// <summary>The settings the jobs get: the destination applied to the music settings, or those as they are.</summary>
    public MusicSettings SettingsFrom(MusicSettings music, IReadOnlyList<Settings.MusicDestination> destinations) =>
        (DestinationId is { Length: > 0 } d && destinations.FirstOrDefault(m => m.Id == d) is { } dest ? dest.Apply(music) : music)
        with { AutoTag = music.AutoTag || AutoTag };

    /// <summary>The conditions as text: when they change, the albums skipped before are checked again.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ConditionsKey => JsonSerializer.Serialize(new { Formats, MinBitDepth, MinSampleRate, Genre, Artist, PlaylistId });
}

/// <summary>What a rule did so far: kept across restarts, so an album is never converted twice.</summary>
public sealed class SubsonicRuleState
{
    /// <summary>Albums the rule queued.</summary>
    public HashSet<string> Done { get; set; } = [];
    /// <summary>Albums already in the library when the rule was turned on (left alone), null before the first run.</summary>
    public HashSet<string>? Baseline { get; set; }
    /// <summary>New albums read that did not match, and the conditions they were checked against.</summary>
    public HashSet<string> Skipped { get; set; } = [];
    public string? Conditions { get; set; }
    public DateTimeOffset? LastRun { get; set; }
    public string? LastMessage { get; set; }
    public bool LastFailed { get; set; }
    /// <summary>The newest lines first, 200 at most.</summary>
    public List<string> Log { get; set; } = [];

    public void Write(string line)
    {
        Log.Insert(0, $"{DateTime.Now:yyyy-MM-dd HH:mm} {line}");
        if (Log.Count > 200) Log.RemoveRange(200, Log.Count - 200);
    }
}

/// <summary>An album a rule would convert, and why.</summary>
public sealed record SubsonicRuleMatch(SubsonicAlbum Album, IReadOnlyList<SubsonicSong> Songs, string Why);

/// <summary>What a run (or a dry run) found.</summary>
public sealed record SubsonicRuleRun(IReadOnlyList<SubsonicRuleMatch> Matches, int Looked, int Existing, string Message)
{
    /// <summary>Every album looked at (the newest of the library).</summary>
    public IReadOnlyList<string> AlbumIds { get; init; } = [];
    /// <summary>New albums read and found not matching (not read again while the conditions stay the same).</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

/// <summary>The rules' states, in one JSON file of the data folder.</summary>
public sealed class SubsonicRuleStore(string dataDirectory)
{
    private readonly object _lock = new();
    private Dictionary<string, SubsonicRuleState>? _states;
    private string File => Path.Combine(dataDirectory, "subsonic-rules.json");

    private Dictionary<string, SubsonicRuleState> States()
    {
        if (_states is not null) return _states;
        try { _states = System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Dictionary<string, SubsonicRuleState>>(System.IO.File.ReadAllText(File)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _states = null; }
        return _states ??= [];
    }

    /// <summary>Reads or changes a rule's state, then saves (write to a temporary file, then rename).</summary>
    public T Use<T>(string ruleId, Func<SubsonicRuleState, T> use)
    {
        lock (_lock)
        {
            var all = States();
            if (!all.TryGetValue(ruleId, out var state)) all[ruleId] = state = new SubsonicRuleState();
            var result = use(state);
            Directory.CreateDirectory(dataDirectory);
            var temp = File + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(all));
            System.IO.File.Move(temp, File, true);
            return result;
        }
    }

    public SubsonicRuleState? Peek(string ruleId) { lock (_lock) return States().GetValueOrDefault(ruleId); }

    /// <summary>The states of rules that no longer exist go.</summary>
    public void Keep(IEnumerable<string> ruleIds)
    {
        var keep = ruleIds.ToHashSet();
        lock (_lock)
        {
            var all = States();
            foreach (var id in all.Keys.Where(k => !keep.Contains(k)).ToList()) all.Remove(id);
        }
    }
}

public static class SubsonicRules
{
    /// <summary>Albums looked at per run (the newest), and converted at most per run (the rest wait for the next).</summary>
    public const int Window = 300, PerRun = 25;

    /// <summary>What is wrong with a rule before it is saved (null: nothing).</summary>
    public static string? Problem(SubsonicRule rule, IReadOnlyList<SubsonicAccount> accounts, IReadOnlyList<Settings.MusicDestination> destinations)
    {
        if (accounts.FirstOrDefault(a => a.Id == rule.AccountId) is not { } account) return L.T("Choose the library of the rule.");
        if (rule.IntervalMinutes is < 15 or > 10080) return L.T("Look at the library every 15 minutes to 7 days.");
        if (rule.DestinationId is { Length: > 0 } d && destinations.All(m => m.Id != d)) return L.T("Unknown destination.");
        return rule.Delivery == SubsonicDelivery.Download ? null : SubsonicImport.DeliveryProblem(account, rule.Delivery);
    }

    /// <summary>
    /// Rules that move with their libraries into the shared list (a user became an administrator): a library the list
    /// already had under another id keeps that one, and the rule follows it.
    /// </summary>
    public static List<SubsonicRule> Adopt(IReadOnlyList<SubsonicRule> shared, IReadOnlyList<SubsonicAccount> sharedAccounts,
        IEnumerable<SubsonicAccount> ownAccounts, IEnumerable<SubsonicRule> own)
    {
        var result = shared.ToList();
        var owned = ownAccounts.ToList();
        foreach (var r in own)
        {
            if (result.Any(x => x.Id == r.Id)) continue;
            var id = r.AccountId;
            if (sharedAccounts.All(a => a.Id != id) && owned.FirstOrDefault(a => a.Id == id) is { } mine
                && sharedAccounts.FirstOrDefault(a => a.User == mine.User && a.Auth == mine.Auth
                    && string.Equals(a.Url.TrimEnd('/'), mine.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) is { } same)
                id = same.Id;
            result.Add(r with { AccountId = id });
        }
        return result;
    }

    /// <summary>Whether an album matches the rule's conditions; <paramref name="why"/> says what matched or failed.</summary>
    public static bool Matches(SubsonicRule rule, SubsonicAlbum album, IReadOnlyList<SubsonicSong> songs, IReadOnlySet<string>? playlistAlbums, out string why)
    {
        var parts = new List<string>();
        if (rule.Formats.Count > 0)
        {
            var formats = rule.Formats.Select(f => f.Trim().TrimStart('.').ToLowerInvariant()).Where(f => f.Length > 0).ToHashSet();
            var have = songs.Select(s => (s.Suffix ?? "").ToLowerInvariant()).Distinct().ToList();
            if (!have.Any(formats.Contains)) { why = L.T("format {0}", string.Join("/", have)); return false; }
            parts.Add(string.Join("/", have.Where(formats.Contains)));
        }
        if (rule.MinBitDepth > 0)
        {
            var bits = songs.Count > 0 ? songs.Max(s => s.BitDepth) : 0;
            if (bits < rule.MinBitDepth) { why = bits > 0 ? $"{bits}-bit" : L.T("bit depth unknown"); return false; }
            parts.Add($"{bits}-bit");
        }
        if (rule.MinSampleRate > 0)
        {
            var rate = songs.Count > 0 ? songs.Max(s => s.SampleRate) : 0;
            if (rate < rule.MinSampleRate) { why = rate > 0 ? $"{rate / 1000.0:0.#} kHz" : L.T("sample rate unknown"); return false; }
            parts.Add($"{rate / 1000.0:0.#} kHz");
        }
        if (rule.Genre is { Length: > 0 } g)
        {
            var genre = album.Genre ?? "";
            if (!genre.Contains(g.Trim(), StringComparison.CurrentCultureIgnoreCase)) { why = L.T("genre {0}", genre.Length > 0 ? genre : "?"); return false; }
            parts.Add(genre);
        }
        if (rule.Artist is { Length: > 0 } a)
        {
            var artist = album.Artist ?? songs.FirstOrDefault()?.Artist ?? "";
            if (!artist.Contains(a.Trim(), StringComparison.CurrentCultureIgnoreCase)) { why = L.T("artist {0}", artist); return false; }
            parts.Add(artist);
        }
        if (playlistAlbums is not null)
        {
            if (!playlistAlbums.Contains(album.Id)) { why = L.T("not in the playlist"); return false; }
            parts.Add(L.T("in the playlist"));
        }
        why = parts.Count > 0 ? string.Join(" · ", parts) : L.T("every new album");
        return true;
    }

    /// <summary>
    /// The albums the rule would convert now: the newest <see cref="Window"/> of the library, minus those it did and
    /// (unless asked) those there when it was turned on; each read with <c>getAlbum</c> to check the conditions.
    /// </summary>
    public static async Task<SubsonicRuleRun> FindAsync(SubsonicClient client, SubsonicRule rule, SubsonicRuleState? state, CancellationToken ct = default)
    {
        var albums = new List<SubsonicAlbum>();
        for (int offset = 0; offset < Window; offset += 100)
        {
            var page = await client.NewestAlbumsAsync(100, offset, ct);
            albums.AddRange(page);
            if (page.Count < 100) break;
        }
        IReadOnlySet<string>? inPlaylist = null;
        if (rule.PlaylistId is { Length: > 0 } pl)
            inPlaylist = (await client.PlaylistAsync(pl, ct)).Songs.Select(s => s.AlbumId).OfType<string>().ToHashSet();
        var done = state?.Done ?? [];
        // before the first run nothing is "new" yet: every album is there already
        var baseline = rule.IncludeExisting ? null : state?.Baseline ?? albums.Select(a => a.Id).ToHashSet();
        var skipped = state?.Conditions == rule.ConditionsKey ? state.Skipped : [];
        var candidates = albums.Where(a => !done.Contains(a.Id) && baseline?.Contains(a.Id) != true).ToList();
        var notMatching = new List<string>();
        int existing = baseline is null ? 0 : albums.Count(a => baseline.Contains(a.Id));
        var matches = new List<SubsonicRuleMatch>();
        foreach (var a in candidates.Where(a => !skipped.Contains(a.Id)))
        {
            if (matches.Count >= PerRun) break;
            var (album, songs) = await client.AlbumAsync(a.Id, ct);
            album = album with { Genre = album.Genre ?? a.Genre, Created = album.Created ?? a.Created };
            if (songs.Count > 0 && Matches(rule, album, songs, inPlaylist, out var why)) matches.Add(new SubsonicRuleMatch(album, songs, why));
            // a playlist changes by itself: an album not in it yet is read again next time
            else if (songs.Count > 0 && inPlaylist is null) notMatching.Add(a.Id);
        }
        var message = matches.Count > 0 ? L.T("{0} album(s) to convert", matches.Count)
            : candidates.Count > 0 ? L.T("{0} new album(s), none matching", candidates.Count)
            : L.T("No new albums");
        if (existing > 0 && state?.Baseline is null)
            message += " · " + L.T("{0} albums already there are left alone (only those added from now on)", existing);
        return new SubsonicRuleRun(matches, albums.Count, existing, message)
        {
            AlbumIds = albums.Select(a => a.Id).ToList(),
            Skipped = notMatching,
        };
    }
}

/// <summary>
/// Runs the turned-on rules: each library looked at every <see cref="SubsonicRule.IntervalMinutes"/>, matching new
/// albums queued as jobs (once each, also after a restart). A library offline, a password refused or removed is
/// written in the rule's log and retried at the next turn; nothing crashes the loop.
/// </summary>
public sealed class SubsonicRuleService : IDisposable
{
    /// <summary>One rule to run: its owner (null = the shared / desktop rules), the rule, its library, the music settings, the destinations and presets it may name.</summary>
    public sealed record Entry(Guid? Owner, SubsonicRule Rule, SubsonicAccount? Account, MusicSettings Music, IReadOnlyList<Settings.MusicDestination> Destinations);

    private readonly Queue.QueueService _queue;
    private readonly SubsonicRuleStore _store;
    private readonly Func<IEnumerable<Entry>> _rules;
    private readonly Func<Guid?, SubsonicAccount, SubsonicClient?> _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, byte> _running = new();

    private readonly bool _start;

    /// <param name="start">Works by itself: looks at the libraries at each rule's interval and starts the queue for what it finds.</param>
    public SubsonicRuleService(Queue.QueueService queue, SubsonicRuleStore store, Func<IEnumerable<Entry>> rules,
        Func<Guid?, SubsonicAccount, SubsonicClient?> client, bool start = true)
    {
        _queue = queue;
        _store = store;
        _rules = rules;
        _client = client;
        _start = start;
        if (start) _ = LoopAsync();
    }

    public SubsonicRuleStore Store => _store;

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
            while (!_stop.IsCancellationRequested)
            {
                List<Entry> rules;
                try { rules = _rules().ToList(); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { rules = []; }
                _store.Keep(rules.Select(r => r.Rule.Id));
                foreach (var e in rules.Where(r => r.Rule.Enabled))
                {
                    var last = _store.Peek(e.Rule.Id)?.LastRun;
                    if (last is { } l && DateTimeOffset.Now - l < TimeSpan.FromMinutes(Math.Max(15, e.Rule.IntervalMinutes))) continue;
                    await RunAsync(e, dryRun: false, _stop.Token);
                }
                await Task.Delay(TimeSpan.FromMinutes(1), _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One run of a rule (from the loop, "Run now" or a dry run, which changes nothing).</summary>
    public async Task<SubsonicRuleRun> RunAsync(Entry e, bool dryRun, CancellationToken ct)
    {
        var rule = e.Rule;
        if (!dryRun && !_running.TryAdd(rule.Id, 0)) return new SubsonicRuleRun([], 0, 0, L.T("Already running."));
        try
        {
            string? problem = e.Account is null ? L.T("The library of this rule is no longer in KnA.") : null;
            // never converted with other settings than the ones asked for
            if (rule.DestinationId is { Length: > 0 } wanted && e.Destinations.All(d => d.Id != wanted))
                problem ??= L.T("The destination or preset of this rule is no longer in KnA: choose another one.");
            SubsonicClient? client = null;
            if (problem is null)
            {
                try { client = _client(e.Owner, e.Account!); }
                catch (InvalidOperationException ex) { problem = ex.Message; }
                problem ??= client is null ? L.T("No password is saved for this library: edit it and enter it again.") : null;
            }
            if (problem is not null) return Fail(problem);
            SubsonicRuleRun found;
            try { found = await SubsonicRules.FindAsync(client!, rule, _store.Peek(rule.Id), ct); }
            catch (SubsonicException ex)
            {
                return Fail(ex.Code is 40 or 41 or 44 ? L.T("The library refused the password: {0}", ex.Message) : ex.Code == -1 ? L.T("The library cannot be reached: {0}", ex.Message) : ex.Message);
            }
            if (dryRun) return found;
            var settings = rule.SettingsFrom(e.Music, e.Destinations);
            var staging = SubsonicImport.StagingRoot(_queue.Store.DataDirectory);
            var jobs = found.Matches.Select(m =>
            {
                var job = SubsonicImport.Album(staging, e.Account!, m.Album, m.Songs, settings);
                job.Subsonic = job.Subsonic! with { Delivery = rule.Delivery, WriteFolder = rule.Delivery == SubsonicDelivery.Download ? null : e.Account!.WriteFolder };
                return job;
            }).ToList();
            if (jobs.Count > 0) _queue.AddSubsonic(jobs, e.Owner);
            _store.Use(rule.Id, s =>
            {
                // the first run: what is in the library now is "already there"
                s.Baseline ??= rule.IncludeExisting ? [] : found.AlbumIds.Except(found.Matches.Select(m => m.Album.Id)).ToHashSet();
                if (s.Conditions != rule.ConditionsKey) { s.Skipped.Clear(); s.Conditions = rule.ConditionsKey; }
                s.Skipped.UnionWith(found.Skipped);
                foreach (var m in found.Matches)
                {
                    s.Done.Add(m.Album.Id);
                    s.Write(L.T("Queued “{0}” ({1})", (m.Album.Artist is { Length: > 0 } a ? a + " - " : "") + m.Album.Name, m.Why));
                }
                s.LastRun = DateTimeOffset.Now;
                s.LastMessage = found.Message;
                s.LastFailed = false;
                if (found.Matches.Count == 0 && s.Log.FirstOrDefault()?.EndsWith(found.Message, StringComparison.Ordinal) != true) s.Write(found.Message);
                return 0;
            });
            if (jobs.Count > 0 && _start && !_queue.IsRunning)
                try { _queue.Start(_ => false); }   // the new albums; what the user stopped stays stopped
                catch (InvalidOperationException ex) { _store.Use(rule.Id, s => { s.Write("✕ " + ex.Message); return 0; }); }
            return found;
        }
        finally { if (!dryRun) _running.TryRemove(rule.Id, out _); }

        SubsonicRuleRun Fail(string why)
        {
            if (!dryRun)
                _store.Use(rule.Id, s =>
                {
                    s.LastRun = DateTimeOffset.Now;
                    s.LastMessage = why;
                    s.LastFailed = true;
                    s.Write("✕ " + why);
                    return 0;
                });
            return new SubsonicRuleRun([], 0, 0, why);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
