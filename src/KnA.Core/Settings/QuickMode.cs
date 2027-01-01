using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Settings;

/// <summary>A size limit of a destination (e.g. Discord's free accounts), in decimal megabytes as the app states it.</summary>
public sealed record QuickLimit
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Decimal megabytes (1 MB = 1,000,000 bytes).</summary>
    public double Mb { get; init; }
    /// <summary>Longest video the app takes there, seconds (null = no length limit): longer files are cut into parts.</summary>
    public double? Seconds { get; init; }
    /// <summary>Largest picture height worth sending at this size (null = the destination's).</summary>
    public int? Height { get; init; }
    /// <summary>Page the limit comes from, and when it was checked.</summary>
    public string? Source { get; init; }
    public string? Checked { get; init; }
    public string? Note { get; init; }
}

/// <summary>Where a quick-mode encode is going: WhatsApp, Telegram, Discord, YouTube, a TV, the archive.</summary>
public sealed record QuickDestination
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public ProfileKind Profile { get; init; } = ProfileKind.Streaming;
    public VideoCodec Codec { get; init; } = VideoCodec.H264;
    public string? Container { get; init; }
    /// <summary>Largest picture height (0 = the source's; KnA never enlarges).</summary>
    public int Height { get; init; }
    public bool TenBit { get; init; }
    public QualityLevel Quality { get; init; } = QualityLevel.Normal;
    public SubtitleMode? Subtitles { get; init; }
    public AudioCodec Audio { get; init; } = AudioCodec.Auto;
    public int? AudioKbps { get; init; }
    public string? Source { get; init; }
    /// <summary>Group of the destination in the pickers ("messages", "social", "video", "home"); unknown = "Other".</summary>
    public string? Category { get; init; }
    public List<QuickLimit> Limits { get; init; } = [];

    public string DisplayName => L.T(Name);
    public string DisplayDescription => L.T(Description);
}

/// <summary>
/// Where the audio converter's output is going (phone, car stereo, archive, streaming): the music settings that suit
/// it, with the page its limits come from. Choosing one replaces the settings, except the output folder and overwrite.
/// </summary>
public sealed record MusicDestination
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public KnA.Core.Music.MusicSettings Settings { get; init; } = new();
    public string? Source { get; init; }
    public string? Checked { get; init; }
    public string? Note { get; init; }
    /// <summary>A preset saved by a person (<see cref="KnA.Core.Music.MusicPreset"/>), shown under the name they gave it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Own { get; init; }
    /// <summary>An administrator's preset, as a user of the server sees it: they can use it, not change it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Shared { get; init; }

    public string DisplayName => Shared ? L.T("{0} (shared)", Name) : Own ? Name : L.T(Name);
    public string DisplayDescription => L.T(Description);

    /// <summary>
    /// The destination's settings, keeping where the files go and how (output folder, overwrite, parallel tracks). KnA's
    /// own destinations leave the automatic tags and foobar2000's DSP alone too; a saved preset has its own.
    /// </summary>
    public KnA.Core.Music.MusicSettings Apply(KnA.Core.Music.MusicSettings current) => Own
        ? Settings with { OutputFolder = current.OutputFolder, Overwrite = current.Overwrite, Parallel = current.Parallel }
        : Settings with { OutputFolder = current.OutputFolder, Overwrite = current.Overwrite, Parallel = current.Parallel, AutoTag = current.AutoTag, Foobar2000Dsp = current.Foobar2000Dsp };
}

/// <summary>A group of destinations in the pickers (Messages, Social networks…).</summary>
public sealed record QuickCategory
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string DisplayName => L.T(Name);
}

/// <summary>The destinations file (shipped, refreshed from the repository).</summary>
public sealed record QuickCatalog
{
    public int Schema { get; init; }
    /// <summary>Date of the last change of the limits (yyyy-MM-dd): a newer file replaces an older one.</summary>
    public string Updated { get; init; } = "";
    public List<QuickCategory> Categories { get; init; } = [];
    public List<QuickDestination> Destinations { get; init; } = [];
    /// <summary>The audio converter's destinations (absent from files older than 2026-12-09).</summary>
    public List<MusicDestination> Music { get; init; } = [];

