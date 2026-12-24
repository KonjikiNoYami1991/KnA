using System.Security.Cryptography;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.Core.Arr;

public sealed record ArrCardState(DateTimeOffset? LastCheck, string? LastMessage, bool LastFailed, IReadOnlyList<string> Log);
public sealed record ArrCardPending(string Id, string Title, ArrStage Stage, string? Message);

/// <summary>An app as its settings page shows it (never with its API key). <paramref name="Hook"/>: path of its webhook on a server, null on a computer.</summary>
public sealed record ArrCard(ArrInstance Instance, string Display, bool HasKey, ArrCardState? State, string? Hook, IReadOnlyList<ArrCardPending> Pending);
public sealed record ArrKindForm(IReadOnlyList<ArrField> Fields, IReadOnlyList<ArrOption> Targets, IReadOnlyList<ArrOption> Files);
public sealed record ArrView(IReadOnlyList<ArrCard> Instances, IReadOnlyDictionary<string, ArrKindForm> Kinds);
public sealed record ArrProposal(ArrRule Rule, string About);
public sealed record ArrRuleCount(string Rule, int Count, long Size);
public sealed record ArrTry(int Total, IReadOnlyList<ArrPreview> Items, IReadOnlyList<ArrRuleCount> Rules);

/// <summary>
/// Everything the settings page of Radarr, Sonarr and Lidarr does, on this computer or on a KnA server (client mode). What goes
/// wrong is an <see cref="ArrException"/> (or the remote client's own exception) whose message is for the user.
/// </summary>
public interface IArrHost
{
    Task<ArrView> LoadAsync(CancellationToken ct = default);
    /// <summary>Adds or changes an app; an empty API key keeps the one saved before.</summary>
    Task<ArrView> SaveAsync(ArrInstance instance, CancellationToken ct = default);
    Task<ArrView> DeleteAsync(string id, CancellationToken ct = default);
    Task<ArrCheck> TestAsync(string id, CancellationToken ct = default);
    Task<ArrView> CheckNowAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<ArrProposal>> ProposeAsync(string id, CancellationToken ct = default);
    Task<ArrTry> TryAsync(string id, CancellationToken ct = default);
    Task<int> ApplyAsync(string id, int max, CancellationToken ct = default);
    Task ConnectAsync(string id, string address, CancellationToken ct = default);
    Task<ArrView> DecideAsync(string pendingId, bool replace, CancellationToken ct = default);
}

/// <summary>The apps of this KnA. <paramref name="keepKey"/>: null = the API key goes in the settings (server), else into the keychain (desktop; null value = delete).</summary>
public sealed class ArrHost(QueueService queue, ArrService service, ArrEnvironment env, bool webhooks, Action<ArrInstance, string?>? keepKey = null) : IArrHost
{
    public const string HookPath = "/api/hooks/arr/";
    private readonly object _gate = new();

    public ArrInstance? Find(string id) => queue.Settings.Arr.FirstOrDefault(i => i.Id == id);
    private ArrInstance Get(string id) => Find(id) ?? throw new ArrException(L.T("This app is no longer in KnA."), 404);

    private ArrView View() => new(
        [.. queue.Settings.Arr.Select(i => new ArrCard(i.WithoutSecrets(), i.Display, env.ApiKey(i) is { Length: > 0 },
            service.Store.Read(d => d.Instances.GetValueOrDefault(i.Id) is { } s ? new ArrCardState(s.LastCheck, s.LastMessage, s.LastFailed, s.Log.Take(100).ToList()) : null),
            webhooks ? $"{HookPath}{i.Id}?key={i.HookKey}" : null,
            service.Store.Read(d => d.Pending.Where(p => p.InstanceId == i.Id).Select(p => new ArrCardPending(p.Id, p.Item.Title, p.Stage, p.Message)).ToList())))],
        Enum.GetValues<ArrKind>().ToDictionary(k => k.ToString(), k => new ArrKindForm(ArrForm.Fields(k), ArrForm.Targets(k, queue, service), ArrForm.Files(k))));

    public Task<ArrView> LoadAsync(CancellationToken ct = default) => Task.Run(View, ct);

