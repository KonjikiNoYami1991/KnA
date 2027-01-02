using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Tools;

namespace KnA.Core.Settings;

/// <summary>How fast one quality profile was on one card (or the processor): frames per second in Full HD.</summary>
public sealed record ProfileSpeed(EncoderBackend Backend, string Profile, double Fps);

/// <summary>What the compatibility test measured, and the cards and processor it belongs to.</summary>
public sealed record MachineSpeeds(string Parts, List<ProfileSpeed> Speeds)
{
    /// <summary>The picture of each encoder at several weights; empty in the settings of a test that did not measure it.</summary>
    public List<ProfileQuality> Quality { get; init; } = [];
}

/// <summary>
/// "Fast", "Balanced" and "Best quality" among the built-in presets, fitted to the machine that encodes: what the hardware
/// detection found decides what can be used, what the compatibility test timed decides which card does it and with which
/// of the encoder's steps. Without the test they work all the same, in KnA's usual order of cards, and say so.
/// "Best quality" also asks which card makes the better picture at the same file size (<see cref="EncoderQuality"/>); a
/// difference the measure could get wrong decides nothing.
/// </summary>
public static class MachineProfiles
{
    public const string Fast = "fast", Balanced = "balanced", Best = "best";
    public static IReadOnlyList<string> Ids { get; } = [Fast, Balanced, Best];

    /// <summary>"Faster" means at least this much: below it the encoder's quicker step only costs quality.</summary>
    private const double WorthIt = 1.1;
    /// <summary>A two-hour film in more than twelve hours: the slowest step is not for this machine.</summary>
    private const double TooSlowFps = 4;

    /// <summary>What the test measured on this machine (set by the queue); null = never tried, or its parts changed.</summary>
    public static MachineSpeeds? Measured { get; set; }

    public static string Name(string id) => id switch
    {
        Fast => L.T("This computer — Fast"),
        Balanced => L.T("This computer — Balanced"),
        _ => L.T("This computer — Best quality"),
    };

    private static QualityLevel Quality(string id) => id switch { Fast => QualityLevel.Normal, Balanced => QualityLevel.AboveNormal, _ => QualityLevel.VeryHigh };

    /// <summary>The presets for this machine as it is known now.</summary>
    public static IReadOnlyList<Preset> Current => Build(RigayaEncoders.HostCapabilities, Measured?.Speeds ?? [], Measured?.Quality);

    public static IReadOnlyList<Preset> Build(FfmpegCapabilities? caps, IReadOnlyList<ProfileSpeed> speeds, IReadOnlyList<ProfileQuality>? quality = null) => Ids.Select(id =>
    {
        var (backend, ten) = Pick(id, caps, speeds, quality);
        var steps = Steps(id, backend, speeds);
        var fps = caps is null ? null : Fps(speeds, backend, steps);
        var note = Note(id, caps is not null, steps != id);
        if (id == Best && caps is not null && QualityNote(backend, caps, quality ?? []) is { } seen) note = note is null ? seen : note + " " + seen;
        return new Preset(Name(id), Describe(backend, ten, caps is not null, fps, note), Settings(id, backend, ten, steps), true) { Machine = id, Card = Card(id, fps, note) };
    }).ToList();