    /// <summary>
    /// The destinations grouped as the pickers show them, in the file's order of categories; destinations of a
    /// category the file does not list go under "Other" at the end.
    /// </summary>
    public IReadOnlyList<(string Id, string Name, IReadOnlyList<QuickDestination> Destinations)> Groups()
    {
        var groups = new List<(string, string, IReadOnlyList<QuickDestination>)>();
        foreach (var c in Categories)
        {
            var list = Destinations.Where(d => d.Category == c.Id).ToList();
            if (list.Count > 0) groups.Add((c.Id, c.DisplayName, list));
        }
        var known = Categories.Select(c => c.Id).ToHashSet();
        var other = Destinations.Where(d => d.Category is null || !known.Contains(d.Category)).ToList();
        if (other.Count > 0) groups.Add(("other", L.T("Other"), other));
        return groups;
    }
}

/// <summary>What the user chose in quick mode (remembered between sessions).</summary>
public sealed record QuickChoice
{
    public string Destination { get; init; } = "whatsapp";
    /// <summary>Id of the destination's limit (e.g. "free", "nitro"); null = the first one.</summary>
    public string? Limit { get; init; }
    /// <summary>The user's own maximum size, MB (decimal); null = only the destination's limit.</summary>
    public double? MaxSizeMb { get; init; }
    /// <summary>A file too long for the size is cut into parts that each fit (otherwise KnA only warns).</summary>
    public bool Split { get; init; } = true;
}

/// <summary>Quick mode's answer: the settings of the encode and a sentence saying what KnA chose.</summary>
public sealed record QuickPlan(JobSettings Settings, string Summary, double? SizeMb, QuickLimit? Limit);

/// <summary>
/// Quick mode: drop the file, pick where it goes (and optionally a maximum size), Start. KnA picks the GPU, a codec the
/// destination plays and the size; the full editor stays in "Pro" mode. The apps' limits change, so they live in a
/// file (quick-destinations.json) shipped with KnA and refreshed from the repository, each limit with its source and
/// the date it was checked — not hard-coded guesses.
/// </summary>
public static class QuickMode
{
    public const string FileName = "quick-destinations.json";
    public const int CurrentSchema = 1;
    /// <summary>The copy on the repository's master branch: corrected limits reach every KnA without a new release.</summary>
    public static readonly string RemoteUrl = $"https://raw.githubusercontent.com/{AppUpdater.Repository}/master/src/KnA.Core/Settings/{FileName}";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static QuickCatalog? _builtIn;
    private static QuickCatalog? _current;

    /// <summary>The file shipped inside KnA.</summary>
    public static QuickCatalog BuiltIn => _builtIn ??= LoadBuiltIn();

    /// <summary>The destinations in use: the newer of the shipped file and the copy downloaded into the data folder.</summary>
    public static QuickCatalog Catalog => _current ?? BuiltIn;

    private static QuickCatalog LoadBuiltIn()
    {
        using var s = typeof(QuickMode).Assembly.GetManifestResourceStream("KnA.Core.Settings." + FileName)
                      ?? throw new InvalidOperationException(FileName + " is missing from the build.");
        return Parse(new StreamReader(s).ReadToEnd()) ?? throw new InvalidOperationException(FileName + " is not valid.");
    }

