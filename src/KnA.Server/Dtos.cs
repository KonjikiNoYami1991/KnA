using KnA.Core.Ai;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Server;

public sealed record JobDto(
    Guid Id, string FileName, string Folder, string SourcePath, JobSettings Settings, JobEdit Edit, string Label,
    JobStatus Status, string? Stage, string? Message, double Percent, string? MediaSummary, string? ProbeError,
    string? OutputPath, double? Fps, double? Speed, long? Size, long? EstimatedSize, double? RemainingSeconds,
    double? ElapsedSeconds, double PositionSeconds, double DurationSeconds, string? HdrSummary,
    IReadOnlyList<ValidationIssue> Issues, bool IsEdited, bool Encoding = false, bool Indeterminate = false, double? StagePercent = null)
{
    /// <summary>The account that queued the job (shown to administrators, who see everybody's jobs).</summary>
    public Guid? Owner { get; init; }
    public string? OwnerName { get; init; }
    /// <summary>Queued by a desktop app, which collects the result (see <see cref="QueueJob.ForClient"/>).</summary>
    public bool ForClient { get; init; }
    /// <summary>A finished result waiting in the outbox: when it is deleted if its desktop app has not collected it.</summary>
    public DateTimeOffset? OutboxUntil { get; init; }

    /// <summary>The source is streamed from the client computer (streaming mode): how it is going.</summary>
    public KnA.Core.Remote.StreamState? Stream { get; init; }
    /// <summary>The server keeps nothing: the encoded video goes back to the desktop app in pieces while it is written.</summary>
    public bool ReturnPieces { get; init; }
    /// <summary>A music job (album): its settings and tracks; null for video jobs.</summary>
    public MusicDto? Music { get; init; }

    /// <summary>Streaming state of a job's source (set by the server at start).</summary>
    public static Func<QueueJob, KnA.Core.Remote.StreamState?> Streams { get; set; } = _ => null;
    /// <summary>Account names by id (set by the server at start).</summary>
    public static Func<Guid, string?> OwnerNames { get; set; } = _ => null;
    /// <summary>The outbox's deadline of a job (set by the server at start).</summary>
    public static Func<QueueJob, DateTimeOffset?> OutboxDeadline { get; set; } = _ => null;

    /// <summary>Why it failed or what it lost, in plain words; null: the message says it all.</summary>
    public JobExplanation? Explanation { get; init; }

    /// <param name="admin">The account runs the server; the others read why their job failed without the details of the machine.</param>
    public static JobDto From(QueueJob j, bool admin) => Made(j, admin, j.ExplanationFor(admin));

    private static JobDto Made(QueueJob j, bool admin, JobExplanation? why) => new(
        j.Id, j.FileName, j.Folder, j.SourcePath, j.Settings, j.Edit, j.Settings.Label, j.Status, j.Stage,
        why is { Detail: null, Causes: [var first, ..] } ? L.T(first.Title) : j.Message,
        Math.Round(j.Percent, 2), j.Media?.Summary, j.ProbeError, j.OutputPath,
        j.Progress?.Fps, j.Progress?.Speed, j.Progress?.SizeBytes, j.Progress?.EstimatedFinalSize,
        j.Progress?.Remaining?.TotalSeconds, j.Elapsed?.TotalSeconds,
        j.Progress?.Position.TotalSeconds ?? 0, j.Progress?.Duration.TotalSeconds ?? j.Media?.Duration.TotalSeconds ?? 0,
        j.HdrSummary, j.Issues,
        j.Edit.Tracks is not null || j.Edit.IsTrimmed || j.Edit.ExternalFiles.Count > 0 || j.Edit.Chapters is not null,
        j.Progress is not null, j.StageIndeterminate, j.StagePercent is { } sp ? Math.Round(sp, 1) : null)
    { Owner = j.Owner, OwnerName = j.Owner is { } o ? OwnerNames(o) : null, ForClient = j.ForClient, OutboxUntil = OutboxDeadline(j), Stream = Streams(j), ReturnPieces = j.ReturnPieces, Music = MusicDto.From(j.Music, admin), Explanation = why };
}