    /// <summary>
    /// The card: the fastest measured one that makes HEVC at 10 bit, else the first in KnA's order. A card that only makes 8 bit
    /// is left out of "Best quality": gradients and HDR are lost there, whatever the encoder.
    /// "Best quality" goes to the card that is fastest at "Balanced", not at its own slowest steps: how much work those are
    /// differs from maker to maker, so the card that does less there would win for the wrong reason. Another card takes its place only
    /// when the test saw a better picture at the same file size, beyond the measure's error, and a film stays under twelve hours.
    /// The processor never takes a card's place: a film would take many times longer, and nobody asked for that. When it
    /// does better, it is said (<see cref="QualityNote"/>), and the person chooses.
    /// </summary>
    internal static (EncoderBackend Backend, bool TenBit) Pick(string id, FfmpegCapabilities? caps, IReadOnlyList<ProfileSpeed> speeds, IReadOnlyList<ProfileQuality>? quality = null)
    {
        var (backend, ten) = QuickMode.PickEncoder(VideoCodec.HEVC, true, caps);
        if (caps is null || backend == EncoderBackend.Software) return (EncoderBackend.Software, true);
        if (id == Best && !ten && caps.IsUsable(VideoCodec.HEVC, EncoderBackend.Software, true)) return (EncoderBackend.Software, true);
        var by = id == Best ? Balanced : id;
        var cards = speeds.Where(s => s.Profile == by && s.Backend != EncoderBackend.Software && caps.IsUsable(VideoCodec.HEVC, s.Backend, ten)
            && Fps(speeds, s.Backend, id) is not null).OrderByDescending(s => s.Fps).Select(s => s.Backend).Distinct().ToList();
        if (cards.Count == 0) return (backend, ten);
        var chosen = cards[0];
        if (id == Best && ten)
            foreach (var other in cards.Skip(1))
                if (EncoderQuality.Compare(Of(quality, other), Of(quality, chosen)) is { Better: true } && Fps(speeds, other, Steps(id, other, speeds)) >= TooSlowFps) chosen = other;
        return (chosen, ten);
    }

    private static ProfileQuality? Of(IReadOnlyList<ProfileQuality>? quality, EncoderBackend b) => quality?.LastOrDefault(q => q.Backend == b);

    /// <summary>What the comparison of pictures said about the chosen encoder, in plain words; null when nothing was compared.</summary>
    internal static string? QualityNote(EncoderBackend chosen, FfmpegCapabilities caps, IReadOnlyList<ProfileQuality> quality)
    {
        var gaps = quality.Where(q => q.Backend != chosen && caps.IsUsable(VideoCodec.HEVC, q.Backend, true))
            .Select(q => (q.Backend, q.Fps, Gap: EncoderQuality.Compare(Of(quality, chosen), q))).Where(x => x.Gap is not null).ToList();
        string Names(Func<QualityGap, bool> which) => string.Join(", ", gaps.Where(x => x.Backend != EncoderBackend.Software && which(x.Gap!)).Select(x => x.Backend.Display()));
        var text = new List<string>();
        if (Names(g => g.Better) is { Length: > 0 } beaten) text.Add(L.T("At the same file size its picture came out better than that of: {0}.", beaten));
        if (Names(g => !g.Sure) is { Length: > 0 } equal) text.Add(L.T("At the same file size no clear difference was seen from: {0}. Between equals, the faster one is used.", equal));
        if (Names(g => g.Worse) is { Length: > 0 } slower) text.Add(L.T("At the same file size the picture is better with {0}, but it is too slow or its time is not known.", slower));
        if (gaps.FirstOrDefault(x => x.Backend == EncoderBackend.Software) is { Gap: { Worse: true } gap } cpu)
            text.Add(gap.Size is > 1 and var more ? L.T("The processor would make files about {0} % smaller for the same quality, but a film would take about {1}: choose it as the encoder if you prefer.", Percent(1 - 1 / more), CheckVerdict.About(cpu.Fps))
                : L.T("The processor would make a better picture at the same file size, but a film would take about {0}: choose it as the encoder if you prefer.", CheckVerdict.About(cpu.Fps)));
        if (text.Count == 0) return null;
        text.Add(L.T("An estimate, from a short clip drawn by KnA."));
        return string.Join(" ", text);
    }

    /// <summary>To the nearest five: more would pretend a precision that a clip of four seconds does not have.</summary>
    internal static string Percent(double part) => (Math.Max(1, Math.Round(part * 20)) * 5).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Whose encoder steps a profile uses: its own, or "Balanced" where the test shows that its own are not worth it.</summary>
    internal static string Steps(string id, EncoderBackend backend, IReadOnlyList<ProfileSpeed> speeds)
    {
        if (Fps(speeds, backend, id) is not { } own || Fps(speeds, backend, Balanced) is not { } balanced) return id;
        return id switch
        {
            Fast when own < balanced * WorthIt => Balanced,
            Best when own < TooSlowFps && balanced > own * WorthIt => Balanced,
            _ => id,
        };
    }

    private static double? Fps(IReadOnlyList<ProfileSpeed> speeds, EncoderBackend b, string id) => speeds.LastOrDefault(s => s.Backend == b && s.Profile == id && s.Fps > 0)?.Fps;

