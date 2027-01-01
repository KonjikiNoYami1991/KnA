using System.Text;
using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;

namespace KnA.Core.Queue;

public enum JobStatus { Ready, Running, Paused, Done, Warning, Error, Stopped }

/// <summary>
/// The watch folder a job came from and its source as it was then (file, image or disc folder): what is still to be done
/// with that source once every job made from it has finished. Kept in the saved queue.
/// </summary>
public sealed record WatchedSource(string FolderId, string Path, long Size, long Ticks);

/// <summary>
/// A file that came out over its maximum size is encoded again at <paramref name="Kbps"/>. Kept in the saved queue, so a stop
/// during the new encode does not start from the first one; <paramref name="Key"/> (settings, edits and source) ends it when they change.
/// </summary>
internal sealed record SizeFix(string Key, int Kbps, int Retries);

public sealed class QueueJob
{
    private readonly StringBuilder _log = new();
    private const int MaxLogChars = 400_000;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string SourcePath { get; init; }
    /// <summary>The web server account that queued the job (null: desktop app, command line, watch folders, older queues).</summary>
    public Guid? Owner { get; set; }
    /// <summary>
    /// Queued by the desktop app in client mode, which collects the result: until then it waits in the account's
    /// outbox on the server (kept for a set time / up to a quota, see the server's Outbox).
    /// </summary>
    public bool ForClient { get; set; }
    /// <summary>
    /// The server has no room even for the result: only the video is encoded here and its finished pieces go back to
    /// the client while the encode runs (<see cref="ResultPieces"/>); the client makes the file from them.
    /// </summary>
    public bool ReturnPieces { get; set; }
    /// <summary>On the client: the video was encoded by the server and is here in pieces; the rest of the file is made here.</summary>
    public ReceivedVideo? Received { get; set; }
    public string FileName => Music is not null ? Path.GetFileName(SourcePath.TrimEnd(Path.DirectorySeparatorChar, '/'))
        : KnA.Core.Media.Discs.DiscSource.IsTitlePath(SourcePath)
        ? KnA.Core.Media.Discs.DiscSource.Label(SourcePath) : Path.GetFileName(SourcePath);
    public string Folder => Music is not null ? Path.GetDirectoryName(SourcePath.TrimEnd(Path.DirectorySeparatorChar, '/')) ?? ""
        : KnA.Core.Media.Discs.DiscSource.ContainingFolder(SourcePath) ?? "";

    /// <summary>Queued by a watch folder, which has not dealt with the source yet; null: any other job, or already dealt with.</summary>
    public WatchedSource? Watched { get; internal set; }

