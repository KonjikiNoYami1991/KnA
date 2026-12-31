using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using KnA.Core.Localization;
using KnA.Core.Music;

namespace KnA.Core.Queue;

/// <summary>
/// Why something went wrong, in plain words and with the remedy: the one list behind the compatibility test, KnA's own check
/// and the jobs of the queue. <see cref="Title"/> and <see cref="Advice"/> are English keys of <see cref="L"/>, translated where
/// they are shown: a job is explained once, and read by a window and by browsers of different languages.
/// </summary>
/// <param name="Machine">It is about the computer and not about the file or its settings: who only uses a server cannot remedy it.</param>
/// <param name="JobAdvice">Said of a job when the test's advice does not fit it.</param>
internal sealed record KnownCause(string Id, string Title, string Advice, bool Machine, Func<string, bool> Says, string? JobAdvice = null)
{
    /// <summary>Recognised in a job only, or in a test only: the same words can mean something else in the other.</summary>
    public bool JobsOnly { get; init; }
    public bool TestsOnly { get; init; }
    /// <summary>The job is finished, and this is what its result lacks.</summary>
    public bool Lost { get; init; }
}

/// <summary>One cause as it is shown. English keys, see <see cref="KnownCause"/>.</summary>
public sealed record CauseNote(string Title, string Advice, bool Machine);

/// <summary>What the queue says of a job that failed or lost something.</summary>
/// <param name="Causes">Empty: KnA does not recognise the cause, and says so instead of guessing.</param>
/// <param name="Detail">The original message, below; null when it is not for that account (it names folders, programs, versions).</param>
public sealed record JobExplanation(IReadOnlyList<CauseNote> Causes, string? Detail)
{
    public const string UnknownTitle = "KnA does not recognise the cause";
    public const string UnknownAdvice = "Below is what the program said. The log has all the rest.";
    public const string AskAdmin = "The problem is on the server, not in your file: tell whoever runs it, then try again.";

    /// <summary>For an account that does not run the server: the cause, without the details of the machine.</summary>
    internal JobExplanation ForUser(bool keepDetail) => !Causes.Any(c => c.Machine) ? this
        : new([.. Causes.Select(c => c.Machine ? c with { Advice = AskAdmin } : c).DistinctBy(c => c.Title)], keepDetail ? Detail : null);
}

internal static partial class KnownCauses
{
    /// <summary>What stands for the names of the job's files in the messages: a film's title could read like an error.</summary>
    private const string Name = "‹file›";

    /// <summary>In <see cref="QueueJob.Causes"/>: the program's message is not one of the known ones.</summary>
    internal const string Unknown = "?";

