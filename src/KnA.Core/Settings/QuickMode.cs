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
    public List<QuickLimit> Limits { get; init; } = [];

    public string DisplayName => L.T(Name);
    public string DisplayDescription => L.T(Description);
}

/// <summary>The destinations file (shipped, refreshed from the repository).</summary>
public sealed record QuickCatalog
{
    public int Schema { get; init; }
    /// <summary>Date of the last change of the limits (yyyy-MM-dd): a newer file replaces an older one.</summary>
    public string Updated { get; init; } = "";
    public List<QuickDestination> Destinations { get; init; } = [];
}

/// <summary>What the user chose in quick mode (remembered between sessions).</summary>
public sealed record QuickChoice
{
    public string Destination { get; init; } = "whatsapp";
    /// <summary>Id of the destination's limit (e.g. "free", "nitro"); null = the first one.</summary>
    public string? Limit { get; init; }
    /// <summary>The user's own maximum size, MB (decimal); null = only the destination's limit.</summary>
    public double? MaxSizeMb { get; init; }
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
            if (c.Destinations.Any(d => string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.Name) || d.Height < 0
                                        || d.Limits.Any(l => string.IsNullOrWhiteSpace(l.Id) || l.Mb <= 0)))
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

    public static QuickDestination Find(string? id) =>
        Catalog.Destinations.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Catalog.Destinations[0];

    /// <summary>Megabytes (decimal, as apps state them) → the MiB of <see cref="EncoderOverrides.TargetSizeMB"/>.</summary>
    public static double ToMiB(double mb) => mb * 1_000_000 / (1024.0 * 1024.0);

    /// <summary>GPUs in the order KnA tries them; the CPU when none makes the codec.</summary>
    private static readonly EncoderBackend[] GpuOrder =
        [EncoderBackend.Nvenc, EncoderBackend.Qsv, EncoderBackend.Amf, EncoderBackend.VideoToolbox, EncoderBackend.Vaapi, EncoderBackend.Vulkan];

    /// <summary>The GPU that makes <paramref name="codec"/> here (10-bit when wanted and possible), or the CPU.</summary>
    public static (EncoderBackend Backend, bool TenBit) PickEncoder(VideoCodec codec, bool tenBit, FfmpegCapabilities? caps)
    {
        if (caps is null) return (EncoderBackend.Software, tenBit);
        foreach (var b in GpuOrder)
        {
            if (tenBit && caps.IsUsable(codec, b, true)) return (b, true);
            if (caps.IsUsable(codec, b, false)) return (b, false);
        }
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
        bool sizeMatters = size is { } sz && (choice.MaxSizeMb is > 0 || sz <= 4000);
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
                ? new EncoderOverrides { RateControl = RateControl.TargetSize, TargetSizeMB = Math.Round(ToMiB(size!.Value), 2) }
                : new EncoderOverrides(),
            PresetName = null,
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

    /// <summary>Where the destination's limit comes from: "Free account: 20 MB (support.discord.com, checked 2026-12-01)."</summary>
    public static string? LimitSource(QuickLimit? l)
    {
        if (l is null) return null;
        string host = Uri.TryCreate(l.Source, UriKind.Absolute, out var u) ? u.Host : "";
        var text = L.T("{0}: {1} MB ({2}, checked {3}).", L.T(l.Name), l.Mb.ToString("0", CultureInfo.InvariantCulture), host, l.Checked ?? "?");
        return l.Note is { Length: > 0 } n ? text + " " + L.T(n) : text;
    }
}