/// <param name="OtherAccount">The file being encoded belongs to another account (a user's view).</param>
public sealed record QueueStateDto(bool Running, bool Paused, Guid? CurrentJob, int Total, int Ready, int Done, int Failed, bool OtherAccount = false);

public sealed record OptionDto(string Value, string Label, string? Description = null, string? Short = null);

public sealed record ProfileDto(string Value, string Label, string Description, IReadOnlyList<VideoCodec> Codecs,
    bool AllowsHardware, bool UsesQuality, bool UsesResolution, bool UsesSubtitleMode, string Container, IReadOnlyList<string> Containers,
    bool EncodesVideo, bool UsesVideoFilters, bool UsesAudio, bool IsImages, bool IsDemux, bool IsRemux);

public sealed record OptionsDto(
    IReadOnlyList<ProfileDto> Profiles, IReadOnlyList<OptionDto> Codecs, IReadOnlyList<OptionDto> Backends,
    IReadOnlyList<OptionDto> Qualities, IReadOnlyList<OptionDto> Resolutions, IReadOnlyList<OptionDto> SubtitleModes,
    IReadOnlyList<OptionDto> PostActions, IReadOnlyList<string> Extensions, IReadOnlyList<OptionDto> Containers,
    IReadOnlyList<OptionDto> HdrModes, IReadOnlyList<OptionDto> Strengths, IReadOnlyList<OptionDto> Deinterlace,
    IReadOnlyList<OptionDto> ImageFormats, IReadOnlyList<OptionDto> ImageModes)
{
    /// <summary>The audio converter's output formats.</summary>
    public IReadOnlyList<OptionDto> MusicFormats { get; init; } = KnA.Core.Music.MusicFormats.All
        .Select(f => new OptionDto(f.Format.ToString(), f.Format == KnA.Core.Music.MusicFormat.Copy ? L.T("Copy") : f.Name, KnA.Core.Music.MusicFormats.Describe(f.Format))).ToList();
    /// <summary>The sample rate limits each format can have (none: Copy, Opus).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> MusicRates { get; init; } = KnA.Core.Music.MusicFormats.All
        .ToDictionary(f => f.Format.ToString(), f => KnA.Core.Music.MusicFormats.RateLimits(f.Format));
    /// <summary>Extensions the audio converter reads.</summary>
    public IReadOnlyList<string> MusicExtensions { get; init; } = [.. KnA.Core.Music.MusicFormats.InputExtensions, ".cue"];
    public IReadOnlyList<OptionDto> AudioCodecs { get; init; } = Enum.GetValues<AudioCodec>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList();
    public IReadOnlyList<OptionDto> ProResProfiles { get; init; } = Enum.GetValues<ProResProfile>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList();
    public IReadOnlyList<OptionDto> DnxhrProfiles { get; init; } = Enum.GetValues<DnxhrProfile>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList();
    /// <summary>Encoder used for "Codec|Backend" (e.g. "HEVC|Nvenc" → hevc_nvenc).</summary>
    public IReadOnlyDictionary<string, string> EncoderNames { get; init; } =
        (from c in Enum.GetValues<VideoCodec>() from b in Enum.GetValues<EncoderBackend>()
         let n = VideoEncoders.EncoderName(c, b) where n is not null select (Key: $"{c}|{b}", n)).ToDictionary(x => x.Key, x => x.n!);
    /// <summary>Hand-set parameters each encoder accepts (quality option and range, speed presets, tunes).</summary>
    public IReadOnlyDictionary<string, EncoderInfoDto> Encoders { get; init; } =
        (from c in Enum.GetValues<VideoCodec>() from b in Enum.GetValues<EncoderBackend>()
         let n = VideoEncoders.EncoderName(c, b) where n is not null select n).Distinct()
        .ToDictionary(n => n, n => new EncoderInfoDto(
            VideoEncoders.QualityOption(n)?.Label, VideoEncoders.QualityOption(n)?.Min, VideoEncoders.QualityOption(n)?.Max,
            VideoEncoders.SpeedOption(n)?.Values ?? [], VideoEncoders.TuneValues(n)));
    /// <summary>rigaya encoders (NVEncC / QSVEncC / VCEEncC) for "Codec|Backend": name and hand-set parameters.</summary>
    public IReadOnlyDictionary<string, RigayaInfoDto> RigayaEncoders { get; init; } =
        (from c in Enum.GetValues<VideoCodec>() from b in Enum.GetValues<EncoderBackend>()
         where KnA.Core.Encoding.RigayaEncoders.Supports(c, b)
         let id = KnA.Core.Encoding.RigayaEncoders.ToolId(b)!
         let q = KnA.Core.Encoding.RigayaEncoders.QualityOption(id, c)
         select (Key: $"{c}|{b}", Value: new RigayaInfoDto(KnA.Core.Encoding.RigayaEncoders.DisplayName(b),
             new EncoderInfoDto(q?.Label, q?.Min, q?.Max, KnA.Core.Encoding.RigayaEncoders.SpeedValues(id), KnA.Core.Encoding.RigayaEncoders.TuneValues(id, c)))
             {
                 Profiles = KnA.Core.Encoding.RigayaProfiles.For(b, c).Select(p => new RigayaProfileDto(p.Id, p.Name, p.Description, p.Speed, p.Tune, p.Lookahead, p.Extra)).ToList(),
             }))
        .ToDictionary(x => x.Key, x => x.Value);
    public IReadOnlyList<OptionDto> ToneMapCurves { get; init; } = Enum.GetValues<ToneMapCurve>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList();
    public IReadOnlyList<OptionDto> ChromaFormats { get; init; } = Enum.GetValues<ChromaFormat>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList();
    public IReadOnlyList<OptionDto> UpscaleMethods { get; init; } = Enum.GetValues<UpscaleMethod>().Select(a => new OptionDto(a.ToString(), a.Display(), a.Description())).ToList();
    public IReadOnlyList<OptionDto> Anime4KModes { get; init; } = KnA.Core.Ai.Upscalers.Anime4KModes.Select(m => new OptionDto(m.Id, m.Label, m.Description)).ToList();
    public IReadOnlyList<OptionDto> NeuralModels { get; init; } = KnA.Core.Ai.UpscaleModels.All.Select(m => new OptionDto(m.Id, m.Name, m.Description)).ToList();
    public IReadOnlyList<OptionDto> LlmProviders { get; init; } = KnA.Core.Ai.AiSettings.Providers.Select(p => new OptionDto(p.Id, p.Name, p.DefaultUrl + (p.Notes.Length > 0 ? " · " + p.Notes : ""))).ToList();
    public IReadOnlyList<OptionDto> WatchActions { get; init; } =
    [
        new("Keep", L.T("Leave the source where it is")),
        new("MoveToDoneFolder", L.T("Move the source into \"_done\"")),
        new("Delete", L.T("Delete the source")),
    ];
    /// <summary>Which codecs allow a 10-bit switch, per codec (the UI greys it out otherwise).</summary>
    public IReadOnlyList<string> TenBitCodecs { get; init; } = Enum.GetValues<VideoCodec>().Where(c => VideoEncoders.Supports10Bit(c, EncoderBackend.Software) && !c.IsProfessional()).Select(c => c.ToString()).ToList();

    public static OptionsDto Create() => new(
        Core.Encoding.Profiles.All.Select(p => new ProfileDto(p.Kind.ToString(), p.Name, p.Description, p.Codecs, p.AllowsHardware,
            p.UsesQuality, p.UsesResolution, p.UsesSubtitleMode, p.Container, p.Containers,
            p.EncodesVideo, p.UsesVideoFilters, p.UsesAudio, p.IsImages, p.IsDemux, p.IsRemux)).ToList(),
        Enum.GetValues<VideoCodec>().Select(c => new OptionDto(c.ToString(), c.Display(), Short: c.Short())).ToList(),
        Enum.GetValues<EncoderBackend>().Select(b => new OptionDto(b.ToString(), b.Display())).ToList(),
        Enum.GetValues<QualityLevel>().Select(q => new OptionDto(q.ToString(), q.Display())).ToList(),
        Core.Encoding.Resolutions.All.Select(r => new OptionDto(r.ToString(), Core.Encoding.Resolutions.Display(r))).ToList(),
        Enum.GetValues<SubtitleMode>().Select(m => new OptionDto(m.ToString(), m.Display())).ToList(),
        Enum.GetValues<PostQueueAction>().Select(a => new OptionDto(a.ToString(), a.Display())).ToList(),
        MediaExtensions.Video,
        Core.Encoding.Containers.All.Select(c => new OptionDto(c, Core.Encoding.Containers.Display(c))).ToList(),
        Enum.GetValues<HdrMode>().Select(m => new OptionDto(m.ToString(), m.Display())).ToList(),
        Enum.GetValues<FilterStrength>().Select(m => new OptionDto(m.ToString(), m.Display())).ToList(),
        Enum.GetValues<DeinterlaceMode>().Select(m => new OptionDto(m.ToString(), m.Display())).ToList(),
        Enum.GetValues<ImageFormat>().Select(m => new OptionDto(m.ToString(), m.ToString().ToUpperInvariant())).ToList(),
        Enum.GetValues<ImageMode>().Select(m => new OptionDto(m.ToString(), m.Display())).ToList());
}

