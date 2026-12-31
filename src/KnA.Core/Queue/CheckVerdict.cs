using KnA.Core.Encoding;
using KnA.Core.Localization;

namespace KnA.Core.Queue;

/// <summary>What a check proves, to group the results for a person. Technical ones are only for the developers.</summary>
public enum CheckTopic { Technical, Programs, Hardware, Convert, Speed, Hdr, Filters, Flows, Sources, Health }

public enum CheckAnswer { Yes, Partly, No }

/// <summary>One line of the answer: what was tried, how it went, in plain words.</summary>
public sealed record CheckPoint(CheckState State, string Title, string Text)
{
    public CheckTopic Topic { get; init; }
}

/// <summary>
/// How fast a device converts, for the bars of the answer; the times are a two-hour film's. <see cref="Uhd"/> begins with "≈"
/// when 4K was not measured but worked out from Full HD, and is "–" when a 4K film did not go through.
/// </summary>
public sealed record CheckSpeed(string Name, double Fps, string FullHd, string Uhd);

/// <summary>
/// The hardware check's results said to somebody who does not know KnA: does it suit this device, what works, what does
/// not, how long a film takes. Built only from what was really tried.
/// </summary>
public sealed record CheckVerdict(CheckAnswer Answer, string Title, IReadOnlyList<CheckPoint> Points)
{
    public IReadOnlyList<CheckSpeed> Speeds { get; init; } = [];

    /// <summary>A two-hour film at 24 frames per second.</summary>
    private const double FilmFrames = 2 * 3600 * 24;
    /// <summary>Under half of real time (a two-hour film in more than four hours) a device is called slow.</summary>
    private const double SlowFps = 12;

