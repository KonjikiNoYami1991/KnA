using System.Text.RegularExpressions;
using KnA.Core.Localization;

namespace KnA.Core.Queue;

/// <summary>What the test looks at, shown before it starts and filled in while it runs. <see cref="State"/> null: not tried yet.</summary>
public sealed record CheckTile(CheckTopic Topic, string Title, string What, CheckState? State, int Passed, int Tried)
{
    public static IReadOnlyList<CheckTile> From(IReadOnlyList<CheckResult> results)
    {
        CheckTile Tile(CheckTopic topic, string title, string what)
        {
            var tried = results.Where(r => r.Topic == topic && r.State != CheckState.Skipped).ToList();
            CheckState? state = tried.Count > 0 ? CheckGroup.Worst(tried) : results.Any(r => r.Topic == topic) ? CheckState.Skipped : null;
            return new CheckTile(topic, title, what, state, tried.Count(r => r.State != CheckState.Failed), tried.Count);
        }
        return
        [
            Tile(CheckTopic.Programs, L.T("Programs KnA uses"), L.T("They are all there and start")),
            Tile(CheckTopic.Health, L.T("Health of the computer"), L.T("Memory, disks, heat, drivers")),
            Tile(CheckTopic.Hardware, L.T("Graphics card"), L.T("What it can encode")),
            Tile(CheckTopic.Convert, L.T("Converting videos"), "H.264, HEVC, AV1"),
            Tile(CheckTopic.Sources, L.T("Videos of every kind"), L.T("DVD, Blu-ray, phone, web, camera")),
            Tile(CheckTopic.Filters, L.T("Filters and subtitles"), L.T("Resizing, cleaning, burned subtitles, quality")),
            Tile(CheckTopic.Hdr, L.T("HDR, HDR10+ and Dolby Vision"), L.T("Kept frame by frame")),
            Tile(CheckTopic.Speed, L.T("How long a film takes"), L.T("Full HD and 4K, graphics card and processor")),
            Tile(CheckTopic.Flows, L.T("Whole jobs, from start to finish"), L.T("A small film and an album, as you would use KnA")),
        ];
    }
}

/// <summary>The tests of one area ("NVIDIA NVENC", "Whole jobs"…) counted together, in the order they were made.</summary>
public sealed record CheckGroup(string Area, CheckState State, int Passed, int Warnings, int Failed, int Skipped, double Seconds)
{
    public static IReadOnlyList<CheckGroup> From(IReadOnlyList<CheckResult> results) => results.GroupBy(r => r.Area).Select(g => new CheckGroup(g.Key, Worst(g),
        g.Count(r => r.State == CheckState.Ok), g.Count(r => r.State == CheckState.Warning), g.Count(r => r.State == CheckState.Failed),
        g.Count(r => r.State == CheckState.Skipped), g.Sum(r => r.Seconds))).ToList();

    internal static CheckState Worst(IEnumerable<CheckResult> results)
    {
        var states = results.Select(r => r.State).ToHashSet();
        return states.Contains(CheckState.Failed) ? CheckState.Failed : states.Contains(CheckState.Warning) ? CheckState.Warning
            : states.Contains(CheckState.Ok) ? CheckState.Ok : CheckState.Skipped;
    }
}

/// <summary>
/// Tests that went wrong in the same way, told once: ten failures are often two or three causes. The known ones are said in
/// plain words; the others keep the program's own message, and are put together only when that message is the same.
/// </summary>
public sealed partial record CheckCause(CheckState State, string Title, string? Advice, string Detail, IReadOnlyList<string> Tests)
{
    public static IReadOnlyList<CheckCause> From(IReadOnlyList<CheckResult> results) => results
        .Where(r => r.State is CheckState.Failed or CheckState.Warning)
        .Select(r => (Result: r, Known: r.Advice is null ? Known(r.Detail) : null))
        .GroupBy(x => (x.Result.State, Key: x.Known?.Title ?? (x.Result.Topic == CheckTopic.Health ? "" : Signature(x.Result.Detail)) switch { "" => x.Result.Area + x.Result.Name, var s => s }))
        .Select(g =>
        {
            var first = g.First();
            var tests = g.Select(x => $"{x.Result.Area}: {x.Result.Name}").Distinct().ToList();
            return new CheckCause(g.Key.State, first.Known?.Title ?? (tests.Count == 1 ? tests[0] : L.T("{0} tests with the same message", tests.Count)),
                first.Known?.Advice ?? first.Result.Advice, first.Result.Detail, tests);
        })
        .OrderByDescending(c => c.State == CheckState.Failed).ThenByDescending(c => c.Tests.Count).ToList();

    /// <summary>What a program's message means, for a person; null when it is not one of the known ones.</summary>
    internal static (string Title, string Advice)? Known(string detail)
    {
        bool Has(string text) => detail.Contains(text, StringComparison.OrdinalIgnoreCase);
        // FFmpeg's muxers and null output, the encoders' own muxers included.
        if (Has("non monotonically increasing dts"))
            return (L.T("The frames' times in the file are out of order"), L.T("Some players could stutter or stop. There is nothing to set on this computer: send the report to KnA's developers."));
        if (Has(L.T("over the limit of {0} MB", "").Split("  ")[0]))
            return (L.T("The file came out larger than the size asked for"), L.T("A site or an app with that limit could refuse it."));
        if (Has(L.T("not in this package")))
            return (L.T("A program is missing from this package"), L.T("Download KnA again and extract the whole package; an antivirus may also have removed the file."));
        // FFmpeg, libavcodec/nvenc.c.
        if (Has("minimum required Nvidia driver"))
            return (L.T("The graphics card's driver is too old"), L.T("Update it from the maker's site, then test again."));
        if (Has("no space left on device") || Has("not enough space on the disk"))
            return (L.T("The disk is full"), L.T("Free some space, then test again."));
        if (Has("the operation has timed out"))
            return (L.T("An encoder or its driver stopped answering"), L.T("Update the graphics card's driver, restart the computer and test again."));
        return null;
    }

    /// <summary>The message without what changes each time: addresses, sizes, frame numbers.</summary>
    internal static string Signature(string detail) => Changing().Replace(detail, "#").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\b(0x)?[0-9a-f]{8,}\b|\d+([.,]\d+)*", RegexOptions.IgnoreCase)] private static partial Regex Changing();

    /// <summary>As text, for the report.</summary>
    public static string Describe(IReadOnlyList<CheckCause> causes) => causes.Count == 0 ? "" : L.T("What did not work, and why") + "\n" + string.Concat(causes.Select(c =>
        $"  {(c.State == CheckState.Failed ? "✕" : "!")} {c.Title} ({c.Tests.Count})\n" + (c.Advice is null ? "" : $"      {c.Advice}\n") + (c.Tests.Count == 1 && c.Tests[0] == c.Title ? "" : string.Concat(c.Tests.Select(t => $"      {t}\n")))
        + (c.Detail.Length > 0 ? $"      → {c.Detail}\n" : "")));
}