    /// <summary>
    /// The first that fits wins: the particular before the general. FFmpeg's words are quoted from its source (the file is
    /// named); system errors are those of libavutil/error.c, the same on every platform.
    /// </summary>
    internal static readonly IReadOnlyList<KnownCause> All =
    [
        // ---- what KnA itself writes
        new("over-size", "The file came out larger than the size asked for", "A site or an app with that limit could refuse it.", false,
            Own("The file is {0} MB, over the limit of {1} MB.", "over the limit of {0} MB"),
            "A site or an app with that limit could refuse it. Choose a lower resolution or keep a shorter part, then try again.") { Lost = true },
        new("program-missing", "A program is missing from this package", "Download KnA again and extract the whole package; an antivirus may also have removed the file.", true,
            Own("not in this package", "FFmpeg was not found. Configure it in Settings.",
                "mkvmerge is missing: Dolby Vision / HDR10+ could not be added after encoding, static HDR is kept.",
                "mkvmerge is missing: the file carries the Dolby Vision RPU without the configuration record (some TVs and players won't see Dolby Vision).",
                "mkvmerge is missing: the file will carry the Dolby Vision RPU without the configuration record (some TVs and players won't see Dolby Vision).",
                "mkvmerge is missing: Dolby Vision can't be added to {0} after encoding, static HDR is kept.",
                "mkvmerge is missing: HDR10+ can't be added to {0} after encoding, static HDR10 is kept.",
                "dovi_tool is missing: the Dolby Vision layer is dropped, the HDR10 base is kept.",
                "hdr10plus_tool is missing: HDR10+ dynamic metadata is dropped, static HDR10 is kept.")) { Lost = true },
        new("source-gone", "The file to convert is no longer where it was", "If it was moved or renamed, add it again. If it is on an external disk or on the network, connect it and try again.", false,
            Own("Source file not found.")) { JobsOnly = true },
        new("folder", "KnA cannot write in the destination folder", "Check that its disk is connected and that KnA may write there, or choose another output folder.", true,
            t => Own("Cannot write to {0}: {1}")(t) && !DiskFull(t)) { JobsOnly = true },
        // JobRunner's watchdog.
        new("stuck", "The conversion had stopped moving, and KnA ended it", "If it uses the graphics card, update its driver and restart the computer. If the file is on an external disk or on the network, check that it still answers. Then try again.", true,
            Has("FFmpeg looks stuck")) { JobsOnly = true },
        new("script", "The VapourSynth script did not work", "If you wrote or changed the script, the message says where it stops. Otherwise take away the last filter you added and try again.", false,
            Own("The VapourSynth script failed: {0}")) { JobsOnly = true },

        // ---- the graphics card
        // libavcodec/nvenc.c
        new("driver-old", "The graphics card's driver is too old", "Update it from the maker's site, then try again.", true,
            Has("minimum required Nvidia driver", "Driver does not support the required nvenc API version")),
        // libavcodec/nvenc.c, NV_ENC_ERR_OUT_OF_MEMORY when the session is opened
        new("card-full", "The graphics card has no memory left for this conversion", "Close the other programs that use it (games, screen recording, streaming, other conversions), then try again.", true,
            Has("OpenEncodeSessionEx failed: out of memory")),
        // ffnvcodec/dynlink_loader.h; libavutil/hwcontext_vaapi.c, hwcontext_amf.c, hwcontext_qsv.c; libavcodec/qsv.c
        new("card-silent", "The graphics card's encoder does not start", "Install its driver again from the maker's site and restart the computer; in a container, the card must be given to it. Meanwhile choose the processor as the encoder.", true,
            t => Has("No VA display found for", "Failed to initialise VAAPI connection", "Error creating a MFX session", "Error initializing an MFX session", "Error initializing a MFX session")(t)
                 || CardLibrary().IsMatch(t)),
        // libavcodec/nvenc.c: every card was tried and refused. A session that could not be opened is another matter, unless the card has no such encoder.
        new("card-cannot", "This graphics card cannot make this kind of video", "Choose another codec, 8 bit instead of 10, or the processor as the encoder, then try again.", false,
            t => Has("No capable devices found")(t) && (!Has("OpenEncodeSessionEx failed")(t) || Has("OpenEncodeSessionEx failed: unsupported device")(t))) { JobsOnly = true },

        // ---- disks and files
        new("disk-full", "The disk is full", "Free some space, then try again.", true, DiskFull,
            "Free some space where the file is written and where KnA keeps its temporary files, or choose another disk. Then try again."),
        new("file-too-large", "The destination does not take a file this large", "A disk formatted as FAT32 stops at 4 GB: choose another disk, or set a maximum size.", false, Has("File too large")) { JobsOnly = true },
        new("denied", "KnA is not allowed to read or write a file", "Check the permissions of the source and output folders, and that no other program has the file open. Then try again.", true,
            t => Lines(t).Any(l => Has("Permission denied", "Read-only file system")(l) && !Has("/dev/")(l))) { JobsOnly = true },
        // fftools/ffmpeg_demux.c; the system's words for EIO are "Input/output error" or, from FFmpeg's own table, "I/O error"
        new("read-lost", "The file stopped being readable halfway", "Check the disk it is on, its cable or the network, then try again. If it always stops there, the disk or the file is damaged.", true,
            Has("Error during demuxing: Input/output error", "Error during demuxing: I/O error")) { JobsOnly = true },
        // libavformat/mov.c
        new("incomplete", "A file is incomplete: its index is missing", "It happens when a recording or a download was cut short. Copy or download it again; if it plays nowhere else, it must be repaired first.", false,
            t => Has("moov atom not found")(t) && SourceRefused().IsMatch(t)) { JobsOnly = true },
        // fftools/ffmpeg_demux.c, ffprobe. Only the person's own file: of a pipe or a temporary one something else failed before.
        new("unreadable", "The file cannot be read", "It is damaged, or it is not a video or a sound. Try to play it; if it does not open, copy or download it again.", false,
            t => Has("Invalid data found when processing input")(t) && SourceRefused().IsMatch(t)) { JobsOnly = true },

        // ---- FFmpeg itself
        // libavformat/mux.c
        new("frame-times", "The frames' times in the file are out of order", "Some players could stutter or stop. There is nothing to set on this computer: send the report to KnA's developers.", false,
            Has("non monotonically increasing dts"), "Try another encoder, or MKV as the container. If it does not help it is a fault of KnA: send its developers the log."),
        // fftools/ffmpeg_opt.c, libavfilter/graphparser.c
        new("ffmpeg-lacks", "This FFmpeg lacks something the conversion needs", "If you chose your own FFmpeg in Settings, go back to the one that comes with KnA. Then try again.", true,
            Has("Unknown encoder '", "Unknown decoder '", "No such filter: '")) { JobsOnly = true },
        // fftools/cmdutils.c
        new("option", "FFmpeg does not know one of the options", "If you wrote options by hand in this job, check them: the log names the wrong one. Otherwise it is a fault of KnA: send its developers the log.", false,
            t => Has("Unrecognized option '")(t) || NoOption().IsMatch(t)) { JobsOnly = true },
        // x264's common/base.c
        new("memory", "The computer ran out of memory", "Close other programs, or convert fewer pieces at a time, then try again.", true, t => Malloc().IsMatch(t)) { JobsOnly = true },
        // .NET's words: in the test only encoders are timed.
        new("timeout", "An encoder or its driver stopped answering", "Update the graphics card's driver, restart the computer and try again.", true, Has("the operation has timed out")) { TestsOnly = true },

        // ---- finished, but something of the source is not there
        new("lost-subtitles", "Some subtitles do not fit in this kind of file", "Choose MKV as the container, which takes nearly every kind, and process it again.", false,
            Own("Subtitle track \"{0}\" ({1}) cannot be stored in {2}: skipped.")) { Lost = true, JobsOnly = true },
        new("lost-burn", "The subtitles were not burned into the picture", "To burn them the video must be encoded, and here it is copied: choose a profile that encodes it and process it again.", false,
            Own("Subtitles cannot be burned while the video is copied: ignored.")) { Lost = true, JobsOnly = true },
        // libass, ass_font.c
        new("lost-glyphs", "Some characters of the subtitles may not have been drawn", "Their font does not have them. Add one that does among the attachments, in the editor's tracks, and process it again.", false,
            Own("Some glyphs were missing from the fonts.")) { Lost = true, JobsOnly = true },
        new("lost-hdr", "The video is no longer HDR", "Choose HEVC or AV1 with 10 bit and process it again.", false,
            Own("HDR can only be kept in 10-bit HEVC or AV1: the video is converted to SDR.")) { Lost = true, JobsOnly = true },
        new("lost-dynamic", "Dolby Vision or HDR10+ was left out: this codec cannot carry it here", "The video stays in normal HDR. To keep them choose HEVC and process it again.", false,
            Own("Dolby Vision can't be added to {0} after encoding (dovi_tool works on HEVC): static HDR is kept.", "HDR10+ can only be added to HEVC (hdr10plus_tool): {0} keeps static HDR10.")) { Lost = true, JobsOnly = true },
        new("lost-frames", "Dolby Vision or HDR10+ was left out: it does not match the video's frames", "The video stays in normal HDR. On the wrong frames that data would spoil the picture: keep the original if you need it.", false,
            Own("Dolby Vision: the RPU has {0} frames, the video {1}: not added, static HDR is kept.", "HDR10+: the metadata has {0} frames, the video {1}: not added, static HDR10 is kept.")) { Lost = true, JobsOnly = true },
        new("lost-cut", "The first frames may look broken", "A video that is copied can be cut cleanly only at certain points: choose a profile that encodes it and process it again.", false,
            Own("Copied video can only be cut cleanly on keyframes: the first frames may look broken.")) { Lost = true, JobsOnly = true },
    ];

