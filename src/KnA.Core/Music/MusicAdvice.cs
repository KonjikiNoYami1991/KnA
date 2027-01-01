using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.Core.Music;

/// <summary>What a track's source is, as far as the quality of a conversion goes. <paramref name="Kbps"/>: of a lossy source (0 = unknown).</summary>
public sealed record MusicOrigin(string Codec, bool Lossless, int Kbps, int Channels)
{
    /// <summary>
    /// What a Subsonic server says of a song before it is downloaded; null when its suffix does not tell (an .m4a is AAC or ALAC,
    /// a .wma may be lossless): a low bitrate settles it, otherwise it is said once the file is here.
    /// </summary>
    public static MusicOrigin? Of(SubsonicSong s)
    {
        var suffix = (s.Suffix ?? "").ToLowerInvariant();
        bool? lossless = suffix switch
        {
            "flac" or "wav" or "aif" or "aiff" or "ape" or "tak" or "tta" or "shn" or "dsf" or "dff" or "alac" => true,
            "mp3" or "mp2" or "opus" or "ogg" or "oga" or "aac" or "mpc" or "spx" => false,
            "m4a" or "wma" when s.BitRate is > 0 and <= 320 && s.BitDepth == 0 => false,
            _ => null,
        };
        return lossless is { } l ? new MusicOrigin(suffix, l, l ? 0 : s.BitRate, s.Channels > 0 ? s.Channels : 2) : null;
    }
}

/// <summary>Why a conversion is not worth it, from the source alone.</summary>
public enum MusicLoss
{
    None,
    /// <summary>Lossy to lossy.</summary>
    Again,
    /// <summary>Lossy to lossy, at a bitrate above the source's.</summary>
    AgainBigger,
    /// <summary>A lossless copy of a lossy source.</summary>
    Bigger,
}

/// <summary>
/// What an album loses, or grows by for nothing, with its settings: the same words before Start (on its card, as soon as its
/// files are read), in the log and on the finished job. Never a question: the album is converted as asked.
/// </summary>
/// <param name="Tracks">How many of its tracks.</param>
/// <param name="Of">Out of how many.</param>
/// <param name="Codecs">The formats of those tracks' sources.</param>
public sealed record MusicAdvice(MusicLoss Loss, int Tracks, int Of, IReadOnlyList<string> Codecs)
{
    /// <summary>"3 of 12 tracks (mp3): …"; the sentence alone when it is about the whole album.</summary>
    public string Line => Tracks == Of ? Text(Loss) : L.T("{0} of {1} tracks ({2}): {3}", Tracks, Of, string.Join(", ", Codecs), Text(Loss));

    public static string Text(MusicLoss loss) => loss switch
    {
        MusicLoss.Again => L.T("Lossy to lossy: quality is lost a second time. A lossless source gives a better result."),
        MusicLoss.AgainBigger => L.T("Lossy to lossy, at a bitrate above the source's: the files get bigger, and quality is lost a second time all the same."),
        MusicLoss.Bigger => L.T("The source is lossy: a lossless copy only makes the files bigger, without gaining quality."),
        _ => "",
    };

    /// <summary>The same in a few words, for the note above the queue.</summary>
    private static string Short(MusicLoss loss) => loss switch
    {
        MusicLoss.Again => L.T("Quality lost a second time"),
        MusicLoss.AgainBigger => L.T("Quality lost again, in bigger files"),
        _ => L.T("Bigger files, no better sound"),
    };

    /// <summary>A variable bitrate is an average that moves with the music: only a clear difference counts.</summary>
    private const double Clearly = 1.15;

    public static MusicLoss LossOf(MusicOrigin source, MusicSettings s)
    {
        if (source.Lossless || s.Format == MusicFormat.Copy) return MusicLoss.None;
        if (MusicFormats.Of(s.Format).Lossless) return MusicLoss.Bigger;
        return source.Kbps > 0 && MusicPlanner.ExpectedKbps(s, source.Channels) > source.Kbps * Clearly ? MusicLoss.AgainBigger : MusicLoss.Again;
    }

    /// <summary>The album's, with its own settings or with others being tried. Tracks not read yet say nothing.</summary>
    public static IReadOnlyList<MusicAdvice> For(MusicJob album, MusicSettings? tried = null) =>
        [.. album.Tracks.Where(t => t.Origin is not null).GroupBy(t => LossOf(t.Origin!, tried ?? album.Settings)).Where(g => g.Key != MusicLoss.None).OrderBy(g => g.Key)
            .Select(g => new MusicAdvice(g.Key, g.Count(), album.Tracks.Count, [.. g.Select(t => t.Origin!.Codec).Distinct().Order(StringComparer.Ordinal)]))];

    /// <summary>
    /// Copy is the better choice for the whole album: every source is lossy. (In a mixed one it would leave the lossless tracks as they
    /// are too, and a foobar2000 DSP was asked for to change the sound.)
    /// </summary>
    public static bool CopyIsBetter(MusicJob album) =>
        string.IsNullOrWhiteSpace(album.Settings.Foobar2000Dsp) && album.Tracks.Count > 0
        && album.Tracks.All(t => t.Origin is { } o && LossOf(o, album.Settings) != MusicLoss.None);

    /// <summary>
    /// The note above the queue: which album each thing is about. The albums waiting, each with its own settings, or —
    /// with <paramref name="tried"/> — the selected ones with the column's settings, before they are applied. Null: nothing to say.
    /// </summary>
    public static MusicQueueAdvice? ForQueue(IEnumerable<QueueJob> jobs, MusicSettings? tried = null)
    {
        const int named = 2;
        var lines = jobs.Where(j => j.IsMusic && (tried is null ? j.Status == JobStatus.Ready : j.Status is not (JobStatus.Running or JobStatus.Paused)))
            .SelectMany(j => For(j.Music!, tried).Select(a => (Advice: a, Name: a.Tracks == a.Of ? j.FileName : $"{j.FileName} ({a.Tracks}/{a.Of})")))
            .GroupBy(x => x.Advice.Loss).OrderBy(g => g.Key).Select(g =>
            {
                var names = g.Select(x => x.Name).ToList();
                var some = string.Join(", ", names.Take(named));
                if (names.Count > named) some = L.T("{0} and {1} more", some, names.Count - named);
                return new MusicQueueAdvice.Item(Short(g.Key) + ": " + some, Text(g.Key) + "\n" + string.Join("\n", names.Take(30)) + (names.Count > 30 ? "\n…" : ""));
            }).ToList();
        return lines.Count == 0 ? null : new MusicQueueAdvice(tried is null ? L.T("Before you press Start") : L.T("With these settings, on the selected albums"), lines);
    }
}

/// <summary>A title, and a line for each thing worth knowing.</summary>
public sealed record MusicQueueAdvice(string Title, IReadOnlyList<MusicQueueAdvice.Item> Lines)
{
    /// <param name="Text">What happens and to which albums, in a line.</param>
    /// <param name="Detail">The whole sentence and the albums' names.</param>
    public sealed record Item(string Text, string Detail);
}
