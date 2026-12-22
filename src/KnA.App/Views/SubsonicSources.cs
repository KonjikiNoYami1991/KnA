using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.App.Views;

/// <summary>
/// The Subsonic libraries the browser works on: this computer's (password in its keychain), or, in client mode, those
/// of the account on the KnA server, which reads them itself (the password never leaves it).
/// </summary>
public interface ISubsonicSource
{
    IReadOnlyList<SubsonicAccount> Accounts { get; }

    /// <summary>"artists", "artist", "album", "playlists", "playlist", "starred" or "search" (<paramref name="id"/>: the words).</summary>
    Task<SubsonicListing> BrowseAsync(SubsonicAccount account, string view, string? id);

    /// <summary>Queues items of one kind ("album", "playlist", "song"); returns how many jobs.</summary>
    Task<int> ConvertAsync(SubsonicAccount account, string kind, IReadOnlyList<string> ids, MusicSettings settings, SubsonicDelivery delivery);

    /// <summary>What went wrong, said plainly, or null when it is not an error of the library or the server.</summary>
    static string? Explain(Exception ex) => ex is SubsonicException or RemoteException or InvalidOperationException or HttpRequestException or TaskCanceledException
        or System.Text.Json.JsonException ? ex.Message : null;
}

/// <summary>This computer's libraries.</summary>
public sealed class LocalSubsonicSource(QueueService queue) : ISubsonicSource
{
    public IReadOnlyList<SubsonicAccount> Accounts { get; } = queue.Settings.Subsonic.ToList();

    private static SubsonicClient Client(SubsonicAccount a) => SubsonicKeychain.Client(a)
        ?? throw new InvalidOperationException(L.T("No password is saved for this library: edit it and enter it again."));

    public async Task<SubsonicListing> BrowseAsync(SubsonicAccount account, string view, string? id)
    {
        var c = Client(account);
        switch (view)
        {
            case "artists": return new(Artists: await c.ArtistsAsync());
            case "artist": return new(Albums: (await c.ArtistAsync(id!)).Albums);
            case "album": return new(Songs: (await c.AlbumAsync(id!)).Songs);
            case "playlists": return new(Playlists: await c.PlaylistsAsync());
            case "playlist": return new(Songs: (await c.PlaylistAsync(id!)).Songs);
            default:
                var f = view == "starred" ? await c.StarredAsync() : await c.SearchAsync(id ?? "");
                return new(f.Artists, f.Albums, f.Songs);
        }
    }

    public async Task<int> ConvertAsync(SubsonicAccount account, string kind, IReadOnlyList<string> ids, MusicSettings settings, SubsonicDelivery delivery)
    {
        if (SubsonicImport.DeliveryProblem(account, delivery) is { } why) throw new InvalidOperationException(why);
        return queue.AddSubsonic(await SubsonicImport.JobsAsync(Client(account), SubsonicImport.StagingRoot(queue.Store.DataDirectory), account, kind, ids, settings, default, delivery)).Count;
    }
}

/// <summary>Client mode: the libraries of the account on the KnA server; results come back to this computer.</summary>
public sealed class ServerSubsonicSource(RemoteQueue remote, IReadOnlyList<SubsonicAccount> accounts, string? outputDirectory) : ISubsonicSource
{
    public static async Task<ServerSubsonicSource> OpenAsync(RemoteQueue remote, string? outputDirectory) =>
        new(remote, await remote.Client.SubsonicAsync(), outputDirectory);

    public IReadOnlyList<SubsonicAccount> Accounts { get; } = accounts;

    public Task<SubsonicListing> BrowseAsync(SubsonicAccount account, string view, string? id) => remote.Client.BrowseSubsonicAsync(account.Id, view, id);

    public Task<int> ConvertAsync(SubsonicAccount account, string kind, IReadOnlyList<string> ids, MusicSettings settings, SubsonicDelivery delivery)
    {
        // as for this computer's libraries: the folder of the music panel, the one of the settings, else Music/KnA
        var home = !string.IsNullOrWhiteSpace(settings.OutputFolder) ? settings.OutputFolder
            : !string.IsNullOrWhiteSpace(outputDirectory) ? outputDirectory : SubsonicImport.DefaultOutput;
        return remote.ConvertSubsonicAsync(account.Id, kind, ids, settings, delivery, home);
    }
}

