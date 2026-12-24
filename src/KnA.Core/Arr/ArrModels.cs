using System.Text.Json.Serialization;

namespace KnA.Core.Arr;

/// <summary>The *arr apps KnA works with (point 8 of docs/TODO.md).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArrKind>))]
public enum ArrKind { Radarr, Sonarr, Lidarr }

/// <summary>What a rule does with the files it matches.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArrAction>))]
public enum ArrAction
{
    /// <summary>Nothing: the file stays as the *arr imported it (and no later rule looks at it).</summary>
    Leave,
    /// <summary>Converted with the rule's <see cref="ArrRule.Target"/>.</summary>
    Convert,
}

/// <summary>Where the converted file goes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArrFiles>))]
public enum ArrFiles
{
    /// <summary>In place of the file the *arr imported (decided by the user, 2026-12-03): the *arr then reads the new one.</summary>
    Replace,
    /// <summary>Next to it, both kept (the *arr keeps managing its own).</summary>
    KeepBoth,
    /// <summary>Into <see cref="ArrRule.OutputFolder"/>; the *arr's file is not touched.</summary>
    Elsewhere,
}

[JsonConverter(typeof(JsonStringEnumConverter<ArrRange>))]
public enum ArrRange { Any, Sdr, Hdr, DolbyVision, HdrOrDolbyVision }

[JsonConverter(typeof(JsonStringEnumConverter<ArrWhen>))]
public enum ArrWhen { Any, New, Upgrade }

/// <summary>A folder as the *arr names it (<paramref name="Remote"/>) and as this machine sees it (<paramref name="Local"/>).</summary>
public sealed record ArrPath(string Remote, string Local);

/// <summary>
/// An automation rule: the first turned-on rule whose conditions all hold decides; when none does nothing happens.
/// Lists match when any of their entries does; empty = any.
/// </summary>
public sealed record ArrRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    /// <summary>Off until the user confirms it.</summary>
    public bool Enabled { get; init; }

    // ------------------------------------------------------------ conditions
    public ArrWhen When { get; init; } = ArrWhen.Any;
    /// <summary>The item's tags in the *arr (names).</summary>
    public List<string> Tags { get; init; } = [];
    public List<string> Genres { get; init; } = [];
    public int MinYear { get; init; }
    public int MaxYear { get; init; }
    /// <summary>Original language, as the *arr names it ("English", "Japanese").</summary>
    public List<string> OriginalLanguages { get; init; } = [];
    /// <summary>Sonarr: "standard", "daily", "anime".</summary>
    public List<string> SeriesTypes { get; init; } = [];
    /// <summary>Lidarr: "Album", "Single", "EP"…</summary>
    public List<string> AlbumTypes { get; init; } = [];
    /// <summary>The quality's name contains one of these ("Bluray-2160p", "WEBDL", "FLAC").</summary>
    public List<string> Qualities { get; init; } = [];
    public List<string> ReleaseGroups { get; init; } = [];
    public List<string> CustomFormats { get; init; } = [];
    public int? MinFormatScore { get; init; }
    /// <summary>Size of the file (Lidarr: of the album), in GB (10⁹ bytes); 0 = any.</summary>
    public double MinGb { get; init; }
    public double MaxGb { get; init; }
    /// <summary>"h264", "hevc", "av1", "mpeg2", "vc1", "mpeg4"…</summary>
    public List<string> VideoCodecs { get; init; } = [];
    /// <summary>Picture height, by class: 2160, 1080, 720 (a 1920×800 film is 1080).</summary>
    public int MinHeight { get; init; }
    public int MaxHeight { get; init; }
    public ArrRange Range { get; init; } = ArrRange.Any;
    /// <summary>Overall bitrate at least, Mb/s.</summary>
    public double MinMbps { get; init; }
    public List<string> AudioCodecs { get; init; } = [];
    public double MinChannels { get; init; }
    public List<string> AudioLanguages { get; init; } = [];
    public List<string> SubtitleLanguages { get; init; } = [];
    /// <summary>Lidarr: only releases that are one image with a CUE sheet.</summary>
    public bool CueImage { get; init; }

    // ------------------------------------------------------------ action
    public ArrAction Action { get; init; } = ArrAction.Convert;
    /// <summary>"preset:NAME" (video), "quick:ID" (a quick destination), "music:ID" (music destination or preset), "copy" (music), "kna:anime"; empty = the default settings.</summary>
    public string? Target { get; init; }
    public ArrFiles Files { get; init; } = ArrFiles.Replace;
    public string? OutputFolder { get; init; }
    /// <summary>Its jobs go before the ones already waiting.</summary>
    public bool First { get; init; }
}

