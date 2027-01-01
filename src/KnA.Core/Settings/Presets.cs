using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Settings;

public sealed record Preset(string Name, string? Description, JobSettings Settings, bool BuiltIn = false)
{
    /// <summary>
    /// Web server only, in what an account is shown: "own" (the account's) or "shared" (the administrators', seen by
    /// every account). Never stored.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Scope { get; init; }

    /// <summary>"fast", "balanced" or "best": one of the three fitted to this machine (<see cref="MachineProfiles"/>). Never stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Machine { get; init; }

    /// <summary>The few words of its card on the main window (the presets fitted to this machine have one). Never stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PresetCard? Card { get; init; }
}

/// <summary>A preset as a card: its name, what it is for in one line, and how long a film takes (or that nobody timed it yet).</summary>
/// <param name="Note">Something out of the ordinary on this machine, shown when the card is chosen.</param>
public sealed record PresetCard(string Title, string Line, string Time, bool Timed, string? Note);

/// <summary>Built-in presets plus the user's own (presets.json in the data folder).</summary>
public sealed class PresetStore(string dataDirectory)
{
    private readonly object _lock = new();
    private string FilePath => Path.Combine(dataDirectory, "presets.json");

    /// <summary>KnA's own presets: three fitted to this machine (<see cref="MachineProfiles"/>), then the ones that are the same everywhere.</summary>
    public static IReadOnlyList<Preset> BuiltIns => [.. MachineProfiles.Current, .. Everywhere];

    /// <summary>What an automatic rule converts anime with.</summary>
    public static Preset AnimeArchive => Everywhere[0];

