using KnA.Core.Localization;
using KnA.Core.Settings;

namespace KnA.Core.Music;

/// <summary>
/// A preset of the audio converter saved by a person: every setting of the music panel except where the files go
/// (output folder, "replace") and how many tracks run at once, which stay those of the moment.
/// </summary>
public sealed record MusicPreset
{
    /// <summary>Stable, so that a Subsonic rule or foobar2000's menu keeps pointing to it when its settings change.</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public MusicSettings Settings { get; init; } = new();

    /// <summary>The preset as a destination, for the pickers that list both.</summary>
    public MusicDestination ToDestination(bool shared = false) => new()
    {
        Id = Id, Name = Name, Settings = Settings, Own = true, Shared = shared,
        Description = "A saved preset: every setting except the output folder and “replace files”, which stay as they are.",
    };
}

/// <summary>The lists of music presets: the desktop's, a server's shared ones, an account's own.</summary>
public static class MusicPresets
{
    public const int MaxName = 80;

    /// <summary>KnA's destinations, then the saved presets (<paramref name="shared"/>: the administrators', seen by a user).</summary>
    public static IReadOnlyList<MusicDestination> Destinations(IEnumerable<MusicPreset> own, IEnumerable<MusicPreset>? shared = null) =>
        [.. QuickMode.MusicDestinations, .. own.Select(p => p.ToDestination()), .. (shared ?? []).Select(p => p.ToDestination(shared: true))];

    /// <summary>The destination or preset the settings are exactly (null: settings of the moment). A saved preset comes first.</summary>
    public static MusicDestination? Match(IReadOnlyList<MusicDestination> all, MusicSettings s) =>
        all.FirstOrDefault(d => d.Own && d.Apply(s) == s) ?? all.FirstOrDefault(d => d.Apply(s) == s);

    /// <summary>Saves the settings under a name: a preset of the list with that name is updated and keeps its id.</summary>
    public static (List<MusicPreset> List, MusicPreset Saved) Save(IReadOnlyList<MusicPreset> list, string? name, MusicSettings settings)
    {
        name = string.Join(' ', (name ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) throw new ArgumentException(L.T("Give the preset a name."));
        if (name.Length > MaxName) throw new ArgumentException(L.T("The preset's name is too long ({0} characters at most).", MaxName));
        var old = list.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var saved = new MusicPreset
        {
            Id = old?.Id ?? "my-" + Guid.NewGuid().ToString("N")[..12], Name = name,
            Settings = settings with { OutputFolder = null, Overwrite = false, Parallel = 0 },
        };
        return (old is null ? [.. list, saved] : [.. list.Select(p => p.Id == old.Id ? saved : p)], saved);
    }

    /// <summary>Why a preset cannot be deleted: a rule still converts with it (null: it can).</summary>
    public static string? InUse(string id, IEnumerable<SubsonicRule> rules, IEnumerable<Arr.ArrInstance>? arr = null)
    {
        var names = rules.Where(r => r.DestinationId == id).Select(r => r.Name.Length > 0 ? r.Name : L.T("Untitled rule"))
            .Concat((arr ?? []).SelectMany(i => i.Rules.Where(r => r.Target == "music:" + id).Select(r => $"{i.Display}: {r.Name}"))).ToList();
        return names.Count == 0 ? null : L.T("An automatic rule converts with this preset ({0}): choose something else there first.", string.Join(", ", names));
    }

    /// <summary>A user became an administrator: their presets join the shared ones, a name already there gets a number.</summary>
    public static List<MusicPreset> Adopt(IReadOnlyList<MusicPreset> shared, IEnumerable<MusicPreset> own)
    {
        var result = shared.ToList();
        foreach (var p in own.Where(p => shared.All(s => s.Id != p.Id)))
        {
            var name = p.Name;
            for (var n = 2; result.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{p.Name} ({n})";
            result.Add(p with { Name = name });
        }
        return result;
    }
}