public sealed record RigayaInfoDto(string Name, EncoderInfoDto Info)
{
    /// <summary>Speed / quality profiles (Best quality, Balanced, Fast) and the values each writes.</summary>
    public IReadOnlyList<RigayaProfileDto> Profiles { get; init; } = [];
}
public sealed record RigayaProfileDto(string Id, string Name, string Description, string Speed, string? Tune, int? Lookahead, string? Extra);

public sealed record EncoderInfoDto(string? QualityLabel, double? QualityMin, double? QualityMax, IReadOnlyList<string> Speeds, IReadOnlyList<string> Tunes);

public sealed record ToolsDto(string? Ffmpeg, string? Ffprobe, string? Scxvid, string? DoviTool, string? Hdr10PlusTool, string Instructions, string? VsPipe = null, string? Fdkaac = null)
{
    public string? Qaac { get; init; }
    /// <summary>mkvmerge (Dolby Vision configuration record).</summary>
    public string? Mkvmerge { get; init; }
    /// <summary>sacd_extract (SACD ISO images).</summary>
    public string? SacdExtract { get; init; }
    /// <summary>The AI upscaler's Python + PyTorch is installed (not in the packages: offered with one click).</summary>
    public bool AiRuntime { get; init; }
    /// <summary>PaddleOCR engine and models installed (not in the packages: offered with one click).</summary>
    public bool PaddleOcr { get; init; }
    /// <summary>Backends with an installed rigaya encoder ("Nvenc", "Qsv", "Amf").</summary>
    public IReadOnlyList<string> Rigaya { get; init; } = [];
}