/// <summary>The automatic rules the settings show: this computer's, or, in client mode, those the KnA server runs for the account.</summary>
public interface ISubsonicRuleHost
{
    /// <summary>The rules run on the server (their results stay there).</summary>
    bool OnServer { get; }
    IReadOnlyList<SubsonicAccount> Accounts { get; }
    IReadOnlyList<SubsonicRule> Rules { get; }
    /// <summary>What a rule may convert for: KnA's destinations and the music presets where the rules run.</summary>
    IReadOnlyList<MusicDestination> Destinations { get; }
    SubsonicRuleStatus? StateOf(string id);
    /// <summary>Reads libraries, rules and what they did last.</summary>
    Task RefreshAsync();
    /// <summary>Why a rule cannot be saved or tried (null: as far as this computer can tell, it can).</summary>
    string? Problem(SubsonicRule rule);
    Task SaveAsync(IReadOnlyList<SubsonicRule> rules);
    Task RunAsync(SubsonicRule rule);
    Task<SubsonicRuleTry> TryAsync(SubsonicRule rule);
    Task<IReadOnlyList<SubsonicPlaylist>> PlaylistsAsync(SubsonicAccount account);
}

public sealed class LocalSubsonicRules(QueueService queue, SubsonicRuleService? service) : ISubsonicRuleHost
{
    private readonly SubsonicRuleService _service = service
        ?? new SubsonicRuleService(queue, new SubsonicRuleStore(queue.Store.DataDirectory), () => [], (_, a) => SubsonicKeychain.Client(a), start: false);

    public bool OnServer => false;
    public IReadOnlyList<SubsonicAccount> Accounts => queue.Settings.Subsonic;
    public IReadOnlyList<SubsonicRule> Rules => queue.Settings.SubsonicRules;
    public IReadOnlyList<MusicDestination> Destinations => MusicPresets.Destinations(queue.Settings.MusicPresets);
    public Task RefreshAsync() => Task.CompletedTask;
    public string? Problem(SubsonicRule rule) => SubsonicRules.Problem(rule, Accounts, Destinations);

    public SubsonicRuleStatus? StateOf(string id) =>
        _service.Store.Peek(id) is { } st ? new(st.LastRun, st.LastMessage, st.LastFailed, st.Log) : null;

    public Task SaveAsync(IReadOnlyList<SubsonicRule> rules)
    {
        queue.Settings.SubsonicRules = [.. rules];
        queue.SaveSettings();
        return Task.CompletedTask;
    }

    private SubsonicRuleService.Entry EntryOf(SubsonicRule r) => new(null, r, Accounts.FirstOrDefault(a => a.Id == r.AccountId), queue.Settings.Music, Destinations);

    public Task RunAsync(SubsonicRule rule) => _service.RunAsync(EntryOf(rule), dryRun: false, CancellationToken.None);

    public async Task<SubsonicRuleTry> TryAsync(SubsonicRule rule)
    {
        var run = await _service.RunAsync(EntryOf(rule), dryRun: true, CancellationToken.None);
        return new(run.Message, run.Matches.Select(m => new SubsonicRuleTry.Item(m.Album.Name, m.Album.Artist, m.Why)).ToList());
    }

    public async Task<IReadOnlyList<SubsonicPlaylist>> PlaylistsAsync(SubsonicAccount account) =>
        SubsonicKeychain.Client(account) is { } c ? await c.PlaylistsAsync() : [];
}

public sealed class ServerSubsonicRules(KnaClient client) : ISubsonicRuleHost
{
    private SubsonicRulesView _view = new([], new Dictionary<string, SubsonicRuleStatus?>());

    public bool OnServer => true;
    public IReadOnlyList<SubsonicAccount> Accounts { get; private set; } = [];
    public IReadOnlyList<SubsonicRule> Rules => _view.Rules;
    public IReadOnlyList<MusicDestination> Destinations { get; private set; } = MusicPresets.Destinations([]);
    public SubsonicRuleStatus? StateOf(string id) => _view.States.GetValueOrDefault(id);
    // the server checks the rest: its folders are not this computer's
    public string? Problem(SubsonicRule rule) => SubsonicRules.Problem(rule with { Delivery = SubsonicDelivery.Download }, Accounts, Destinations);

    public async Task RefreshAsync()
    {
        Accounts = await client.SubsonicAsync();
        _view = await client.SubsonicRulesAsync();
        Destinations = [.. MusicPresets.Destinations([]), .. (await client.MusicPresetsAsync()).Select(p => p.Preset.ToDestination(p.Shared))];
    }

    public async Task SaveAsync(IReadOnlyList<SubsonicRule> rules) => _view = await client.SaveSubsonicRulesAsync(rules);

    public async Task RunAsync(SubsonicRule rule)
    {
        await client.RunSubsonicRuleAsync(rule.Id);
        _view = await client.SubsonicRulesAsync();
    }

    public Task<SubsonicRuleTry> TryAsync(SubsonicRule rule) => client.TrySubsonicRuleAsync(rule);

    public async Task<IReadOnlyList<SubsonicPlaylist>> PlaylistsAsync(SubsonicAccount account) =>
        (await client.BrowseSubsonicAsync(account.Id, "playlists", null)).Playlists ?? [];
}