    public static CheckVerdict From(IReadOnlyList<CheckResult> results)
    {
        var points = new List<CheckPoint>();
        List<CheckResult> Of(CheckTopic t) => results.Where(r => r.Topic == t).ToList();
        static bool Works(CheckResult r) => r.State is CheckState.Ok or CheckState.Warning;

        var convert = Of(CheckTopic.Convert).Where(r => r.Codec is not null).ToList();
        var codecs = convert.Where(Works).Select(r => r.Codec!.Value).Distinct().Order().ToList();
        var broken = convert.Where(r => r.State == CheckState.Failed).ToList();
        bool converts = codecs.Count > 0;
        points.Add(new CheckPoint(!converts ? CheckState.Failed : broken.Count > 0 ? CheckState.Warning : CheckState.Ok, L.T("Converting videos"),
            (converts ? L.T("{0}: converted here, then opened again and checked from start to end.", Names(codecs)) : L.T("No test video could be converted."))
            + (converts && broken.Count > 0 ? " " + L.T("Did not work: {0}.", string.Join(", ", broken.Select(r => $"{r.Codec!.Value.Display()} ({Named(r)})").Distinct())) : "")) { Topic = CheckTopic.Convert });

        var gpus = convert.Where(r => Works(r) && r.Backend is not (null or EncoderBackend.Software)).ToList();
        if (gpus.Count > 0)
            points.Add(new CheckPoint(CheckState.Ok, L.T("Graphics card"), L.T("KnA uses it for the heavy work: {0}.",
                string.Join("; ", gpus.GroupBy(r => r.Backend).Select(g => $"{Named(g.First())} ({Names(g.Select(r => r.Codec!.Value).Distinct())})")))) { Topic = CheckTopic.Hardware });
        else if (Of(CheckTopic.Hardware).Any(r => r.State == CheckState.Warning))
            points.Add(new CheckPoint(CheckState.Warning, L.T("Graphics card"), L.T("There is one, but its video encoder does not answer: updating its driver is the first thing to try. Meanwhile the processor does the work.")) { Topic = CheckTopic.Hardware });
        else if (converts)
            points.Add(new CheckPoint(CheckState.Skipped, L.T("Graphics card"), L.T("None that can encode video was found: the processor does the work. It only takes longer.")) { Topic = CheckTopic.Hardware });

        // 4K as it was measured; not tried (a slow processor): four times the pixels, said to be an estimate; tried and failed: no time.
        string Uhd(CheckResult r) => Of(CheckTopic.Speed).LastOrDefault(x => x.Uhd && x.Backend == r.Backend) switch
        {
            { Fps: > 0 and var fps } => About(fps),
            { State: CheckState.Failed } => "–",
            _ => "≈ " + About(r.Fps!.Value / 4),
        };
        var speeds = Of(CheckTopic.Speed).Where(r => r.Fps > 0 && !r.Uhd).OrderByDescending(r => r.Fps).ToList();
        double best = speeds.Count > 0 ? speeds[0].Fps!.Value : 0;
        if (speeds.Count > 0)
            points.Add(new CheckPoint(best < SlowFps ? CheckState.Warning : CheckState.Ok, L.T("How long a film takes"),
                string.Join(" ", speeds.Select(r => Uhd(r) is var uhd && uhd == "–" ? L.T("{0}: a two-hour film in about {1} in Full HD; a 4K one did not work.", Named(r), About(r.Fps!.Value))
                    : L.T("{0}: a two-hour film in about {1} in Full HD, about {2} in 4K.", Named(r), About(r.Fps!.Value), uhd.Replace("≈ ", ""))))
                + " " + L.T("An estimate from a short test video; a real film can take more or less.")) { Topic = CheckTopic.Speed });

        void Group(CheckTopic topic, string title, string ok)
        {
            var all = Of(topic).Where(r => r.State != CheckState.Skipped).ToList();
            if (all.Count == 0) return;
            var bad = all.Where(r => r.State == CheckState.Failed).ToList();
            points.Add(bad.Count == 0 ? new CheckPoint(CheckState.Ok, title, ok) { Topic = topic }
                : new CheckPoint(CheckState.Failed, title, L.T("Tests that did not work: {0} of {1} ({2}).", bad.Count, all.Count, Few(bad.Select(r => r.Name).Distinct().ToList()))) { Topic = topic });
        }
        Group(CheckTopic.Sources, L.T("Videos of every kind"),
            L.T("A DVD, an old Blu-ray, a phone's video, a screen recording, videos from the web, from a camera and an anime: each came out with the same picture, the right way up, in its shape and in time."));
        Group(CheckTopic.Hdr, L.T("HDR, HDR10+ and Dolby Vision"), L.T("Kept in the converted video, frame by frame."));
        Group(CheckTopic.Filters, L.T("Filters and subtitles"), L.T("Resizing, noise removal, trimming, burned subtitles, deinterlacing and the quality measure work."));
        Group(CheckTopic.Flows, L.T("Whole jobs, from start to finish"),
            L.T("A small film with two languages, subtitles, a font and chapters: made ready to send and for the TV, copied, split into its tracks, subtitles burned in, an encode stopped and started again, one taken by itself from a watched folder; and an album in one file split into its songs. Every result was opened and compared with the original."));
        var programs = Of(CheckTopic.Programs).Where(r => r.State == CheckState.Failed).Select(r => r.Name).ToList();
        points.Add(new CheckPoint(programs.Count == 0 ? CheckState.Ok : CheckState.Failed, L.T("Programs KnA uses"),
            programs.Count == 0 ? L.T("All there, and they start.") : L.T("Missing, or not starting: {0}.", string.Join(", ", programs))) { Topic = CheckTopic.Programs });

        // Never "it does not work": the tests above say that. This is what to look after.
        var health = Of(CheckTopic.Health).Where(r => r.State != CheckState.Skipped).ToList();
        var look = health.Where(r => r.State != CheckState.Ok).Select(r => r.Name).ToList();
        if (health.Count > 0)
            points.Add(new CheckPoint(look.Count == 0 ? CheckState.Ok : CheckState.Warning, L.T("Health of the computer"),
                look.Count == 0 ? L.T("Nothing found that slows conversions down or puts them at risk, in what could be read.") : L.T("To look at: {0}. What to do is below.", string.Join(", ", look))) { Topic = CheckTopic.Health });

        bool problems = results.Any(r => r.State == CheckState.Failed && r.Topic != CheckTopic.Technical);
        bool slow = speeds.Count > 0 && best < SlowFps;
        var (answer, text) = !converts ? (CheckAnswer.No, L.T("KnA does not work on this device as it is"))
            : problems ? (CheckAnswer.Partly, L.T("KnA works on this device, but not everything does"))
            : slow ? (CheckAnswer.Partly, L.T("KnA works on this device, but converting a film takes a long time"))
            : (CheckAnswer.Yes, L.T("KnA suits this device"));
        return new CheckVerdict(answer, text, points) { Speeds = speeds.Select(r => new CheckSpeed(Named(r), r.Fps!.Value, About(r.Fps.Value), Uhd(r))).ToList() };
    }

    /// <summary>The first names, a list of destinations by its first one: all of them are under "What did not work, and why".</summary>
    private static string Few(List<string> names) => string.Join(", ", names.Take(3).Select(n => n.Split(", ") is { Length: > 2 } many ? many[0] + "…" : n)) + (names.Count > 3 ? $" (+{names.Count - 3})" : "");

    private static string Names(IEnumerable<VideoCodec> codecs) => string.Join(", ", codecs.Select(c => c.Display()));

    private static string Maker(EncoderBackend? b) => b is null or EncoderBackend.Software ? L.T("Processor") : b.Value.Display();

    /// <summary>By the name on the box, when the system tells it.</summary>
    private static string Named(CheckResult r) => r.Device ?? Maker(r.Backend);

    /// <summary>"12 min", "3 h 20 min": rounded, it is an estimate.</summary>
    internal static string About(double fps)
    {
        double minutes = FilmFrames / fps / 60;
        if (minutes < 60) return $"{Math.Max(1, Math.Round(minutes)):0} min";
        int rounded = (int)(Math.Round(minutes / 10) * 10);
        return rounded % 60 == 0 ? $"{rounded / 60} h" : $"{rounded / 60} h {rounded % 60} min";
    }

    /// <summary>As text, for the report and the command line.</summary>
    public string Describe() => Title + "\n" + string.Join("\n", Points.Select(p =>
        $"  {p.State switch { CheckState.Ok => "✓", CheckState.Failed => "✕", CheckState.Warning => "!", _ => "–" }} {p.Title}: {p.Text}")) + "\n";
}