public sealed record StateDto(string Version, string Platform, string Language, System.Text.Json.Nodes.JsonNode? Settings, OptionsDto Options, ToolsDto Tools,
    QueueStateDto Queue, IReadOnlyList<JobDto> Jobs, bool PowerActionsAllowed, IReadOnlyList<Preset> Presets);

public sealed record StreamDto(int Index, string Kind, string Codec, string? Language, string? Title, string? Details, bool Default, bool Forced);

public sealed record FileDto(string Path, string Name, bool IsSource, string? Summary, double Duration, IReadOnlyList<StreamDto> Streams,
    IReadOnlyList<ChapterMark> Chapters);

public sealed record AnalysisDto(IReadOnlyList<TrackPlan> Tracks, bool TracksAreDefault, IReadOnlyList<ValidationIssue> Issues,
    string Container, IReadOnlyList<string> AllowedContainers, string HdrSummary, string? CommandLine, double OutputDuration,
    IReadOnlyList<FileDto> Files, double FrameRate, int Rotation)
{
    /// <summary>Where each step of a rigaya encode runs ("Gpu", "CpuFfmpeg", "CpuScript"); null for the other encoders.</summary>
    public object? Gpu { get; init; }
    /// <summary>The picture chain as a VapourSynth script, each step marked with where it runs.</summary>
    public string? Script { get; init; }
    /// <summary>Which HDR metadata is kept and how (one line each).</summary>
    public IReadOnlyList<string> HdrDetails { get; init; } = [];
    /// <summary>Black bars found over the film (automatic crop), null when none or not analysed.</summary>
    public CropSettings? DetectedCrop { get; init; }

    public static AnalysisDto From(JobAnalysis a, string source)
    {
        var files = new List<FileDto> { File(a.Source, true) };
        files.AddRange(a.External.Values.Select(m => File(m, false)));
        return new AnalysisDto(a.Tracks, a.TracksAreDefault, a.Issues, a.Container, a.AllowedContainers, a.HdrSummary, a.CommandLine,
            a.OutputDuration.TotalSeconds, files, a.Source.PrimaryVideo?.FrameRate ?? 25, a.Source.PrimaryVideo?.Rotation ?? 0)
        {
            Gpu = a.Gpu is { } g ? new
            {
                g.Summary, g.AllOnGpu,
                steps = g.Steps.Select(s => new { s.Name, place = s.Place.ToString(), placeLabel = KnA.Core.Encoding.GpuPipeline.Place(s.Place), s.Option, s.Note, s.GpuAlternative, s.ChainIndex }),
            } : null,
            Script = a.Script,
            HdrDetails = a.HdrDetails,
            DetectedCrop = a.Source.PrimaryVideo?.DetectedCrop is { IsEmpty: false } dc ? dc : null,
        };
    }

    /// <summary>A file's streams as the file manager's properties pane shows them.</summary>
    public static FileDto FileOf(MediaInfo m) => File(m, true);

    private static FileDto File(MediaInfo m, bool isSource) => new(m.Path, Path.GetFileName(m.Path), isSource, m.Summary, m.Duration.TotalSeconds,
        m.AllStreams.Select(s => new StreamDto(s.Index, s.Kind, s.CodecName, s.Language, s is AttachmentStream at ? at.FileName : s.Title, Details(s), s.IsDefault, s.IsForced)).ToList(),
        KnA.Core.Encoding.Chapters.FromSource(m));

    private static string? Details(StreamBase s) => s switch
    {
        VideoStream v => $"{v.Width}×{v.Height} · {v.FrameRate:0.###} fps" + (v.BitDepth > 8 ? $" · {v.BitDepth}-bit" : "") + (v.Hdr.IsHdr ? " · " + v.Hdr.Description : "") + (v.Rotation != 0 ? $" · ↻{v.Rotation}°" : ""),
        AudioStream au => $"{au.Channels} ch" + (au.SampleRate > 0 ? $" · {au.SampleRate / 1000.0:0.#} kHz" : "") + (au.IsLossless ? " · lossless" : ""),
        SubtitleStream ss => ss.IsBitmap ? "bitmap" : "text",
        AttachmentStream at => at.MimeType,
        _ => null,
    };
}