    public Task<ArrView> SaveAsync(ArrInstance i, CancellationToken ct = default)
    {
        var old = Find(i.Id);
        var url = ArrClient.Normalize(i.Url);
        var key = i.ApiKey?.Trim();
        // the saved key goes only where it was meant to go
        if (key is not { Length: > 0 })
            key = old is not null && old.Kind == i.Kind && ArrClient.Normalize(old.Url) == url && env.ApiKey(old) is { Length: > 0 } saved ? saved
                : throw new ArrException(L.T("Enter the API key ({0}: Settings → General → Security).", i.Kind));
        foreach (var r in i.Rules)
        {
            if (ArrRules.Problem(r, i.Kind, t => service.Resolve(i.Kind, t) is not null) is { } why) throw new ArrException($"{r.Name}: {why}");
            if (r is { Action: ArrAction.Convert, Files: ArrFiles.Elsewhere } && !env.Writable(r.OutputFolder!)) throw new ArrException($"{r.Name}: " + L.T("Output folder outside the allowed media roots."));
        }
        foreach (var p in i.Paths)
            if (!env.Allowed(p.Local)) throw new ArrException(L.T("{0} is outside the folders of this server.", p.Local));
        i = i with
        {
            Url = url.ToString().TrimEnd('/'), ApiKey = keepKey is null ? key : null,
            HookKey = webhooks ? old?.HookKey ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)) : null,
        };
        if (keepKey is not null)
        {
            if (old is not null && old.KeychainKey != i.KeychainKey) keepKey(old, null);
            keepKey(i, key);
        }
        lock (_gate)
        {
            var list = queue.Settings.Arr.ToList();
            var at = list.FindIndex(x => x.Id == i.Id);
            if (at < 0) list.Add(i); else list[at] = i;
            queue.Settings.Arr = list;
            queue.SaveSettings();
        }
        service.Poke(i.Id);
        return LoadAsync(ct);
    }

    public async Task<ArrView> DeleteAsync(string id, CancellationToken ct = default)
    {
        var old = Get(id);
        lock (_gate) { queue.Settings.Arr = queue.Settings.Arr.Where(i => i.Id != id).ToList(); queue.SaveSettings(); }
        keepKey?.Invoke(old, null);
        await service.ForgetAsync(id);
        return View();
    }

    public Task<ArrCheck> TestAsync(string id, CancellationToken ct = default) => service.CheckAsync(Get(id), ct);

    public async Task<ArrView> CheckNowAsync(string id, CancellationToken ct = default)
    {
        Get(id);
        await service.CheckNowAsync(id, ct);
        return View();
    }

    public async Task<IReadOnlyList<ArrProposal>> ProposeAsync(string id, CancellationToken ct = default)
    {
        var i = Get(id);
        return [.. ArrRules.Propose(i.Kind, await service.Client(i).LibraryAsync(ct)).Select(p => new ArrProposal(p.Rule, p.About))];
    }

    public async Task<ArrTry> TryAsync(string id, CancellationToken ct = default)
    {
        // the rules that are off count too: this is what turning them on would do
        var run = await service.DryRunAsync(Get(id), alsoOff: true, ct);
        return new(run.Total, [.. run.Items.Take(300)], [.. run.Rules.Select(r => new ArrRuleCount(r.Rule, r.Count, r.Size))]);
    }

    public Task<int> ApplyAsync(string id, int max, CancellationToken ct = default) => service.ApplyAsync(Get(id), Math.Clamp(max, 1, 500), ct);

    public Task ConnectAsync(string id, string address, CancellationToken ct = default)
    {
        var i = Get(id);
        if (!Uri.TryCreate(address.Trim().TrimEnd('/'), UriKind.Absolute, out var at) || at.Scheme is not ("http" or "https")) throw new ArrException(L.T("This address is not valid: {0}", address));
        if (i.HookKey is not { Length: > 0 } key) throw new ArrException(L.T("Only a KnA server has a webhook: here KnA looks every 10 minutes."));
        return service.Client(i).AddWebhookAsync(at.ToString().TrimEnd('/') + HookPath + i.Id, key, ct);
    }

    public async Task<ArrView> DecideAsync(string pendingId, bool replace, CancellationToken ct = default)
    {
        await service.ResolveHeldAsync(pendingId, replace, ct);
        return View();
    }
}