    /// <summary>A destinations file, or null when it is not one KnA can use (wrong schema, no destination, bad values).</summary>
    public static QuickCatalog? Parse(string json)
    {
        try
        {
            var c = JsonSerializer.Deserialize<QuickCatalog>(json, Json);
            if (c is null || c.Schema != CurrentSchema || c.Destinations.Count == 0) return null;
            if (c.Music.Any(m => string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Name))) return null;
            if (c.Destinations.Any(d => string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.Name) || d.Height < 0
                                        || d.Limits.Any(l => string.IsNullOrWhiteSpace(l.Id) || l.Mb <= 0 || l.Seconds is <= 0)))
                return null;
            return c;
        }
        catch (JsonException) { return null; }
    }

    private static bool Newer(QuickCatalog a, QuickCatalog b) => string.CompareOrdinal(a.Updated, b.Updated) > 0;

    /// <summary>Uses the copy downloaded earlier into <paramref name="dataDirectory"/> when it is newer than the shipped one.</summary>
    public static void LoadCached(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, FileName);
        try
        {
            if (File.Exists(path) && Parse(File.ReadAllText(path)) is { } cached && Newer(cached, BuiltIn)) _current = cached;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Downloads the repository's copy (at most once a week) and keeps it in the data folder when it is valid and newer.
    /// Failures are silent: the limits in use stay.
    /// </summary>
    public static async Task RefreshAsync(string dataDirectory, CancellationToken ct = default)
    {
        LoadCached(dataDirectory);
        var path = Path.Combine(dataDirectory, FileName);
        try
        {
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(7)) return;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var text = await GitHubReleases.Client.GetStringAsync(RemoteUrl, cts.Token);
            if (Parse(text) is not { } remote) return;
            await File.WriteAllTextAsync(path, text, ct);
            if (Newer(remote, Catalog)) _current = remote;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The audio converter's destinations: the catalogue's, or the shipped ones when its copy has none.</summary>
    public static IReadOnlyList<MusicDestination> MusicDestinations => Catalog.Music.Count > 0 ? Catalog.Music : BuiltIn.Music;

    public static QuickDestination Find(string? id) =>
        Catalog.Destinations.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Catalog.Destinations[0];

    /// <summary>Only a size or length limit can be too small for a long file: whether cutting into parts is offered.</summary>
    public static bool CanSplit(QuickDestination d, QuickChoice choice) => d.Limits.Any(l => l.Mb <= 4000 || l.Seconds is > 0) || choice.MaxSizeMb is > 0;

    /// <summary>Megabytes (decimal, as apps state them) → the MiB of <see cref="EncoderOverrides.TargetSizeMB"/>.</summary>
    public static double ToMiB(double mb) => mb * 1_000_000 / (1024.0 * 1024.0);

    /// <summary>GPUs in the order KnA tries them; the CPU when none makes the codec.</summary>
    private static IReadOnlyList<EncoderBackend> GpuOrder => VideoEncoders.GpuOrder;

    /// <summary>The GPU that makes <paramref name="codec"/> here (10-bit when wanted and possible), or the CPU.</summary>
    public static (EncoderBackend Backend, bool TenBit) PickEncoder(VideoCodec codec, bool tenBit, FfmpegCapabilities? caps)
    {
        if (caps is null) return (EncoderBackend.Software, tenBit);
        // With two cards (integrated + dedicated) the first in the order may make only 8 bit while the other makes 10:
        // the depth that was asked for comes before the order of the makers.
        if (tenBit && GpuOrder.Where(b => caps.IsUsable(codec, b, true)).Cast<EncoderBackend?>().FirstOrDefault() is { } ten) return (ten, true);
        if (GpuOrder.Where(b => caps.IsUsable(codec, b, false)).Cast<EncoderBackend?>().FirstOrDefault() is { } eight) return (eight, false);
        return (EncoderBackend.Software, tenBit);
    }

    /// <summary>
    /// The settings of a quick encode: the destination's container, codec and quality, the GPU that makes the codec,
    /// and — when the destination or the user sets a maximum size — the final file size as the target (audio,
    /// subtitles and the container counted, see <see cref="SizePlanner"/>). Everything else is KnA's automatic plan.
    /// </summary>
    public static QuickPlan Build(QuickChoice choice, FfmpegCapabilities? caps, JobSettings? baseline = null)
    {
        var d = Find(choice.Destination);
        var limit = d.Limits.FirstOrDefault(l => l.Id == choice.Limit) ?? d.Limits.FirstOrDefault();
        double? size = choice.MaxSizeMb is > 0 and var own ? (limit is null ? own : Math.Min(own, limit.Mb)) : limit?.Mb;
        // A limit far above what the picture needs (YouTube's 256 GB) is no target: quality decides, the size stays a limit.
        bool sizeMatters = size is { } sz && (choice.MaxSizeMb is > 0 || sz < 4000);
        var (backend, tenBit) = PickEncoder(d.Codec, d.TenBit, caps);
        int height = limit?.Height is { } lh && (d.Height == 0 || lh < d.Height) ? lh : d.Height;
        var b = new JobSettings();
        var s = b with
        {
            Profile = d.Profile,
            Codec = d.Codec,
            Backend = backend,
            TenBit = tenBit,
            Quality = d.Quality,
            Resolution = height,
            Container = d.Container,
            AudioCodec = d.Audio,
            AudioBitrate = d.AudioKbps,
            Subtitles = d.Subtitles ?? b.Subtitles,
            // The user's track rules and sidecar choice travel with them; the rest is the destination's.
            TrackRules = baseline?.TrackRules ?? b.TrackRules,
            UseSidecarSubtitles = baseline?.UseSidecarSubtitles ?? b.UseSidecarSubtitles,
            Encoder = sizeMatters
                ? new EncoderOverrides { RateControl = RateControl.TargetSize, TargetSizeMB = Math.Floor(ToMiB(size!.Value) * 100) / 100 }   // never rounded up: over the limit
                : new EncoderOverrides(),
            PresetName = null,
            // A size to keep, or a length the app takes: KnA checks the file against them once it is analysed (QuickFit).
            Quick = sizeMatters || limit?.Seconds is > 0
                ? new QuickTarget { Destination = d.Id, SizeMb = sizeMatters ? size!.Value : 0, MaxSeconds = limit?.Seconds, Height = height, Split = choice.Split }
                : null,
        };
        return new QuickPlan(s, Summary(d, limit, sizeMatters ? size : null, s), sizeMatters ? size : null, limit);
    }

    /// <summary>"WhatsApp: H.264 on NVIDIA NVENC, MP4, up to 720p, at most 64 MB."</summary>
    public static string Summary(QuickDestination d, QuickLimit? limit, double? sizeMb, JobSettings s)
    {
        var parts = new List<string>
        {
            s.EffectiveCodec.Display() + (s.EffectiveTenBit ? " 10-bit" : ""),
            s.Backend == EncoderBackend.Software ? L.T("on the CPU (no GPU makes it here)") : L.T("on the GPU ({0})", s.Backend.Display()),
            (s.Container ?? Profiles.Get(d.Profile).Container).ToUpperInvariant(),
            s.Resolution > 0 ? L.T("up to {0}p", s.Resolution) : L.T("original resolution"),
        };
        if (sizeMb is { } mb) parts.Add(L.T("at most {0} MB", mb.ToString(mb >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture)));
        return d.DisplayName + ": " + string.Join(", ", parts) + ".";
    }

    /// <summary>"Story (60 s, 4 GB)": a limit as the pickers show it.</summary>
    public static string LimitLabel(QuickLimit l) =>
        $"{L.T(l.Name)} ({(l.Seconds is { } sec ? QuickFit.Duration(sec) + ", " : "")}{QuickFit.Mb(l.Mb)})";

    /// <summary>Where the destination's limit comes from: "Free account: 20 MB (support.discord.com, checked 2026-12-01)."</summary>
    public static string? LimitSource(QuickLimit? l)
    {
        if (l is null) return null;
        string host = Uri.TryCreate(l.Source, UriKind.Absolute, out var u) ? u.Host : "";
        var text = L.T("{0}: {1} ({2}, checked {3}).", L.T(l.Name),
            (l.Seconds is { } sec ? QuickFit.Duration(sec) + ", " : "") + QuickFit.Mb(l.Mb), host, l.Checked ?? "?");
        return l.Note is { Length: > 0 } n ? text + " " + L.T(n) : text;
    }
}

/// <summary>What the length of a file means for a size-limited destination.</summary>
public enum QuickFitKind
{
    /// <summary>It fits at the destination's resolution.</summary>
    Fits,
    /// <summary>It fits once the resolution is lowered (down to 480p).</summary>
    LowerResolution,
    /// <summary>It is cut into parts that each fit.</summary>
    Split,
    /// <summary>It does not fit with a watchable picture (parts switched off, or too many of them): only a warning.</summary>
    TooLong,
}

public sealed record QuickFitResult(QuickFitKind Kind, int Height, int Parts, double PartSeconds, string Message);

/// <summary>
/// An hour of film does not go into WhatsApp's 64 MB with a picture anybody wants to see. Given the length of the kept
/// part, the audio and the size, KnA looks for the largest resolution whose video bitrate stays watchable (lowering
/// down to 480p), then for the fewest parts that each fit (the destination's resolution or 480p, whichever needs fewer
/// parts), and says what it did — or, when even that is absurd, says so and names a larger limit of the destination.
/// "Watchable" is KnA's rule of thumb, not a standard: about 0.045 bits per pixel per frame for H.264 (HEVC needs
/// about 30 % less, AV1 about 40 % less).
/// </summary>
public static class QuickFit
{
    /// <summary>More parts than this are not a sensible way to send a file.</summary>
    public const int MaxParts = 20;

    public static double MinimumBitsPerPixel(VideoCodec codec) => codec switch
    {
        VideoCodec.HEVC or VideoCodec.VP9 => 0.032,
        VideoCodec.AV1 or VideoCodec.VVC => 0.027,
        _ => 0.045,
    };

    /// <summary>The smallest video bitrate (kb/s) KnA calls watchable at this height.</summary>
    public static double MinimumKbps(VideoCodec codec, Media.VideoStream v, int height, double fps)
    {
        double dar = v.DisplayAspectRatio > 0 ? v.DisplayAspectRatio : v.Height > 0 ? (double)v.Width / v.Height : 16.0 / 9;
        double w = height * dar;
        return w * height * (fps > 0 ? fps : 25) * MinimumBitsPerPixel(codec) / 1000;
    }

    /// <summary>Heights tried, largest first: the destination's (or the source's), then 720, 540, 480; never above the source.</summary>
    internal static List<int> Ladder(int top, int source)
    {
        int start = top > 0 ? Math.Min(top, source) : source;
        var l = new List<int> { start };
        foreach (var h in new[] { 720, 540, 480 })
            if (h < start) l.Add(h);
        return l;
    }

    public static QuickFitResult Assess(JobSettings s, Media.MediaInfo media, JobEdit edit, double audioKbps)
    {
        var q = s.Quick;
        var v = media.PrimaryVideo;
        double seconds = SizePlanner.OutputSeconds(edit, media.Duration);
        if (q is null || v is null || v.Height <= 0 || seconds <= 0) return new(QuickFitKind.Fits, s.Resolution, 1, seconds, "");
        double fps = s.VideoFilters.Fps ?? v.FrameRate;
        var codec = s.EffectiveCodec;
        string container = s.EffectiveContainer;
        // No size limit (only a length one): every height "fits".
        double Video(double sec) => q.SizeMb > 0 ? SizePlanner.Plan(QuickMode.ToMiB(q.SizeMb), sec, [audioKbps], 0, container).VideoKbps : double.MaxValue;
        var ladder = Ladder(q.Height, v.Height);
        string dur = Duration(seconds), size = q.SizeMb > 0 ? Mb(q.SizeMb) : "";
        // The app's length limit: at least this many parts (a little margin, apps count from the first frame).
        int minParts = q.MaxSeconds is > 0 and var max ? (int)Math.Ceiling(seconds / (max - Math.Min(1, max * 0.02))) : 1;

        // 1. One file, at the largest resolution that stays watchable.
        if (minParts == 1)
            foreach (var h in ladder)
                if (Video(seconds) >= MinimumKbps(codec, v, h, fps))
                    return h == ladder[0]
                        ? new(QuickFitKind.Fits, h, 1, seconds, "")
                        : new(QuickFitKind.LowerResolution, h, 1, seconds,
                            L.T("{0} in {1}: the resolution is lowered to {2}p so the picture stays watchable.", dur, size, h));

        // 2. The fewest parts that each fit, each at the largest resolution that stays watchable.
        (int Parts, int Height)? best = null;
        for (int n = Math.Max(2, minParts); n <= MaxParts && best is null; n++)
            foreach (var h in ladder)
                if (Video(seconds / n) >= MinimumKbps(codec, v, h, fps)) { best = (n, h); break; }
        string alternative = Alternative(q);
        string Why(int parts, int height) => minParts > 1 && (q.SizeMb <= 0 || parts == minParts)
            ? L.T("{0} is longer than the {1} this destination takes: cut into {2} parts of about {3}.", dur, Duration(q.MaxSeconds!.Value), parts, Duration(seconds / parts))
            : L.T("{0} does not fit in {1} with a watchable picture: cut into {2} parts of about {3}, each up to {1} ({4}p).", dur, size, parts, Duration(seconds / parts), height);
        if (best is { } b && q.Split)
            return new(QuickFitKind.Split, b.Height, b.Parts, seconds / b.Parts, Why(b.Parts, b.Height) + alternative);
        if (best is { } c)
            return new(QuickFitKind.TooLong, minParts > 1 ? s.Resolution : ladder[^1], c.Parts, seconds / c.Parts,
                (minParts > 1
                    ? L.T("{0} is longer than the {1} this destination takes. Switch on \"cut into parts\" ({2} parts of about {3}), or cut the part you want to send (trim).",
                        dur, Duration(q.MaxSeconds!.Value), c.Parts, Duration(seconds / c.Parts))
                    : L.T("{0} does not fit in {1} with a watchable picture: the file will be bigger or blurry. Switch on \"cut into parts\" ({2} parts of about {3}), or choose a larger limit.",
                        dur, size, c.Parts, Duration(seconds / c.Parts))) + alternative);
        return new(QuickFitKind.TooLong, minParts > 1 ? s.Resolution : ladder[^1], 1, seconds,
            L.T("{0} is far too long for {1}: it would take more than {2} parts. Choose a larger limit, or cut the part you want to send (trim).",
                dur, size.Length > 0 ? size : Duration(q.MaxSeconds ?? seconds), MaxParts) + alternative);
    }

    /// <summary>" Or: WhatsApp — Sent as a document (2 GB)." when the destination has a larger limit.</summary>
    private static string Alternative(QuickTarget q)
    {
        var d = QuickMode.Catalog.Destinations.FirstOrDefault(x => x.Id == q.Destination);
        var bigger = d?.Limits.Where(l => q.SizeMb > 0 && l.Mb > q.SizeMb * 1.5 && (l.Seconds ?? double.MaxValue) >= (q.MaxSeconds ?? double.MaxValue)
                                          || q.MaxSeconds is { } m && (l.Seconds ?? double.MaxValue) > m * 1.5 && (q.SizeMb <= 0 || l.Mb >= q.SizeMb))
            .OrderBy(l => l.Seconds ?? double.MaxValue).ThenBy(l => l.Mb).FirstOrDefault();
        return bigger is null ? "" : " " + L.T("Or choose \"{0}\".", QuickMode.LimitLabel(bigger));
    }

    public static string Mb(double mb) => mb >= 1000
        ? (mb / 1000).ToString("0.#", CultureInfo.CurrentCulture) + " GB"
        : mb.ToString("0.#", CultureInfo.CurrentCulture) + " MB";

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? (t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes:00} min")
            : t.TotalMinutes >= 1 ? (t.Seconds == 0 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalMinutes} min {t.Seconds:00} s")
            : $"{t.Seconds} s";
    }
}