/// <param name="Request">Made up by the desktop app, the same when it asks again: see <see cref="UploadService.Once"/>.</param>
public sealed record AddJobsRequest(List<string> Paths, JobSettings Settings, List<string>? Extensions, bool ForClient = false, Guid? Request = null);
public sealed record IdsRequest(List<Guid> Ids);
public sealed record UpdateJobsRequest(List<Guid> Ids, JobSettings Settings);
public sealed record ParameterOptionsRequest(string Tool, JobSettings Settings);
public sealed record SizeRequest(JobSettings Settings, JobEdit? Edit);
public sealed record CheckRequest(bool Full);
public sealed record SelfHideRequest(string Key);
public sealed record GpuBenchmarkRequest(EncoderBackend Backend, VideoCodec Codec);
public sealed record OcrRequest(string File, int Stream, string? Language);
public sealed record OcrOpenRequest(Guid JobId, string File, int Stream, int Copy = 0);
public sealed record OcrRunRequest(KnA.Core.Ocr.OcrOptions? Options, List<int>? Only);
public sealed record OcrEditRequest(string? Text, bool? Italic, double? Start, double? End);
public sealed record OcrReplaceRequest(string Find, string? Replace, bool Regex);
public sealed record EditRequest(JobSettings? Settings, JobEdit Edit);
public sealed record GpuInsteadRequest(JobSettings Settings, int Index);
public sealed record MaterializeRequest(JobSettings? Settings, JobEdit? Edit, ProfileKind? Profile = null, string? Preset = null, List<PresetParts>? Parts = null);
public sealed record AiTestRequest(KnA.Core.Ai.AiSettings Ai, string Model);
public sealed record PresetFromJobRequest(string Name, JobSettings Settings, JobEdit Edit);
public sealed record ClearRequest(List<JobStatus> Statuses);
public sealed record MoveRequest(int Delta);