    private static readonly Dictionary<string, KnownCause> ById = All.ToDictionary(c => c.Id);

    /// <summary>What a program's message means, in the test; null when it is not one of the known ones.</summary>
    internal static KnownCause? InTest(string detail) => All.FirstOrDefault(c => !c.JobsOnly && c.Says(detail));

    private static KnownCause? InJob(string text) => All.FirstOrDefault(c => !c.TestsOnly && c.Says(text));

    // ---------------------------------------------------------------- jobs

    /// <summary>
    /// The causes of a job that has just ended. Its message first, then the end of its log: FFmpeg's last words are often only
    /// "Conversion failed!", with the reason a few lines above.
    /// </summary>
    internal static IReadOnlyList<string> Of(JobStatus status, string? message, string log, Exception? error = null, params string?[] names)
    {
        if (message is not { Length: > 0 }) return [];
        if (status == JobStatus.Warning) return [.. All.Where(c => c.Lost && c.Says(message)).Select(c => c.Id)];
        if (status != JobStatus.Error) return [];
        if ((InJob(Without(message, names)) ?? OfException(error)) is { } said) return [said.Id];
        if (OwnWords(message)) return [];
        return [InJob(Tail(log, names))?.Id ?? Unknown];
    }

    private static readonly ConcurrentDictionary<string, string> Read = new(StringComparer.Ordinal);