/// <summary>A Radarr, Sonarr or Lidarr that KnA works with.</summary>
public sealed record ArrInstance
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public ArrKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>The API key, only where there is no keychain (the KnA server's settings). Never sent to browsers, never logged.</summary>
    public string? ApiKey { get; init; }
    /// <summary>What the *arr must show to KnA's webhook address (server only).</summary>
    public string? HookKey { get; init; }
    /// <summary>Folders found (or typed) so far; KnA finds them by itself from the file's path and size.</summary>
    public List<ArrPath> Paths { get; init; } = [];
    /// <summary>In order: the first that matches decides.</summary>
    public List<ArrRule> Rules { get; init; } = [];

    [JsonIgnore] public string Display => Name.Length > 0 ? Name : Kind + " · " + Url;
    [JsonIgnore] public string KeychainKey => Remote.SecretStores.Key("arr:" + Url.TrimEnd('/'), Kind.ToString());
    public ArrInstance WithoutSecrets() => this with { ApiKey = null, HookKey = null };
}

/// <summary>
/// One imported file (Lidarr: one album) with everything the rules look at, whatever it came from: the *arr's API, then
/// KnA's own analysis of the file where that is better.
/// </summary>
public sealed record ArrItem
{
    public ArrKind Kind { get; init; }
    /// <summary>The film, series or artist.</summary>
    public int ItemId { get; init; }
    public int AlbumId { get; init; }
    public string Title { get; init; } = "";
    public int Year { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? OriginalLanguage { get; init; }
    public string? SeriesType { get; init; }
    public string? AlbumType { get; init; }
    /// <summary>The item's folder, as the *arr names it.</summary>
    public string Folder { get; init; } = "";
    /// <summary>One file; Lidarr: the album's.</summary>
    public IReadOnlyList<ArrFile> Files { get; init; } = [];
    public bool Upgrade { get; init; }

    public string? Quality { get; init; }
    public string? ReleaseGroup { get; init; }
    public IReadOnlyList<string> CustomFormats { get; init; } = [];
    public int FormatScore { get; init; }
    public string? VideoCodec { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool Hdr { get; init; }
    public bool DolbyVision { get; init; }
    public double Minutes { get; init; }
    public string? AudioCodec { get; init; }
    public double Channels { get; init; }
    public IReadOnlyList<string> AudioLanguages { get; init; } = [];
    public IReadOnlyList<string> SubtitleLanguages { get; init; } = [];
    public bool CueImage { get; init; }

    [JsonIgnore] public long Size => Files.Sum(f => f.Size);
    [JsonIgnore] public double Mbps => Minutes > 0 ? Size * 8 / (Minutes * 60) / 1e6 : 0;
    /// <summary>2160 / 1080 / 720 / 576 / 480 whatever the crop (1920×800 is 1080).</summary>
    [JsonIgnore] public int HeightClass => Math.Max(Height, (int)Math.Round(Width * 9 / 16.0)) switch
    {
        > 1440 => 2160, > 800 => 1080, > 620 => 720, > 500 => 576, > 0 => 480, _ => 0,
    };
    /// <summary>What makes an import the same one: the file ids and sizes.</summary>
    [JsonIgnore] public string Key => string.Join("|", Files.Select(f => $"{f.Path}:{f.Size}").Order(StringComparer.Ordinal));
}

/// <summary>A file of the *arr's library: its id there, its path as the *arr names it, its size; <paramref name="TrackIds"/>: Lidarr's tracks in it.</summary>
public sealed record ArrFile(int Id, string Path, long Size)
{
    public IReadOnlyList<int> TrackIds { get; init; } = [];
    /// <summary>What the *arr knew of the file (quality, release group, languages…) as JSON: given back to the converted one.</summary>
    public string? Known { get; init; }
}

/// <summary>A finished download Lidarr could not import (an image with a CUE sheet, typically).</summary>
public sealed record ArrStuck(string DownloadId, int ArtistId, int AlbumId, string Title, string OutputPath);

/// <summary>A release of an album: its tracks in order (disc, then number), with their lengths.</summary>
public sealed record ArrRelease(int Id, bool Monitored, IReadOnlyList<(int Id, double Seconds)> Tracks);