public sealed record SettingsUpdate(
    string? FfmpegPath, string? VaapiDevice, string? OutputDirectory, JobSettings? Defaults,
    PostQueueAction? PostAction, string? ExtraArguments, List<string>? FolderExtensions, string? Theme, bool? CheckUpdatesOnStart,
    string? Language = null, bool? RestoreQueue = null, string? OutputNameTemplate = null, ProcessPriority? Priority = null,
    int? StallTimeoutMinutes = null, int? KeepLogs = null, string? TempDirectory = null,
    List<string>? CustomFfmpegBuilds = null, Dictionary<string, string>? ToolPaths = null, string? FfmpegChannel = null,
    bool? DiscAllTitles = null, int? DiscMinMinutes = null, KnA.Core.Ai.AiSettings? Ai = null,
    HardwareDecoding? HardwareDecoding = null, bool? ResumableEncoding = null, string? AfterJobCommand = null, string? AfterQueueCommand = null,
    KnA.Core.Queue.WorkLocation? WorkLocation = null, bool? AutoInstallUpdates = null, bool? VapourSynthForEncodes = null,
    int? OutboxDays = null, int? OutboxQuotaGb = null, bool? Pro = null, KnA.Core.Settings.QuickChoice? Quick = null,
    KnA.Core.Music.MusicSettings? Music = null);

/// <summary>Quick mode's destinations as the web UI shows them (names and texts translated).</summary>
public static class QuickDto
{
    public static object Catalog(KnA.Core.Settings.QuickCatalog c, IReadOnlyList<KnA.Core.Settings.MusicDestination> music) => new
    {
        c.Updated,
        groups = c.Groups().Select(g => new { id = g.Id, name = g.Name, destinations = g.Destinations.Select(d => d.Id) }),
        destinations = c.Destinations.Select(d => new
        {
            d.Id, name = d.DisplayName, description = d.DisplayDescription,
            limits = d.Limits.Select(l => new { l.Id, name = KnA.Core.Localization.L.T(l.Name), label = KnA.Core.Settings.QuickMode.LimitLabel(l), l.Mb, l.Seconds, source = KnA.Core.Settings.QuickMode.LimitSource(l), url = l.Source }),
        }),
        // The audio converter's destinations (phone, car stereo…), then the account's saved presets and the shared ones.
        music = music.Select(m => new
        {
            m.Id, name = m.DisplayName, description = m.DisplayDescription, m.Settings, m.Own, m.Shared, title = m.Own ? m.Name : null, url = m.Source, m.Checked,
            note = m.Note is null ? null : KnA.Core.Localization.L.T(m.Note),
        }),
    };
}

