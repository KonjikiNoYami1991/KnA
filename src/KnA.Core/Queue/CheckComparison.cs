using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

/// <summary>What a card or the processor does. "No": it is not made for it; "Failed": it should, and the test went wrong.</summary>
public enum CheckCan { Yes, No, Failed, NotTried }

public sealed record CheckCell(CheckCan Can, string Text);

/// <summary>A card by its own name, or the processor; <see cref="Encoder"/> is what KnA drives it with, empty when the name already says it.</summary>
public sealed record CheckComponent(string Name, string Encoder);

public sealed record CheckComparisonRow(string Title, IReadOnlyList<CheckCell> Cells);

/// <summary>
/// The parts of this computer that encode, side by side: what works with one and not with the other. Built only from what
/// was tried here; what was not is said to be so, never guessed.
/// </summary>
public sealed record CheckComparison(IReadOnlyList<CheckComponent> Components, IReadOnlyList<CheckComparisonRow> Rows, IReadOnlyList<string> Notes)
{
    /// <summary>Null until a card or the processor has been tried.</summary>
    public static CheckComparison? From(IReadOnlyList<CheckResult> results)
    {
        // The processor last: the cards are what a person compares.
        var backends = results.Where(r => r.Backend is not null && r.Topic is CheckTopic.Convert or CheckTopic.Hardware && r.Backend is not null)
            .Select(r => r.Backend!.Value).Distinct().OrderBy(b => b == EncoderBackend.Software).ToList();
        if (backends.Count == 0) return null;
        var components = backends.Select(b =>
        {
            var name = results.FirstOrDefault(r => r.Backend == b && r.Device is not null)?.Device ?? b.Display();
            var encoder = b == EncoderBackend.Software ? L.T("Processor") : b.Display();
            // "Apple M1 (VideoToolbox)", "Apple M1 (processor)": nothing to add
            return new CheckComponent(name, name.Contains(encoder.Split(' ')[^1], StringComparison.OrdinalIgnoreCase) ? "" : encoder);
        }).ToList();
        CheckComparisonRow Row(string title, Func<EncoderBackend, CheckCell> cell) => new(title, backends.Select(cell).ToList());

        List<CheckResult> Of(EncoderBackend b, CheckTopic topic) => results.Where(r => r.Backend == b && r.Topic == topic).ToList();
        // The card is there, none of its encoders answers.
        bool Silent(EncoderBackend b) => Of(b, CheckTopic.Convert).Count == 0 && Of(b, CheckTopic.Hardware).Count > 0;

        CheckCell Codec(EncoderBackend b, VideoCodec codec) =>
            Silent(b) ? Failed(L.T("does not answer")) : Judge(Of(b, CheckTopic.Convert).Where(r => r.Codec == codec), Cell(CheckCan.No));
        CheckCell Deep(EncoderBackend b)
        {
            if (Codec(b, VideoCodec.HEVC) is { Can: not CheckCan.Yes } none) return none;
            var ten = Of(b, CheckTopic.Convert).Where(r => r.Codec == VideoCodec.HEVC && r.Bits == 10).ToList();
            if (ten.Count > 0) return Judge(ten, Cell(CheckCan.No));
            return results.LastOrDefault(r => r.Backend == b && r.Codec == VideoCodec.HEVC && r.Bits == 10 && r.Topic == CheckTopic.Technical)?.State switch
            {
                CheckState.Ok => Cell(CheckCan.Yes),
                CheckState.Failed => Cell(CheckCan.Failed),
                _ => Cell(CheckCan.No),
            };
        }
        CheckCell Hdr(EncoderBackend b)
        {
            if (Silent(b)) return Failed(L.T("does not answer"));
            var tried = Of(b, CheckTopic.Hdr);
            // HDR needs 10 bit: a card without it was not tried, and cannot.
            return tried.Count > 0 ? Judge(tried, Cell(CheckCan.NotTried)) : Deep(b).Can == CheckCan.No ? new CheckCell(CheckCan.No, L.T("no: it needs 10 bit")) : Cell(CheckCan.NotTried);
        }
        CheckCell Speed(EncoderBackend b, bool uhd)
        {
            if (Silent(b)) return Failed(L.T("does not answer"));
            var speeds = Of(b, CheckTopic.Speed);
            var r = speeds.LastOrDefault(x => x.Uhd == uhd);
            if (r is { Fps: > 0 and var fps }) return new CheckCell(CheckCan.Yes, CheckVerdict.About(fps));
            if (r is { State: CheckState.Failed }) return Cell(CheckCan.Failed);
            return uhd && speeds.LastOrDefault(x => !x.Uhd && x.Fps > 0) is { } hd ? new CheckCell(CheckCan.NotTried, "≈ " + CheckVerdict.About(hd.Fps!.Value / 4)) : Cell(CheckCan.NotTried);
        }

        CheckComparisonRow[] can =
        [
            Row(VideoCodec.H264.Display(), b => Codec(b, VideoCodec.H264)),
            Row(VideoCodec.HEVC.Display(), b => Codec(b, VideoCodec.HEVC)),
            Row(VideoCodec.HEVC.Display() + " · 10 bit", Deep),
            Row(VideoCodec.AV1.Display(), b => Codec(b, VideoCodec.AV1)),
            Row(L.T("HDR, HDR10+ and Dolby Vision"), Hdr),
            Row(L.T("Filters and subtitles"), b => Silent(b) ? Failed(L.T("does not answer")) : Judge(Of(b, CheckTopic.Filters), Cell(CheckCan.NotTried))),
        ];
        return new CheckComparison(components,
            [.. can, Row(L.T("A two-hour film in Full HD, usual settings"), b => Speed(b, false)), Row(L.T("A two-hour film in 4K, usual settings"), b => Speed(b, true)),
                .. Pictures(results) is { } picture ? new[] { Row(L.T("With the settings of “Best quality”, at the same file size (estimate)"), picture) } : []],
            [.. can.Select(r => Difference(r, components)).OfType<string>()]);
    }