    /// <summary>How fast an encoder is with the steps its picture was measured with: the longer timing where there is one.</summary>
    internal static double CarefulFps(ProfileQuality q, IReadOnlyList<ProfileSpeed> speeds) => Fps(speeds, q.Backend, Steps(Best, q.Backend, speeds)) ?? q.Fps;

    /// <summary>MKV, HEVC, every track kept: only the card, the quality level and the encoder's steps differ.</summary>
    public static JobSettings Settings(string id, EncoderBackend backend, bool tenBit, string? steps = null)
    {
        steps ??= id;
        var s = new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = backend, TenBit = tenBit, Quality = Quality(id),
            Resolution = 0, Subtitles = SubtitleMode.Softsub,
        };
        if (backend == EncoderBackend.Software)
            return s with { Encoder = new EncoderOverrides { Speed = steps switch { Fast => "faster", Balanced => "medium", _ => "slower" } } };
        // rigaya's encoders have these three sets of options already; FFmpeg's take their speed from the quality level.
        return RigayaEncoders.Wanted(s) && RigayaProfiles.For(backend, VideoCodec.HEVC).FirstOrDefault(p => p.Id == steps) is { } own
            ? s with { Encoder = RigayaProfiles.Apply(new EncoderOverrides(), own) } : s;
    }

    /// <summary>One line for a card. The sizes follow from the quality levels, which differ.</summary>
    private static PresetCard Card(string id, double? fps, string? note)
    {
        var line = id switch
        {
            Fast => L.T("The shortest wait, normal quality"),
            Balanced => L.T("A good middle way for almost everything"),
            _ => L.T("Slower, bigger files: for what you want to keep"),
        };
        return new PresetCard(Name(id).Split(" — ")[^1], line, fps is { } f ? L.T("2-hour film: about {0}", CheckVerdict.About(f)) : L.T("time not measured"), fps is not null, note);
    }

    private static string? Note(string id, bool detected, bool otherSteps) => !detected ? L.T("The graphics card has not been looked for yet.")
        : !otherSteps ? null
        : id == Fast ? L.T("Here the encoder's quicker setting saves almost no time, so the more careful one is used.")
        : L.T("Here the encoder's slowest setting would take more than twelve hours, so a quicker one is used.");

    private static string Describe(EncoderBackend b, bool ten, bool detected, double? fps, string? note)
    {
        var text = L.T("HEVC {0}, all tracks kept, made by: {1}.", ten ? "10 bit" : "8 bit", b.Display());
        if (detected) text += " " + (fps is { } f ? L.T("A two-hour film in Full HD: about {0}, estimated from this computer's test.", CheckVerdict.About(f))
            : L.T("Not timed on this computer yet: start the compatibility test to fit it better."));
        return note is null ? text : text + " " + note;
    }

    /// <summary>The profiles' times in the results of the compatibility test.</summary>
    public static List<ProfileSpeed> From(IEnumerable<CheckResult> results) => results
        .Where(r => r is { Profile: not null, Backend: not null, Fps: > 0, State: CheckState.Ok or CheckState.Warning })
        .Select(r => new ProfileSpeed(r.Backend!.Value, r.Profile!, r.Fps!.Value)).ToList();

    /// <summary>How each encoder's picture came out, from the same results.</summary>
    public static List<ProfileQuality> QualityFrom(IEnumerable<CheckResult> results) => results.Select(r => r.Quality).OfType<ProfileQuality>().ToList();

    /// <summary>A new test replaces what it measured of each encoder; the measures of another machine are dropped.</summary>
    public static MachineSpeeds? Merge(MachineSpeeds? old, List<ProfileSpeed> measured, string parts, List<ProfileQuality>? quality = null)
    {
        if (measured.Count == 0) return old;
        var kept = old?.Parts == parts ? old.Speeds.Where(s => measured.All(m => m.Backend != s.Backend)) : [];
        quality ??= [];
        var keptQuality = old?.Parts == parts ? old.Quality.Where(q => quality.All(m => m.Backend != q.Backend)) : [];
        return new MachineSpeeds(parts, [.. kept, .. measured]) { Quality = [.. keptQuality, .. quality] };
    }
}
