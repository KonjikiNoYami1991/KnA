using System.Globalization;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Queue;

namespace KnA.Core.Arr;

public static class ArrRules
{
    /// <summary>The tag that always means "never touch this one" in the proposed rules.</summary>
    public const string SkipTag = "kna-skip";
    public const string AnimeTarget = "kna:anime";

    /// <summary>The first turned-on rule that matches, and why; null when none does (nothing is done then).</summary>
    public static (ArrRule Rule, string Why)? Decide(IEnumerable<ArrRule> rules, ArrItem item)
    {
        foreach (var r in rules)
            if (r.Enabled && Matches(r, item, out var why)) return (r, why);
        return null;
    }

    /// <summary>Whether every condition of the rule holds; <paramref name="why"/>: what matched, or the first that did not.</summary>
    public static bool Matches(ArrRule r, ArrItem i, out string why)
    {
        var parts = new List<string>();
        string? no = null;
        // one condition: skipped when not asked, else what it found is kept as the reason
        void Check(bool asked, bool ok, string? found) { if (!asked || no is not null) return; if (ok) { if (found is { Length: > 0 }) parts.Add(found); } else no = found is { Length: > 0 } ? found : "?"; }
        static bool In(IReadOnlyList<string> wanted, IEnumerable<string?> have) => have.Any(h => h is not null && wanted.Any(w => h.Equals(w.Trim(), StringComparison.OrdinalIgnoreCase)));
        static bool Has(IReadOnlyList<string> wanted, IEnumerable<string?> have) => have.Any(h => h is not null && wanted.Any(w => w.Trim().Length > 0 && h.Contains(w.Trim(), StringComparison.OrdinalIgnoreCase)));
        static string Num(double v) => v.ToString("0.#", CultureInfo.CurrentCulture);

        Check(r.CueImage, i.CueImage, i.CueImage ? L.T("image + CUE") : L.T("already in tracks"));
        // a release still to be split is only for the rules about it: any other would run before Lidarr has it
        if (i.CueImage && !r.CueImage && r.Action == ArrAction.Convert) no ??= L.T("image + CUE");
        Check(r.When != ArrWhen.Any, r.When == ArrWhen.Upgrade == i.Upgrade, i.Upgrade ? L.T("upgrade") : L.T("new"));
        Check(r.Tags.Count > 0, In(r.Tags, i.Tags), i.Tags.Count > 0 ? L.T("tag {0}", string.Join(", ", i.Tags)) : L.T("no tag"));
        Check(r.Genres.Count > 0, In(r.Genres, i.Genres), string.Join(", ", i.Genres));
        Check(r.MinYear > 0, i.Year >= r.MinYear, i.Year > 0 ? i.Year.ToString(CultureInfo.InvariantCulture) : null);
        Check(r.MaxYear > 0, i.Year > 0 && i.Year <= r.MaxYear, i.Year > 0 ? i.Year.ToString(CultureInfo.InvariantCulture) : null);
        Check(r.OriginalLanguages.Count > 0, In(r.OriginalLanguages, [i.OriginalLanguage]), i.OriginalLanguage);
        Check(r.SeriesTypes.Count > 0, In(r.SeriesTypes, [i.SeriesType]), i.SeriesType);
        Check(r.AlbumTypes.Count > 0, In(r.AlbumTypes, [i.AlbumType]), i.AlbumType);
        Check(r.Qualities.Count > 0, Has(r.Qualities, [i.Quality]), i.Quality);
        Check(r.ReleaseGroups.Count > 0, In(r.ReleaseGroups, [i.ReleaseGroup]), i.ReleaseGroup);
        Check(r.CustomFormats.Count > 0, In(r.CustomFormats, i.CustomFormats), string.Join(", ", i.CustomFormats));
        Check(r.MinFormatScore is not null, i.FormatScore >= r.MinFormatScore, i.FormatScore.ToString(CultureInfo.InvariantCulture));
        var gb = i.Size / 1e9;
        Check(r.MinGb > 0, gb >= r.MinGb, Num(gb) + " GB");
        Check(r.MaxGb > 0, gb <= r.MaxGb, Num(gb) + " GB");
        Check(r.VideoCodecs.Count > 0, In([.. r.VideoCodecs.Select(ArrNames.VideoCodec).OfType<string>()], [i.VideoCodec]), i.VideoCodec);
        Check(r.MinHeight > 0, i.HeightClass >= r.MinHeight, i.HeightClass + "p");
        Check(r.MaxHeight > 0, i.HeightClass > 0 && i.HeightClass <= r.MaxHeight, i.HeightClass + "p");
        Check(r.Range != ArrRange.Any, r.Range switch
        {
            ArrRange.Sdr => !i.Hdr && !i.DolbyVision, ArrRange.Hdr => i.Hdr && !i.DolbyVision, ArrRange.DolbyVision => i.DolbyVision, _ => i.Hdr || i.DolbyVision,
        }, i.DolbyVision ? "Dolby Vision" : i.Hdr ? "HDR" : "SDR");
        Check(r.MinMbps > 0, i.Mbps >= r.MinMbps, Num(i.Mbps) + " Mb/s");
        Check(r.AudioCodecs.Count > 0, Has(r.AudioCodecs, [i.AudioCodec]), i.AudioCodec);
        Check(r.MinChannels > 0, i.Channels >= r.MinChannels, Num(i.Channels) + " ch");
        Check(r.AudioLanguages.Count > 0, i.AudioLanguages.Any(a => r.AudioLanguages.Any(w => LanguageNames.Same(a, w.Trim()))), string.Join("/", i.AudioLanguages));
        Check(r.SubtitleLanguages.Count > 0, i.SubtitleLanguages.Any(a => r.SubtitleLanguages.Any(w => LanguageNames.Same(a, w.Trim()))), string.Join("/", i.SubtitleLanguages));
        why = no ?? (parts.Count > 0 ? string.Join(" · ", parts) : L.T("everything"));
        return no is null;
    }