    public JobSettings Settings { get; set; } = new();
    /// <summary>A music job (an album converted track by track, see <see cref="KnA.Core.Music.MusicRunner"/>); null for video jobs.</summary>
    public KnA.Core.Music.MusicJob? Music { get; set; }
    public bool IsMusic => Music is not null;
    /// <summary>Per-file edits (trim, external files, track plan).</summary>
    public JobEdit Edit { get; set; } = new();
    /// <summary>Probe results of the external files used by <see cref="Edit"/>.</summary>
    public Dictionary<string, MediaInfo> ExternalMedia { get; } = new(StringComparer.Ordinal);
    /// <summary>Warnings/errors of the last validation.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; internal set; } = [];
    /// <summary>An album that waits: what its conversion would lose is said now, not when it runs.</summary>
    internal void AdviseMusic()
    {
        if (Music is { } m && Status == JobStatus.Ready) Issues = [.. KnA.Core.Music.MusicAdvice.For(m).Select(a => new ValidationIssue(false, a.Line))];
    }
    public string? HdrSummary { get; internal set; }
    /// <summary>Script generated from <see cref="JobSettings.Frameserver"/> (VapourSynth/AviSynth), when used.</summary>
    public string? FrameserverScript { get; internal set; }
    /// <summary>Whether VapourSynth reads the video (standard frameserver) and, when not, why (log, editor).</summary>
    public string? ScriptNote { get; internal set; }
    /// <summary>Said when VapourSynth should read the video but its reader does not load here, so FFmpeg does (editor, log).</summary>
    internal ValidationIssue? ReaderIssue { get; set; }
    /// <summary>The validation's issues, with <see cref="ReaderIssue"/>.</summary>
    internal IReadOnlyList<ValidationIssue> WithReaderIssue(IReadOnlyList<ValidationIssue> issues) => ReaderIssue is { } r ? [.. issues, r] : issues;
    public JobStatus Status { get; internal set; } = JobStatus.Ready;
    public string? Message { get; internal set; }
    /// <summary>Why it failed or what its result lacks: ids of <see cref="KnownCauses"/>. Kept in the saved queue, the log is not.</summary>
    internal IReadOnlyList<string> Causes { get; set; } = [];
    private (JobExplanation Text, string? Of)? _explained;
    /// <summary>The explanation came from the KnA server that runs the job: its causes are that machine's.</summary>
    public bool ExplainedByServer => _explained is { } e && e.Of == Message;
    /// <summary>In plain words, with the remedy; null when nothing went wrong or <see cref="Message"/> already says it all.</summary>
    public JobExplanation? Explanation => ExplainedByServer ? _explained!.Value.Text : KnownCauses.Explain(this);
    /// <summary>The same as an account of a server reads it: who does not run the server is not told about its machine.</summary>
    public JobExplanation? ExplanationFor(bool admin) => admin ? Explanation : KnownCauses.ExplainToUser(this);
    /// <summary>What a server says of this job (client mode), for as long as its message stands.</summary>
    internal void ExplainedAs(JobExplanation? text) => _explained = text is null ? null : (text, Message);
    public string? Stage { get; internal set; }
    /// <summary>The finished result lacks something of the source (<see cref="Message"/> says what): a watch folder keeps the original.</summary>
    public bool LostSomething { get; internal set; }
    /// <summary>The encoded video does not last as long as its source: said at the end.</summary>
    internal string? LengthWarning { get; set; }
    public MediaInfo? Media { get; internal set; }
    /// <summary>A KnA server's job (desktop app in client mode): the server's one-line description of the media.</summary>
    public string? RemoteSummary { get; internal set; }
    internal SizeFix? SizeFix { get; set; }
    public string? ProbeError { get; internal set; }
    public string? OutputPath { get; internal set; }
    public string? CommandLine { get; internal set; }
    public EncodeProgress? Progress { get; internal set; }
    public DateTimeOffset? StartedAt { get; internal set; }
    public DateTimeOffset? FinishedAt { get; internal set; }

    /// <summary>Progress of the current step when it is not the video encode (OCR, downloads, joining…), 0–100; null = not measurable.</summary>
    public double? StagePercent { get; internal set; }

    public double Percent => Status == JobStatus.Done ? 100 : Progress?.Percent ?? StagePercent ?? 0;

    /// <summary>A step is running whose progress cannot be measured: the bar moves without a percentage.</summary>
    public bool StageIndeterminate => Status == JobStatus.Running && Stage is not null && Progress is null && StagePercent is null;

    /// <summary>Said before every step while the job is encoded again (it was over its maximum size).</summary>
    internal string? StagePrefix { get; set; }

    /// <summary>A new step of the job: its name, and progress starting from nothing (the bar follows each step).</summary>
    internal void BeginStage(string name, double? percent = null)
    {
        Stage = StagePrefix is { } prefix ? prefix + " · " + name : name;
        Progress = null;
        StagePercent = percent;
    }

    public TimeSpan? Elapsed => StartedAt is { } s ? (FinishedAt ?? DateTimeOffset.Now) - s : null;

    public string Log { get { lock (_log) return _log.ToString(); } }

    internal void AppendLog(string line)
    {
        lock (_log)
        {
            if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars / 2);
            _log.AppendLine(line);
        }
    }

    internal void ResetForRun()
    {
        Status = JobStatus.Ready;
        LostSomething = false;
        LengthWarning = null;
        Message = null;
        Causes = [];
        Stage = StagePrefix = null;
        Progress = null;
        StagePercent = null;
        OutputPath = null;
        CommandLine = null;
        StartedAt = FinishedAt = null;
        lock (_log) _log.Clear();
    }
}
