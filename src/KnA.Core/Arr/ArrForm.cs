using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Arr;

/// <summary>A choice of a picker.</summary>
public sealed record ArrOption(string Value, string Label);

/// <summary>
/// A condition of a rule as a form shows it. <paramref name="Key"/> is the property's JSON name; <paramref name="Type"/>: "list" (comma separated),
/// "number" or "choice". One description for the desktop and the web page, so that they cannot differ.
/// </summary>
public sealed record ArrField(string Key, string Label, string Type, string? Hint = null, IReadOnlyList<ArrOption>? Options = null);

public static class ArrForm
{
    public static IReadOnlyList<ArrField> Fields(ArrKind kind)
    {
        ArrOption none = new("0", L.T("Any"));
        ArrOption[] heights = [none, new("2160", "2160p (4K)"), new("1080", "1080p"), new("720", "720p"), new("576", "576p"), new("480", "480p")];
        var video = kind != ArrKind.Lidarr;
        var all = new List<ArrField?>
        {
            new("when", L.T("Import"), "choice", null, [new("Any", L.T("Any")), new("New", L.T("Only new")), new("Upgrade", L.T("Only upgrades"))]),
            new("tags", L.T("Tags"), "list", L.T("the tags given in {0}", kind)),
            new("genres", L.T("Genres"), "list"),
            new("minYear", L.T("Year from"), "number"), new("maxYear", L.T("Year to"), "number"),
            video ? new("originalLanguages", L.T("Original language"), "list", "English, Japanese…") : null,
            kind == ArrKind.Sonarr ? new("seriesTypes", L.T("Series type"), "list", "standard, daily, anime") : null,
            video ? null : new("albumTypes", L.T("Album type"), "list", "Album, EP, Single…"),
            new("qualities", L.T("Quality contains"), "list", video ? "Bluray-1080p, WEBDL, Remux…" : "FLAC, MP3-320…"),
            new("releaseGroups", L.T("Release group"), "list"),
            new("customFormats", L.T("Custom formats"), "list"),
            new("minFormatScore", L.T("Custom format score, at least"), "number"),
            new("minGb", L.T("Size from (GB)"), "number"), new("maxGb", L.T("Size to (GB)"), "number"),
            video ? new("videoCodecs", L.T("Video codec"), "list", "h264, hevc, av1, mpeg2, vc1…") : null,
            video ? new("minHeight", L.T("Resolution from"), "choice", null, heights) : null,
            video ? new("maxHeight", L.T("Resolution to"), "choice", null, heights) : null,
            video ? new("range", L.T("Dynamic range"), "choice", null,
                [new("Any", L.T("Any")), new("Sdr", "SDR"), new("Hdr", L.T("HDR (not Dolby Vision)")), new("DolbyVision", "Dolby Vision"), new("HdrOrDolbyVision", L.T("HDR or Dolby Vision"))]) : null,
            video ? new("minMbps", L.T("Bitrate from (Mb/s)"), "number") : null,
            new("audioCodecs", L.T("Audio codec contains"), "list", video ? "TrueHD, DTS, FLAC…" : "FLAC, ALAC, MP3…"),
            video ? new("minChannels", L.T("Audio channels, at least"), "number") : null,
            video ? new("audioLanguages", L.T("Audio language"), "list", "ita, eng…") : null,
            video ? new("subtitleLanguages", L.T("Subtitle language"), "list", "ita, eng…") : null,
            video ? null : new("cueImage", L.T("Release"), "choice", null, [new("False", L.T("In tracks")), new("True", L.T("One image + CUE, not imported by Lidarr"))]),
        };
        return [.. all.OfType<ArrField>()];
    }

    /// <summary>What a rule may convert with.</summary>
    public static IReadOnlyList<ArrOption> Targets(ArrKind kind, QueueService queue, ArrService service)
    {
        if (kind == ArrKind.Lidarr)
            return [new("copy", L.T("Split into tracks, audio copied")), .. MusicPresets.Destinations(queue.Settings.MusicPresets).Select(d => new ArrOption("music:" + d.Id, d.DisplayName))];
        List<ArrOption> all =
        [
            new("quick:archive", ""), new(ArrRules.AnimeTarget, L.T("Anime: {0}", PresetStore.AnimeArchive.Name)),
            .. QuickMode.Catalog.Destinations.Where(d => d.Id != "archive").Select(d => new ArrOption("quick:" + d.Id, d.DisplayName)),
            .. queue.Presets.All.Select(p => new ArrOption("preset:" + p.Name, L.T("Preset: {0}", p.Name))),
            new("", L.T("The settings for new files")),
        ];
        all[0] = all[0] with { Label = QuickMode.Catalog.Destinations.FirstOrDefault(d => d.Id == "archive")?.DisplayName ?? "archive" };
        // only what makes a film out of a film
        return [.. all.Where(o => service.Resolve(kind, o.Value) is not null)];
    }

    public static IReadOnlyList<ArrOption> Files(ArrKind kind) =>
    [
        new("Replace", L.T("In place of the original")), new("KeepBoth", L.T("Next to the original, both kept")), new("Elsewhere", L.T("Into another folder")),
    ];
}