    /// <summary>The *arr's data corrected with KnA's own analysis of the file (the *arr's is missing or rough at times).</summary>
    public static ArrItem WithMedia(ArrItem item, MediaInfo m)
    {
        if (m.PrimaryVideo is not { } v) return item;
        var a = m.Audio.FirstOrDefault(x => x.IsDefault) ?? m.Audio.FirstOrDefault();
        return item with
        {
            VideoCodec = ArrNames.VideoCodec(v.CodecName) ?? item.VideoCodec, Width = v.Width, Height = v.Height,
            Hdr = v.Hdr.IsHdr, DolbyVision = v.Hdr.IsDolbyVision, Minutes = m.Duration.TotalMinutes,
            AudioCodec = item.AudioCodec ?? a?.CodecName, Channels = m.Audio.Count > 0 ? m.Audio.Max(x => x.Channels) : item.Channels,
            AudioLanguages = [.. m.Audio.Select(x => x.Language).OfType<string>().Distinct()],
            SubtitleLanguages = [.. m.Subtitles.Select(x => x.Language).OfType<string>().Distinct()],
        };
    }

    /// <summary>
    /// The rules KnA proposes for an instance (the cautious set, chosen by the user on 2026-12-24), all turned off, each with what
    /// it is about in the library now.
    /// </summary>
    public static IReadOnlyList<(ArrRule Rule, string About)> Propose(ArrKind kind, IReadOnlyList<ArrItem> library)
    {
        var rules = new List<ArrRule> { new() { Name = L.T("Tag “{0}”: never touched", SkipTag), Tags = [SkipTag], Action = ArrAction.Leave } };
        if (kind == ArrKind.Lidarr)
        {
            rules.Add(new() { Name = L.T("Image + CUE: split into tracks, audio copied"), CueImage = true, Target = "copy" });
            return [.. rules.Select(r => (r, r.CueImage ? L.T("releases Lidarr cannot import by itself") : About(r, library)))];
        }
        rules.Add(new() { Name = L.T("HDR and Dolby Vision: left as they are"), Range = ArrRange.HdrOrDolbyVision, Action = ArrAction.Leave });
        if (kind == ArrKind.Sonarr)
            rules.Add(new() { Name = L.T("Anime series: the anime preset"), SeriesTypes = ["anime"], VideoCodecs = ["h264"], Target = AnimeTarget });
        rules.Add(kind == ArrKind.Radarr
            ? new() { Name = L.T("H.264 over {0} GB: HEVC 10-bit", 8), VideoCodecs = ["h264"], MinGb = 8, Target = "quick:archive" }
            : new() { Name = L.T("H.264 over {0} GB: HEVC 10-bit", 3), VideoCodecs = ["h264"], MinGb = 3, Target = "quick:archive" });
        return [.. rules.Select(r => (r, About(r, library)))];
    }

    private static string About(ArrRule rule, IReadOnlyList<ArrItem> library)
    {
        var hit = library.Where(i => Matches(rule, i, out _)).ToList();
        return hit.Count == 0 ? L.T("nothing in the library now")
            : L.T("{0} in the library now ({1})", hit.Count, SizeEstimate.Format(hit.Sum(i => i.Size)));
    }

    /// <summary>What is wrong with a rule (null: nothing).</summary>
    public static string? Problem(ArrRule r, ArrKind kind, Func<string?, bool> knownTarget)
    {
        if (r.Action == ArrAction.Leave) return null;
        if (!knownTarget(r.Target)) return L.T("The preset or destination of this rule is no longer in KnA: choose another one.");
        if (r.Files == ArrFiles.Elsewhere && string.IsNullOrWhiteSpace(r.OutputFolder)) return L.T("Choose the folder for the converted files.");
        if (kind == ArrKind.Lidarr && r.CueImage && r.Files != ArrFiles.Replace) return L.T("Tracks split from an image are given to Lidarr: choose “In place of the original”.");
        if (r.MinGb > 0 && r.MaxGb > 0 && r.MinGb > r.MaxGb || r.MinYear > 0 && r.MaxYear > 0 && r.MinYear > r.MaxYear || r.MinHeight > 0 && r.MaxHeight > 0 && r.MinHeight > r.MaxHeight)
            return L.T("A minimum of this rule is above its maximum.");
        return null;
    }
}