    /// <summary>
    /// Each encoder's picture against the one that came out best, as file size: what a person can weigh against the time. Null
    /// with fewer than two measured. The pictures were made with each encoder's most careful steps, so the time a film takes with
    /// those is said in the same cell: beside the rows above, "36 min" and "the best here" would read as one promise.
    /// </summary>
    private static Func<EncoderBackend, CheckCell>? Pictures(IReadOnlyList<CheckResult> results)
    {
        var all = MachineProfiles.QualityFrom(results);
        if (all.Count < 2) return null;
        var speeds = MachineProfiles.From(results);
        CheckCell Said(ProfileQuality q, string picture) => new(CheckCan.Yes, MachineProfiles.CarefulFps(q, speeds) is > 0 and var fps
            ? L.T("{0}; a two-hour film in about {1}", picture, CheckVerdict.About(fps)) : picture);
        var best = all.MaxBy(q => all.Where(o => o != q).Sum(o => EncoderQuality.Compare(q, o)?.Points ?? 0))!;
        bool alone = all.Where(o => o != best).All(o => EncoderQuality.Compare(best, o) is { Better: true });
        return b =>
        {
            if (all.LastOrDefault(q => q.Backend == b) is not { } own) return Cell(CheckCan.NotTried);
            if (own == best) return Said(own, alone ? L.T("the best here") : L.T("among the best here"));
            if (EncoderQuality.Compare(best, own) is not { } gap) return Cell(CheckCan.NotTried);
            return Said(own, !gap.Better ? L.T("among the best here")
                : gap.Size is { } size ? L.T("about {0} % bigger files for the same quality", MachineProfiles.Percent(1 / size - 1)) : L.T("a little worse"));
        };
    }

    /// <summary>One failure is enough to say so; all skipped is what the card is not made for.</summary>
    private static CheckCell Judge(IEnumerable<CheckResult> tests, CheckCell skipped)
    {
        var states = tests.Select(r => r.State).ToHashSet();
        return Cell(states.Count == 0 ? CheckCan.NotTried : states.Contains(CheckState.Failed) ? CheckCan.Failed
            : states.Contains(CheckState.Ok) || states.Contains(CheckState.Warning) ? CheckCan.Yes : skipped.Can);
    }

    private static CheckCell Failed(string text) => new(CheckCan.Failed, text);

    private static CheckCell Cell(CheckCan can) => new(can, can switch
    {
        CheckCan.Yes => L.T("yes"), CheckCan.No => L.T("no"), CheckCan.Failed => L.T("test failed"), _ => L.T("not tried"),
    });

    /// <summary>"AV1: yes with Card A; no with Card B"; null when all do the same, or were not all tried.</summary>
    private static string? Difference(CheckComparisonRow row, IReadOnlyList<CheckComponent> components)
    {
        string With(CheckCan can) => string.Join(", ", components.Where((_, i) => row.Cells[i].Can == can).Select(c => c.Name));
        if (With(CheckCan.Yes) is not { Length: > 0 } yes) return null;
        var others = new[] { (Can: CheckCan.No, Text: "no with {0}"), (Can: CheckCan.Failed, Text: "test failed with {0}") }
            .Where(x => With(x.Can).Length > 0).Select(x => L.T(x.Text, With(x.Can))).ToList();
        return others.Count == 0 ? null : $"{row.Title}: {L.T("yes with {0}", yes)}; {string.Join("; ", others)}.";
    }

    /// <summary>As text, for the report.</summary>
    public string Describe() => L.T("Component by component") + "\n" + string.Concat(Components.Select((c, i) =>
        $"  {c.Name}{(c.Encoder.Length > 0 ? $" ({c.Encoder})" : "")}\n" + string.Concat(Rows.Select(r => $"      {Mark(r.Cells[i].Can)} {r.Title}: {r.Cells[i].Text}\n")))) + string.Concat(Notes.Select(n => $"  → {n}\n"));

    public static string Mark(CheckCan can) => can switch { CheckCan.Yes => "✓", CheckCan.No => "✕", CheckCan.Failed => "!", _ => "?" };
}