    /// <summary>The same from a message alone (a track of an album, a queue saved by an older KnA); null: the message says it all.</summary>
    internal static string? OfMessage(string message, string? source = null)
    {
        message = Without(message, [source]);
        if (Read.Count > 1000) Read.Clear();
        return Read.GetOrAdd(message, m => Of(JobStatus.Error, m, "") is [var id] ? id : "") is { Length: > 0 } found ? found : null;
    }

    /// <summary>The system's errors by number: on Windows .NET says them in the system's language.</summary>
    private static KnownCause? OfException(Exception? ex) => ex switch
    {
        null => null,
        // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL; ENOSPC
        IOException when (OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 0x70 or 0x27 : ex.HResult == 28) => ById["disk-full"],
        UnauthorizedAccessException => ById["denied"],
        OutOfMemoryException => ById["memory"],
        _ => OfException(ex.InnerException),
    };

    /// <summary>What the queue says of a job; null: nothing went wrong, or KnA's own message says it all.</summary>
    internal static JobExplanation? Explain(QueueJob job)
    {
        if (job.Status is not (JobStatus.Error or JobStatus.Warning)) return null;
        var ids = AlbumCauses(job) is { Count: > 0 } album ? album : job.Causes;
        var known = ids.Where(ById.ContainsKey).Select(i => ById[i]).Select(c => new CauseNote(c.Title, c.JobAdvice ?? c.Advice, c.Machine)).ToList();
        return known.Count > 0 || job.Status == JobStatus.Error && ids.Count > 0 ? new JobExplanation(known, job.Message) : null;
    }

    /// <summary>The same for an account that does not run the server.</summary>
    internal static JobExplanation? ExplainToUser(QueueJob job) => Explain(job)?.ForUser(keepDetail: job.Status == JobStatus.Warning || AlbumCauses(job).Count > 0);

    /// <summary>An album's own message only counts its tracks: each failed one has its reason.</summary>
    private static List<string> AlbumCauses(QueueJob job) => job.Music is null || job.Causes.Count > 0 ? []
        : [.. job.Music.Tracks.Where(t => t is { Status: MusicTrackStatus.Error, Message.Length: > 0 }).Select(t => OfMessage(t.Message!, t.Source)).OfType<string>().Distinct()];

    /// <summary>A track's message for such an account: when it is about the machine, only what happened.</summary>
    internal static string? TrackMessageForUser(MusicTrack t) =>
        t is { Status: MusicTrackStatus.Error, Message.Length: > 0 } && OfMessage(t.Message, t.Source) is { } id && ById.GetValueOrDefault(id) is { Machine: true } c ? L.T(c.Title) : t.Message;

    // ---------------------------------------------------------------- reading the messages

