using System.Collections.Concurrent;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Settings;

namespace KnA.Core.Accounts;

/// <summary>What a web account keeps for itself; null fields fall back to the server's (the administrators') values.</summary>
public sealed record UserSettings
{
    /// <summary>The defaults of the quick form.</summary>
    public JobSettings? Defaults { get; init; }
    public string? Theme { get; init; }
    /// <summary>The account's own "Pro" / quick mode switch and quick-mode choice.</summary>
    public bool? Pro { get; init; }
    public QuickChoice? Quick { get; init; }
    /// <summary>The account's own audio converter settings.</summary>
    public KnA.Core.Music.MusicSettings? Music { get; init; }
    /// <summary>The account's own presets of the audio converter.</summary>
    public List<KnA.Core.Music.MusicPreset>? MusicPresets { get; init; }
    /// <summary>The account's own Subsonic libraries (with their passwords: never sent to the browser).</summary>
    public List<KnA.Core.Music.SubsonicAccount>? Subsonic { get; init; }
    /// <summary>The account's automatic rules on its own libraries.</summary>
    public List<KnA.Core.Music.SubsonicRule>? SubsonicRules { get; init; }
    /// <summary>The account's AcoustID user key (linked by the person; never sent to the browser).</summary>
    public string? AcoustIdUserKey { get; init; }

    /// <summary>The settings as an administrator's browser sees them: the Subsonic passwords and keys stay on the server.</summary>
    public UserSettings WithoutSecrets() => this with { Subsonic = Subsonic?.Select(a => a.WithoutSecrets()).ToList(), AcoustIdUserKey = null };
}

/// <summary>
/// Each web account's own presets and settings: users/&lt;id&gt;/presets.json and settings.json in the data folder.
/// An account sees the built-in presets, the shared ones (the administrators': presets.json of the data folder, also
/// used by the desktop app, watch folders and the command line) and its own; an own preset with the name of a shared
/// one takes its place for that account. Administrators save into the shared presets and settings and may see,
/// share and delete every account's.
/// </summary>
public sealed class UserDataStore(string dataDirectory, PresetStore shared)
{
    private readonly ConcurrentDictionary<Guid, PresetStore> _presets = new();
    private readonly object _lock = new();

    public PresetStore Shared => shared;
    private string UsersFolder => Path.Combine(dataDirectory, "users");
    public string FolderOf(Guid id) => Path.Combine(UsersFolder, id.ToString("N"));

    /// <summary>The account's own presets (not the shared ones).</summary>
    public PresetStore PresetsOf(Guid id) => _presets.GetOrAdd(id, x => new PresetStore(FolderOf(x)));

    /// <summary>
    /// Every preset the account sees, each marked <see cref="Preset.Scope"/> "own" or "shared"; with no account
    /// (<paramref name="ownPresets"/> false: administrators, accounts switched off) the built-in and shared ones.
    /// </summary>
    public IReadOnlyList<Preset> Visible(Guid id, bool ownPresets)
    {
        var own = ownPresets ? PresetsOf(id).User : [];
        var names = own.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [
            .. PresetStore.BuiltIns,
            .. shared.User.Where(p => !names.Contains(p.Name)).Select(p => p with { Scope = "shared" }),
            .. own.Select(p => p with { Scope = "own" }),
        ];
    }

    /// <summary>A preset by name as the account sees it: its own first, then the shared and built-in ones.</summary>
    public Preset? Get(Guid id, bool ownPresets, string name) =>
        (ownPresets ? PresetsOf(id).User.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null)
        ?? shared.Get(name);

    /// <summary>Every account's own presets (the administrators' view), by account id.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Preset>> AllOwnPresets()
    {
        var result = new Dictionary<Guid, IReadOnlyList<Preset>>();
        if (!Directory.Exists(UsersFolder)) return result;
        foreach (var dir in Directory.EnumerateDirectories(UsersFolder))
            if (Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) && PresetsOf(id).User is { Count: > 0 } list)
                result[id] = list;
        return result;
    }

    // ------------------------------------------------------------------ settings

    public UserSettings SettingsOf(Guid id)
    {
        var path = Path.Combine(FolderOf(id), "settings.json");
        lock (_lock)
        {
            try
            {
                if (File.Exists(path)) return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), SettingsStore.Json) ?? new();
            }
            catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
            return new();
        }
    }

    public void SaveSettings(Guid id, UserSettings settings)
    {
        var dir = FolderOf(id);
        var path = Path.Combine(dir, "settings.json");
        lock (_lock)
        {
            Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, SettingsStore.Json));
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>
    /// Back to the shared settings: the account's own values go, its Subsonic libraries (with their passwords) and
    /// their rules stay, since they are not settings with a shared counterpart, and so do its music presets.
    /// </summary>
    public void ResetSettings(Guid id) => UpdateSettings(id, s => new UserSettings { Subsonic = s.Subsonic, SubsonicRules = s.SubsonicRules, MusicPresets = s.MusicPresets, AcoustIdUserKey = s.AcoustIdUserKey });

    /// <summary>
    /// Reads, changes and saves the account's settings as one step, so two saves at the same time (the theme from one
    /// tab, a Subsonic library from another) never lose each other's change. Returns the saved settings.
    /// </summary>
    public UserSettings UpdateSettings(Guid id, Func<UserSettings, UserSettings> change)
    {
        lock (_lock)
        {
            var updated = change(SettingsOf(id));
            SaveSettings(id, updated);
            return updated;
        }
    }

    /// <summary>
    /// Takes the account's own Subsonic libraries out of its settings (it became an administrator: they join the shared
    /// list). Returns them, passwords included; none when it had none.
    /// </summary>
    public List<KnA.Core.Music.SubsonicAccount> TakeSubsonic(Guid id)
    {
        List<KnA.Core.Music.SubsonicAccount> taken = [];
        lock (_lock)
        {
            if (SettingsOf(id).Subsonic is not { Count: > 0 }) return taken;
            UpdateSettings(id, s => { taken = s.Subsonic!; return s with { Subsonic = null }; });
        }
        return taken;
    }

    /// <summary>Takes the account's own Subsonic rules out of its settings (it became an administrator), as <see cref="TakeSubsonic"/>.</summary>
    public List<KnA.Core.Music.SubsonicRule> TakeSubsonicRules(Guid id)
    {
        List<KnA.Core.Music.SubsonicRule> taken = [];
        lock (_lock)
        {
            if (SettingsOf(id).SubsonicRules is not { Count: > 0 }) return taken;
            UpdateSettings(id, s => { taken = s.SubsonicRules!; return s with { SubsonicRules = null }; });
        }
        return taken;
    }

    /// <summary>Takes the account's own music presets out of its settings (it became an administrator), as <see cref="TakeSubsonic"/>.</summary>
    public List<KnA.Core.Music.MusicPreset> TakeMusicPresets(Guid id)
    {
        List<KnA.Core.Music.MusicPreset> taken = [];
        lock (_lock)
        {
            if (SettingsOf(id).MusicPresets is not { Count: > 0 }) return taken;
            UpdateSettings(id, s => { taken = s.MusicPresets!; return s with { MusicPresets = null }; });
        }
        return taken;
    }

    /// <summary>The account was deleted: its presets and settings go with it.</summary>
    public void Delete(Guid id)
    {
        _presets.TryRemove(id, out _);
        lock (_lock)
            try { if (Directory.Exists(FolderOf(id))) Directory.Delete(FolderOf(id), recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
    }
}