public sealed record OverviewRequest(JobSettings Settings, JobSettings Start, string? Preset);
public sealed record MusicOverviewRequest(KnA.Core.Music.MusicSettings Settings, KnA.Core.Music.MusicSettings Start, string? Preset);
public sealed record MusicPresetRequest(string? Name, KnA.Core.Music.MusicSettings Settings);
public sealed record PathsRequest(List<string> Paths);
public sealed record RenameRequest(string Path, string Name);
public sealed record TransferRequest(List<string> Paths, string Destination, bool Move);
public sealed record TrashIdsRequest(List<string>? Ids);
public sealed record NewFolderRequest(string Parent, string Name);
public sealed record LocateRequest(List<string>? Segments, long Size, string Hash, List<string>? Candidates);
public sealed record UploadCreate(string Name, long Size, string? Folder);
public sealed record StreamCreate(string Name, long Size, JobSettings? Settings, string? Preset, int? Block, bool ForClient = true, bool Pieces = false);
public sealed record PieceCollected(string Session);
public sealed record UploadComplete(bool Enqueue, JobSettings? Settings, string? Preset, Guid? AttachTo, string? AttachToSource = null, bool ForClient = false);
public sealed record DropRequest(List<string> Paths, Guid? TargetJob, JobSettings? Settings, KnA.Core.Music.MusicSettings? Music = null, bool ForClient = false);
public sealed record AddMusicRequest(List<string> Paths, KnA.Core.Music.MusicSettings? Settings, bool ForClient = false,
    Dictionary<string, List<int>>? Picked = null, Guid? Request = null);
/// <param name="Settings">The column's, tried on the albums <paramref name="Ids"/>; null: every album waiting, with its own.</param>
public sealed record MusicAdviceRequest(List<Guid>? Ids, KnA.Core.Music.MusicSettings? Settings);
public sealed record UpdateMusicRequest(List<Guid> Ids, KnA.Core.Music.MusicSettings Settings);
public sealed record SubsonicSaveRequest(List<KnA.Core.Music.SubsonicAccount> Accounts);
public sealed record SubsonicAllowedRequest(List<string> Hosts);
public sealed record SubsonicRulesRequest(List<KnA.Core.Music.SubsonicRule> Rules);
/// <summary>An album folder to look up on MusicBrainz, and the release chosen for it (with the user's changes).</summary>
public sealed record TaggerLookupRequest(string Folder);
public sealed record AcoustIdKeyRequest(string? ClientKey);
public sealed record Foobar2000Request(string? Path, bool? Tags = null);
public sealed record FoobarImportRequest(List<string>? Names);
public sealed record TaggerWriteRequest(string Folder, string ReleaseId, KnA.Core.Music.TagEdits? Edits = null);
/// <summary>Albums, playlists or songs of a Subsonic library to convert (<see cref="Kind"/>: album, playlist or song).</summary>
public sealed record SubsonicConvertRequest(string Kind, List<string> Ids, KnA.Core.Music.MusicSettings? Settings = null,
    KnA.Core.Music.SubsonicDelivery Delivery = KnA.Core.Music.SubsonicDelivery.Download, bool ForClient = false);