    private static Func<string, bool> Has(params string[] texts) => t => texts.Any(x => t.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static bool DiskFull(string t) => Full(t);
    private static readonly Func<string, bool> Full = Any(Has("No space left on device", "not enough space on the disk"), Own("Not enough free space in {0} ({1} MB left)."));
    private static Func<string, bool> Any(params Func<string, bool>[] all) => t => all.Any(f => f(t));

    /// <summary>KnA's own sentences, in both languages: the job may have run in one and be read in the other.</summary>
    private static Func<string, bool> Own(params string[] english)
    {
        var patterns = new Lazy<Regex[]>(() => [.. english.SelectMany(e => new[] { e, L.ItalianTable.GetValueOrDefault(e) }).OfType<string>()
            .Select(s => new Regex(string.Join(".*?", Holes().Split(s).Select(Regex.Escape)), RegexOptions.Singleline | RegexOptions.CultureInvariant))]);
        return t => patterns.Value.Any(p => p.IsMatch(t));
    }

    private static readonly Lazy<string[][]> Sentences = new(() => [.. L.ItalianTable.SelectMany(p => new[] { p.Key, p.Value })
        // "{0} failed: {1}" hands on somebody else's words: they are not an explanation.
        .Where(s => !HandsOn().IsMatch(s)).Select(s => Holes().Split(s)).Where(parts => parts.Sum(x => x.Length) >= 15)]);

    /// <summary>The whole message is a sentence of KnA's, already in plain words.</summary>
    internal static bool OwnWords(string message)
    {
        var m = message.Trim();
        return Sentences.Value.Any(parts =>
        {
            if (parts.Length == 1) return m == parts[0];
            if (!m.StartsWith(parts[0], StringComparison.Ordinal) || !m.EndsWith(parts[^1], StringComparison.Ordinal)) return false;
            int at = parts[0].Length;
            foreach (var part in parts.Skip(1))
            {
                int i = m.IndexOf(part, at, StringComparison.Ordinal);
                if (i < 0) return false;
                at = i + part.Length;
            }
            return true;
        });
    }

    private static string[] Lines(string text) => text.Split('\n');

    /// <summary>
    /// What the last program said before it stopped: nothing of the ones before it (an encoder that failed and was replaced),
    /// nor of KnA's own notes, the commands and the file's tags, whose words are not errors.
    /// </summary>
    internal static string Tail(string log, params string?[] names)
    {
        var lines = Lines(log);
        int from = Math.Max(Array.FindLastIndex(lines, l => Started().IsMatch(l)) + 1, lines.Length - 80);
        return Without(string.Join('\n', lines.Skip(from).Where(l => !NotErrors().IsMatch(l))), names);
    }

    private static string Without(string text, string?[] names)
    {
        foreach (var name in names.OfType<string>().SelectMany(n => new[] { n, Path.GetFileName(n) }).Where(n => n.Length > 3))
            text = text.Replace(name, Name, StringComparison.OrdinalIgnoreCase);
        return text;
    }

    [GeneratedRegex(@"\{\d+(?::[^}]*)?\}")] private static partial Regex Holes();
    [GeneratedRegex(@"(: |\(|: “)\{\d+\}[)”]?\.?$")] private static partial Regex HandsOn();
    [GeneratedRegex(@"^(Segment command|Command|Assemble)\b[^:]*(\([^)]*\))?: ")] private static partial Regex Started();
    [GeneratedRegex(@"^(Warning|Result|HDR|Media|Source|External)\b.*|^\s+at |^\s+[\w-]+\s*: |^\s*(Input|Output) #")] private static partial Regex NotErrors();
    [GeneratedRegex(@"Cannot load (lib)?(nvcuda|cuda|nvEncodeAPI|nvidia-encode)|DLL amfrt\w*\.dll failed to open", RegexOptions.IgnoreCase)] private static partial Regex CardLibrary();
    /// <summary>The person's file was not opened: <see cref="Without"/> left a sign in place of its name.</summary>
    [GeneratedRegex("Error opening input file " + Name + "|" + Name + ": Invalid data found when processing input")] private static partial Regex SourceRefused();
    [GeneratedRegex(@"^Option \S+ not found\.", RegexOptions.Multiline)] private static partial Regex NoOption();
    [GeneratedRegex(@"malloc of size \d+ failed")] private static partial Regex Malloc();
}