    private static IReadOnlyList<Preset> Everywhere => [
        new(L.T("Anime archive — HEVC 10-bit"), L.T("MKV, HEVC 10-bit on the CPU, subtitles and fonts kept."),
            new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, TenBit = true, Quality = QualityLevel.High, Resolution = 0, Subtitles = SubtitleMode.Softsub }, true),
        new(L.T("Anime archive — AV1 10-bit"), L.T("MKV, SVT-AV1 10-bit, smallest files, subtitles and fonts kept."),
            new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.AV1, TenBit = true, Quality = QualityLevel.AboveNormal, Resolution = 0, Subtitles = SubtitleMode.Softsub }, true),
        new(L.T("Hardsub 1080p — H.264"), L.T("MP4 with burned subtitles that plays everywhere."),
            new JobSettings { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Quality = QualityLevel.Normal, Resolution = 1080, Subtitles = SubtitleMode.Hardsub }, true),
        new(L.T("Hardsub 720p — phones"), L.T("Small MP4 with burned subtitles, stereo audio."),
            new JobSettings { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Quality = QualityLevel.BelowNormal, Resolution = 720, Subtitles = SubtitleMode.Hardsub, AudioFilters = new() { DownmixStereo = true } }, true),
        new(L.T("TV / Blu-ray player"), L.T("H.264 High@4.1 with AAC, burned subtitles."),
            new JobSettings { Profile = ProfileKind.BlurayAac, Quality = QualityLevel.High, Resolution = 1080, Subtitles = SubtitleMode.Hardsub }, true),
        new(L.T("HDR → SDR"), L.T("Converts HDR/Dolby Vision to SDR H.264 for any screen."),
            new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Hdr = HdrMode.ToneMapSdr, Quality = QualityLevel.High, Resolution = 0, Subtitles = SubtitleMode.Softsub }, true),
        new(L.T("Workraw"), L.T("Fast-decoding raw for timing and typesetting."),
            new JobSettings { Profile = ProfileKind.Workraw, Quality = QualityLevel.Normal, Resolution = 720 }, true),
        new(L.T("Screenshots every 10 s (PNG)"), L.T("PNG images with subtitles, for checks and thumbnails."),
            new JobSettings { Profile = ProfileKind.Images, Resolution = 0, Subtitles = SubtitleMode.Hardsub, Images = new() { Format = ImageFormat.Png, Mode = ImageMode.Interval, IntervalSeconds = 10 } }, true),
        new(L.T("Extract all streams"), L.T("Demux every track, attachment and chapter."),
            new JobSettings { Profile = ProfileKind.Demux }, true),
    ];

    public IReadOnlyList<Preset> User
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(FilePath))
                        return JsonSerializer.Deserialize<List<Preset>>(File.ReadAllText(FilePath), SettingsStore.Json) ?? [];
                }
                catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
                return [];
            }
        }
    }

    public IReadOnlyList<Preset> All => [.. BuiltIns, .. User];

    public Preset? Get(string name) =>
        All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? BuiltInsAnyLanguage().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public Preset Save(Preset preset)
    {
        if (string.IsNullOrWhiteSpace(preset.Name)) throw new ArgumentException(L.T("The preset needs a name."));
        if (BuiltIns.Any(b => b.Name.Equals(preset.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(L.T("A built-in preset already has this name."));
        var p = preset with { Name = preset.Name.Trim(), BuiltIn = false, Scope = null, Machine = null, Card = null, Settings = preset.Settings with { PresetName = preset.Name.Trim() } };
        lock (_lock)
        {
            var list = User.Where(u => !u.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Append(p).OrderBy(u => u.Name).ToList();
            Write(list);
        }
        return p;
    }

    public bool Delete(string name)
    {
        lock (_lock)
        {
            var list = User.ToList();
            int n = list.RemoveAll(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (n > 0) Write(list);
            return n > 0;
        }
    }

    private void Write(List<Preset> list)
    {
        Directory.CreateDirectory(dataDirectory);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, SettingsStore.Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    // Send-to shortcuts may have been created in another language.
    private static IEnumerable<Preset> BuiltInsAnyLanguage() => BuiltIns;
}

/// <summary>The questions of the preset wizard.</summary>
public enum WizardGoal { Archive, Tv, Web, Phone, OldPlayer, Editing, Images, Extract }
public enum WizardCodec { Compatible, Balanced, Smallest }
public enum WizardSpeed { BestQuality, Fast }
public enum WizardAudio { Keep, Stereo, Normalize }

public sealed record WizardAnswers(
    WizardGoal Goal,
    WizardCodec Codec = WizardCodec.Balanced,
    WizardSpeed Speed = WizardSpeed.BestQuality,
    QualityLevel Quality = QualityLevel.Normal,
    int Resolution = 0,
    SubtitleMode Subtitles = SubtitleMode.Hardsub,
    WizardAudio Audio = WizardAudio.Keep,
    HdrMode Hdr = HdrMode.Auto,
    VideoFilterSettings? Filters = null);

/// <summary>Turns plain-language answers into settings (see <see cref="PresetWizard"/> for the detailed steps).</summary>
public static partial class PresetWizard
{
    /// <summary>The short answers of earlier versions, as the detailed ones.</summary>
    public static JobSettings Build(WizardAnswers a, FfmpegCapabilities? caps)
    {
        var d = new Dictionary<string, string>
        {
            ["goal"] = a.Goal.ToString(),
            ["codec"] = a.Goal is WizardGoal.Phone or WizardGoal.Tv or WizardGoal.Editing ? "H264"
                : a.Codec switch { WizardCodec.Compatible => "H264", WizardCodec.Smallest => "AV1", _ => "HEVC" },
            ["encoder"] = a.Speed == WizardSpeed.Fast ? "gpu" : "Software",
            ["quality"] = a.Quality.ToString(),
            ["resolution"] = a.Resolution.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["subtitles"] = a.Subtitles.ToString(),
            ["mix"] = a.Audio switch { WizardAudio.Stereo => "stereo", WizardAudio.Normalize => "normalize", _ => "keep" },
            ["hdr"] = a.Hdr.ToString(),
        };
        var s = Build(d, caps);
        return a.Filters is null ? s : s with { VideoFilters = a.Filters };
    }
}