/// <summary>A music job as the queue shows it: its settings and each track's progress.</summary>
public sealed record MusicDto(KnA.Core.Music.MusicSettings Settings, string Label, string Root, string? OutputRoot, IReadOnlyList<MusicTrackDto> Tracks, int Finished, int Failed,
    IReadOnlyList<string> Cues, bool CopyIsBetter)
{
    public static MusicDto? From(KnA.Core.Music.MusicJob? m, bool admin) => m is null ? null : new(m.Settings, m.Settings.Label, m.Root, m.OutputRoot,
        m.Tracks.Select(t => new MusicTrackDto(t.Relative, t.Status, Math.Round(t.Percent, 1), t.MessageFor(admin), t.Summary, t.DurationSeconds, t.Output, t.Origin)).ToList(),
        m.Finished, m.Failed, m.CueSheets, KnA.Core.Music.MusicAdvice.CopyIsBetter(m));
}
public sealed record MusicTrackDto(string Name, KnA.Core.Music.MusicTrackStatus Status, double Percent, string? Message, string? Summary, double Duration, string? Output,
    KnA.Core.Music.MusicOrigin? Origin);
public sealed record FolderRequest(string Path);
public sealed record AiSuggestRequest(string Prompt, JobSettings Settings, Guid? JobId);

public static class Mapping
{
    /// <summary>The queue's state; with <paramref name="visible"/>, counted over those jobs (a user's own).</summary>
    public static QueueStateDto QueueState(QueueService q, Func<QueueJob, bool>? visible = null)
    {
        var jobs = q.Jobs.Where(j => visible is null || visible(j)).ToList();
        var current = q.CurrentJob is { } c && (visible is null || visible(c)) ? c.Id : (Guid?)null;
        return new QueueStateDto(q.IsRunning, q.IsPaused, current, jobs.Count,
            jobs.Count(j => j.Status == JobStatus.Ready),
            jobs.Count(j => j.Status is JobStatus.Done or JobStatus.Warning),
            jobs.Count(j => j.Status is JobStatus.Error or JobStatus.Stopped), q.CurrentJob is not null && current is null);
    }

    public static ToolsDto Tools(QueueService q) => new(q.Tools?.Ffmpeg, q.Tools?.Ffprobe, q.Tools?.Scxvid, q.Tools?.DoviTool, q.Tools?.Hdr10PlusTool,
        OperatingSystem.IsMacOS() ? L.T("On macOS update FFmpeg with Homebrew: brew upgrade ffmpeg")
        : L.T("Install FFmpeg from Settings → Components, or with your package manager."), q.Tools?.VsPipe, q.Tools?.Fdkaac)
    {
        Qaac = q.Tools?.Qaac,
        Mkvmerge = q.Tools?.Mkvmerge,
        SacdExtract = q.Tools?.SacdExtract,
        AiRuntime = File.Exists(KnA.Core.Tools.ComponentManager.VenvPython(q.Store.DataDirectory)),
        PaddleOcr = KnA.Core.Ocr.PaddleOcr.Locate(q.Store.DataDirectory) is not null && KnA.Core.Ocr.PaddleOcr.ModelsInstalled(q.Store.DataDirectory),
        Rigaya = KnA.Core.Queue.JobRunner.RigayaFor(q.Tools).Keys.Select(k => k.ToString()).ToList(),
    };

    /// <summary>Settings as sent to browsers: the LLM API key and the Subsonic passwords never leave the server.</summary>
    public static System.Text.Json.Nodes.JsonNode? PublicSettings(AppSettings s, System.Text.Json.JsonSerializerOptions o)
    {
        var node = System.Text.Json.JsonSerializer.SerializeToNode(s, o);
        if (node?["ai"] is System.Text.Json.Nodes.JsonObject ai)
        {
            ai.Remove("apiKey");
            ai["hasApiKey"] = s.Ai.HasApiKey;
        }
        // Subsonic libraries carry their passwords: they go through /api/subsonic, without them.
        if (node is System.Text.Json.Nodes.JsonObject root) { root.Remove("subsonic"); root.Remove("subsonicRules"); root.Remove("musicPresets"); root.Remove("arr"); root.Remove("acoustIdUserKey"); root.Remove("acoustIdClientKey"); }
        return node;
    }
}
