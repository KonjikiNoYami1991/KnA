using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>What the editors need to show for a job: the effective track plan and the validation result.</summary>
public sealed record JobAnalysis(
    MediaInfo Source,
    IReadOnlyDictionary<string, MediaInfo> External,
    IReadOnlyList<TrackPlan> Tracks,
    bool TracksAreDefault,
    IReadOnlyList<ValidationIssue> Issues,
    string Container,
    IReadOnlyList<string> AllowedContainers,
    string HdrSummary,
    string? CommandLine,
    TimeSpan OutputDuration)
{
    /// <summary>Where each step of a NVEncC / QSVEncC / VCEEncC encode runs (GPU / CPU) and why; null otherwise.</summary>
    public GpuPipeline? Gpu { get; init; }
    /// <summary>The picture chain as a VapourSynth script, each step marked with where it runs (editor, Filters tab).</summary>
    public string? Script { get; init; }
    /// <summary>Which HDR metadata is kept and how (one line each), empty for SDR.</summary>
    public IReadOnlyList<string> HdrDetails { get; init; } = [];
}

/// <summary>
/// The encoding queue, shared by the desktop app and the web server.
/// Thread-safe; events are raised on background threads (front-ends marshal them to their UI thread).
/// The queue is saved to disk and restored at the next start.
/// </summary>
public sealed class QueueService : IDisposable, IQueueEngine
{
    private readonly List<QueueJob> _jobs = [];
    private readonly object _lock = new();
    private readonly SemaphoreSlim _probeGate = new(2);
    private readonly Timer _saveTimer;
    private CancellationTokenSource? _runCts;
    private volatile CancellationTokenSource? _jobCts;
    private ProcessGroup? _processes;
    private Task? _runTask;
    private volatile bool _running;
    private volatile bool _held;
    /// <summary>The job KnA itself interrupted by closing: saved as waiting, not as stopped by the person.</summary>
    private volatile QueueJob? _interrupted;
    private readonly object _saveLock = new();

    public SettingsStore Store { get; }
    public AppSettings Settings { get; private set; }
    public FfmpegTools? Tools { get; private set; }

    /// <summary>
    /// The client of a Subsonic library for a job (by the job and the account's id; null when the account or its
    /// password is gone): given by the app (keychain) or the server (each account's own libraries).
    /// </summary>
    public Func<QueueJob, string, Music.SubsonicClient?>? SubsonicClients { get; set; }

    /// <summary>A library's music folder for writing back (mounted, or over SFTP / SMB with its password); null: the job's own.</summary>
    public Func<QueueJob, string, Music.ISubsonicFolder?>? SubsonicFolders { get; set; }
    /// <summary>AcoustID for a job's automatic tags (the job owner's user key), null when not set up.</summary>
    public Func<QueueJob, Music.FingerprintSource?>? Fingerprints { get; set; }
    public PresetStore Presets { get; }
    public PreviewService Preview { get; }
    public ComponentManager Components { get; }

    public bool IsRunning => _running;
    public bool IsPaused { get; private set; }
    /// <summary>The person stopped the queue (or left it paused when KnA was closed): nothing starts it again by itself after a restart.</summary>
    public bool IsHeld => _held;
    /// <summary>Unfinished watch folder jobs of the saved queue whose source could not be reached at this start (a share not mounted yet).</summary>
    internal IReadOnlyList<WatchedSource?> Unreachable { get; private set; } = [];
    public QueueJob? CurrentJob { get; private set; }

    /// <summary>A job was added, removed, or changed state/progress.</summary>
    public event Action<QueueJob>? JobChanged;
    public event Action<Guid>? JobRemoved;
    /// <summary>Running/paused state or the job list changed.</summary>
    public event Action? QueueChanged;
    /// <summary>The whole queue finished (not raised when stopped by the user).</summary>
    public event Action<PostQueueAction>? QueueCompleted;

    public QueueService(SettingsStore store, bool restoreQueue = true)
    {
        Store = store;
        Settings = store.Load();
        WorkFolders.Location = Settings.WorkLocation;
        store.CleanTemp();
        ChunkedEncoder.CleanOld(store);
        RefreshTools();
        Presets = new PresetStore(store.DataDirectory);
        Preview = new PreviewService(this);
        Components = new ComponentManager(store.DataDirectory) { FfmpegChannel = Settings.FfmpegChannel, AiSettings = () => Settings.Ai };
        Components.LlmPulled = (name, vision) =>
        {
            var ai = Settings.Ai;
            if (vision && string.IsNullOrWhiteSpace(ai.VisionModel)) Settings.Ai = ai with { VisionModel = name };
            else if (!vision && string.IsNullOrWhiteSpace(ai.Model)) Settings.Ai = ai with { Model = name };
            else return;
            SaveSettings();
        };
        _saveTimer = new Timer(_ => SaveQueue(), null, Timeout.Infinite, Timeout.Infinite);
        JobChanged += _ => ScheduleSave();
        QueueChanged += ScheduleSave;
        JobRemoved += _ => ScheduleSave();
        if (restoreQueue && Settings.RestoreQueue) RestoreQueue();
    }

    public IReadOnlyList<QueueJob> Jobs { get { lock (_lock) return [.. _jobs]; } }

    public QueueJob? Find(Guid id) { lock (_lock) return _jobs.FirstOrDefault(j => j.Id == id); }

    public FfmpegTools? RefreshTools()
    {
        Tools = FfmpegLocator.Locate(Settings.FfmpegPath, Store.DataDirectory, Settings.ToolPaths);
        // GPU first: what "Auto" can pick.
        RigayaEncoders.Installed = JobRunner.RigayaFor(Tools).Keys.ToList();
        RigayaEncoders.HostCapabilities = Settings.Capabilities;
        MachineProfiles.Measured = Settings.ProfileSpeeds is { } speeds && speeds.Parts == MachineFingerprint.Parts() ? speeds : null;
        // Which catalogue filters the VapourSynth here can run (editors), read in the background.
        var vspipe = Tools?.VsPipe;
        _ = Task.Run(() => VapourSynthRuntime.ProbeAsync(vspipe, Store.TempDirectory));
        if (Settings.Capabilities?.Main is { } main)
            Media.Discs.DiscSource.Support = new Media.Discs.DiscSupport(main.HasBluray, main.HasDvdVideo);
        return Tools;
    }

    /// <summary>Programs whose parameters can be set by hand, for the parameter editors.</summary>
    public static class ParameterTools
    {
        public const string Video = "video", Audio = "audio", Fdkaac = "fdkaac", Qaac = "qaac", Subtitles = "subtitles", Muxer = "muxer";
        /// <summary>rigaya's GPU filters (--vpp-*) of the encoder chosen for the job.</summary>
        public const string Vpp = "vpp";
        /// <summary>The FFmpeg filters that run on the GPU of the job's encoder (each one an "option").</summary>
        public const string GpuFilters = "gpufilters";
        /// <summary>Prefix: "audio:libopus", "audio:fdkaac", "subtitle:ass", "filter:scale_cuda".</summary>
        public const string AudioEncoder = "audio:", SubtitleEncoder = "subtitle:", Filter = "filter:";
    }

    /// <summary>
    /// Every option of the program that will run for <paramref name="tool"/> with these settings, read from its help:
    /// the video encoder (FFmpeg encoder or NVEncC/QSVEncC/VCEEncC), the FFmpeg audio encoder, fdkaac, qaac, the
    /// subtitle encoder, the muxer. Returns the program's name too ("libx265", "NVEncC"…).
    /// </summary>
    public async Task<(string Program, IReadOnlyList<ToolOption> Options)> ParameterOptionsAsync(string tool, JobSettings s, CancellationToken ct = default)
    {
        var t = Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        if (tool.StartsWith(ParameterTools.AudioEncoder, StringComparison.Ordinal))
        {
            var enc = tool[ParameterTools.AudioEncoder.Length..];
            if (enc == AudioEncoderSet.Fdkaac) return t.Fdkaac is { } f ? ("fdkaac", await ToolHelp.ProgramAsync(f, ct)) : ("fdkaac", []);
            if (enc == AudioEncoderSet.Qaac) return t.Qaac is { } q ? ("qaac", await ToolHelp.ProgramAsync(q, ct)) : ("qaac", []);
            return (enc, (await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, enc, 'A', ct)).Where(o => o.Name is not ("-b" or "-ac" or "-ar" or "-q" or "-threads")).ToList());
        }
        if (tool.StartsWith(ParameterTools.SubtitleEncoder, StringComparison.Ordinal))
        {
            var enc = tool[ParameterTools.SubtitleEncoder.Length..];
            return (enc, await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, enc, 'S', ct));
        }
        if (tool.StartsWith(ParameterTools.Filter, StringComparison.Ordinal))
        {
            var name = tool[ParameterTools.Filter.Length..];
            return (name, await ToolHelp.FfmpegFilterAsync(t.Ffmpeg, name, ct));
        }
        switch (tool)
        {
            case ParameterTools.Vpp when RigayaEncoders.Wanted(s) && JobRunner.RigayaFor(t).GetValueOrDefault(s.Backend) is { } vexe:
                return (RigayaEncoders.DisplayName(s.Backend), (await ToolHelp.ProgramAsync(vexe, ct)).Where(o => o.Name.StartsWith("--vpp-", StringComparison.Ordinal)).ToList());
            case ParameterTools.Vpp: return (RigayaEncoders.DisplayName(s.Backend), []);
            case ParameterTools.GpuFilters:
            {
                var b = s.EffectiveBackend;
                var filters = (await ToolHelp.FfmpegFiltersAsync(t.Ffmpeg, ct)).Where(f => VideoEncoders.IsGpuFilter(f.Name, b))
                    .Select(f => new ToolOption(f.Name, null, f.Description, [])).ToList();
                return (b.Display(), filters);
            }
            case ParameterTools.Video when RigayaEncoders.Wanted(s) && JobRunner.RigayaFor(t).GetValueOrDefault(s.Backend) is { } exe:
                return (RigayaEncoders.DisplayName(s.Backend), (await ToolHelp.ProgramAsync(exe, ct)).Where(o => !RigayaEncoders.IsOwnedOption(o.Name)).ToList());
            case ParameterTools.Video:
            {
                var enc = Settings.Capabilities?.Resolve(s.EffectiveCodec, s.EffectiveBackend, s.EffectiveTenBit)?.Encoder
                          ?? VideoEncoders.EncoderName(s.EffectiveCodec, s.EffectiveBackend) ?? "libx264";
                return (enc, (await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, enc, 'V', ct)).Where(o => !VideoEncoders.IsOwnedOption(o.Name)).ToList());
            }
            case ParameterTools.Audio:
            {
                var set = JobRunner.AudioEncodersFor(Settings.Capabilities, t);
                var codec = s.AudioCodec is AudioCodec.Auto or AudioCodec.Copy ? AudioCodec.Aac : s.AudioCodec;
                var enc = set.Best(codec) is { } b && !b.StartsWith("fdkaac", StringComparison.Ordinal) && b != AudioEncoderSet.Qaac ? b : "aac";
                return (enc, await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, enc, 'A', ct));
            }
            case ParameterTools.Fdkaac when t.Fdkaac is { } fdk: return ("fdkaac", await ToolHelp.ProgramAsync(fdk, ct));
            case ParameterTools.Qaac when t.Qaac is { } qaac: return ("qaac", await ToolHelp.ProgramAsync(qaac, ct));
            case ParameterTools.Subtitles:
            {
                var enc = s.EffectiveContainer is "mp4" or "mov" ? "mov_text" : s.EffectiveContainer == "webm" ? "webvtt" : "ass";
                return (enc, await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, enc, 'S', ct));
            }
            case ParameterTools.Muxer:
            {
                var mux = s.EffectiveContainer switch { "mkv" => "matroska", "ts" => "mpegts", var c => c };
                return (mux, await ToolHelp.FfmpegMuxerAsync(t.Ffmpeg, mux, ct));
            }
            default: return (tool, []);
        }
    }

    /// <summary>Open OCR editor sessions (web editor), by id.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, Ocr.OcrSession> OcrSessions { get; } = new();

    /// <summary>
    /// OCR of one picture subtitle track of a job into an SRT file (Subtitle Edit's "OCR → save"), outside the
    /// queue. <paramref name="srtPath"/> null = next to the source, "name.lang.srt".
    /// </summary>
    public async Task<Ocr.OcrResult> OcrTrackAsync(QueueJob job, string file, int stream, string? language, string? srtPath,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var tools = Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        var tesseract = Ocr.SubtitleOcr.LocateTesseract(Store.DataDirectory) ?? "";
        srtPath ??= Path.Combine(Path.GetDirectoryName(job.SourcePath) ?? ".",
            Path.GetFileNameWithoutExtension(job.SourcePath) + (language is { Length: > 0 } l ? "." + l : "") + (stream > 0 ? "." + stream.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + ".srt");
        var work = Path.Combine(Store.TempDirectory, "ocr-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        var media = file == job.SourcePath ? job.Media : job.ExternalMedia.GetValueOrDefault(file);
        var codec = media?.Subtitles.FirstOrDefault(x => x.Index == stream)?.CodecName;
        try { return await Ocr.SubtitleOcr.RecognizeAsync(tools.Ffmpeg, tesseract, Store.DataDirectory, file, stream, language, srtPath, work, progress, null, ct, codec, Settings.Ocr with { Language = null }); }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    /// <summary>What a maximum file size leaves for each stream of <paramref name="job"/> with these settings and edits.</summary>
    public SizeBudget? SizeBudget(QueueJob job, JobSettings settings, JobEdit? edit = null)
    {
        if (job.Media is null) return null;
        var ctx = JobRunner.BuildContext(job, Settings, Tools) with { Settings = settings };
        if (edit is not null) ctx = ctx with { Edit = edit };
        return SizePlanner.For(ctx);
    }

    public void SaveSettings(AppSettings? settings = null)
    {
        if (settings is not null) Settings = settings;
        Components.FfmpegChannel = Settings.FfmpegChannel is "master" ? "master" : "release";
        WorkFolders.Location = Settings.WorkLocation;
        Store.Save(Settings);
    }

    public async Task<FfmpegCapabilities?> DetectHardwareAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        if (RefreshTools() is not { } tools) return null;
        var caps = await HardwareDetector.DetectAsync(tools.Ffmpeg, Settings.CustomFfmpegBuilds.Select(ResolveFfmpegExe).ToList(),
            Settings.VaapiDevice, log, ct);
        caps = await RigayaTenBit.CompleteAsync(caps, tools, JobRunner.RigayaFor(tools), log, ct);
        caps = caps with { Fingerprint = CurrentFingerprint(tools) };
        Settings.Capabilities = caps;
        RigayaEncoders.HostCapabilities = caps;
        SaveSettings();
        RefreshTools();
        return caps;
    }

    /// <summary>The compatibility test has ended: the speeds and the quality it measured fit the quality profiles. Nothing else is taken from it.</summary>
    public bool KeepProfileSpeeds(IReadOnlyList<CheckResult> results)
    {
        if (MachineProfiles.From(results) is not { Count: > 0 } measured) return false;
        MachineProfiles.Measured = Settings.ProfileSpeeds = MachineProfiles.Merge(Settings.ProfileSpeeds, measured, MachineFingerprint.Parts(), MachineProfiles.QualityFrom(results));
        SaveSettings();
        return true;
    }

    private string CurrentFingerprint(FfmpegTools? tools) =>
        MachineFingerprint.Compute(tools, Settings.CustomFfmpegBuilds.Select(ResolveFfmpegExe));

    /// <summary>
    /// Why the hardware test must run again by itself (never run, an older format, or the GPUs, their drivers or the
    /// encoder programs changed since it ran), or null when the stored result still describes this machine.
    /// </summary>
    public string? HardwareTestNeeded()
    {
        if (Tools is null) return null;
        if (Settings.Capabilities is not { IsCurrent: true } caps) return L.T("first start");
        return caps.Fingerprint != CurrentFingerprint(Tools) ? L.T("the GPU, its driver or the encoder programs changed") : null;
    }

    /// <summary>A custom build may be given as the folder that contains ffmpeg.</summary>
    public static string ResolveFfmpegExe(string path) =>
        Directory.Exists(path) ? Path.Combine(path, FfmpegLocator.ExeName("ffmpeg")) : path;

    // ---------------------------------------------------------------- adding / editing

    public IReadOnlyList<QueueJob> AddPaths(IEnumerable<string> paths, JobSettings settings, IEnumerable<string>? folderExtensions = null) =>
        AddPaths(paths, settings, folderExtensions, null);

    /// <summary>
    /// Adds files, folders (recursive) and discs; <paramref name="edit"/> is the starting edit of every new job (e.g. its
    /// output folder); <paramref name="forClient"/>: a desktop app in client mode collects the results (see <see cref="QueueJob.ForClient"/>).
    /// </summary>
    public IReadOnlyList<QueueJob> AddPaths(IEnumerable<string> paths, JobSettings settings, IEnumerable<string>? folderExtensions, JobEdit? edit, Guid? owner = null,
        bool forClient = false, bool returnPieces = false, WatchedSource? watched = null)
    {
        var exts = (folderExtensions ?? Settings.FolderExtensions).Select(e => e.ToLowerInvariant()).ToHashSet();
        var files = new List<string>();
        foreach (var raw in paths)
        {
            var path = raw.Trim().Trim('"');
            if (string.IsNullOrEmpty(path)) continue;
            try
            {
                if (Media.Discs.DiscSource.IsTitlePath(path))
                {
                    if (Media.Discs.DiscSource.Exists(path)) files.Add(path);
                }
                else if (Media.Discs.DiscSource.Detect(path) is { } disc)
                {
                    files.AddRange(DiscTitles(disc));
                }
                else if (Directory.Exists(path))
                {
                    // Blu-ray / DVD folders and images inside the tree become titles; their .m2ts/.VOB files are not added one by one.
                    var discs = Media.Discs.DiscSource.FindDiscs(path);
                    files.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                        .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        .Where(f => !IsOwnOutput(f) && !f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                        .Where(f => !Media.Discs.DiscSource.IsInsideDiscStructure(f))
                        .Order(StringComparer.OrdinalIgnoreCase));
                    foreach (var d in discs) files.AddRange(DiscTitles(d));
                }
                else if (File.Exists(path) && MediaExtensions.IsVideo(path) && !Music.SacdImage.IsSacd(path))
                {
                    files.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable folder: skip */ }
        }

        var added = new List<QueueJob>();
        lock (_lock)
        {
            foreach (var f in files)
            {
                var job = new QueueJob { SourcePath = Media.Discs.DiscSource.IsTitlePath(f) ? f : Path.GetFullPath(f), Settings = settings, Owner = owner, ForClient = forClient, ReturnPieces = returnPieces, Watched = watched };
                if (edit is not null) job.Edit = edit;
                _jobs.Add(job);
                added.Add(job);
            }
        }
        foreach (var j in added)
        {
            JobChanged?.Invoke(j);
            _ = ProbeInBackgroundAsync(j);
        }
        if (added.Count > 0) QueueChanged?.Invoke();
        return added;
    }

    /// <summary>
    /// Queues music: one job per album found among the paths (files dropped together from one folder, a folder,
    /// a whole discography; CD1 / CD2 folders stay one album). Albums already waiting with these settings are not
    /// queued twice. <paramref name="picked"/>: see <see cref="Music.MusicLibrary.KeepPicked"/>.
    /// </summary>
    public IReadOnlyList<QueueJob> AddMusic(IEnumerable<string> paths, Music.MusicSettings settings, Guid? owner = null, bool forClient = false,
        IReadOnlyDictionary<string, List<int>>? picked = null)
    {
        var added = new List<QueueJob>();
        lock (_lock)
        {
            foreach (var (root, files) in Music.MusicLibrary.Albums(paths))
            {
                var waiting = _jobs.FirstOrDefault(j => j.Music is { } m && j.Status is JobStatus.Ready or JobStatus.Running or JobStatus.Paused
                                                        && m.Root == root && j.Owner == owner
                                                        && m.Settings == settings);
                bool Queued(string f)
                {
                    var there = waiting.Music!.Tracks.Where(t => t.Source == f || t.Cue?.Sheet == f).ToList();
                    // of a CUE album maybe only other tracks are waiting
                    return there.Count > 0 && (picked?.GetValueOrDefault(f) is not { } n || n.All(x => there.Any(t => t.Cue is null || t.Cue.Number == x)));
                }
                var fresh = waiting is null ? files : files.Where(f => !Queued(f)).ToList();
                if (fresh.Count == 0) continue;
                var job = new QueueJob { SourcePath = root, Music = Music.MusicLibrary.Create(root, fresh, settings), Owner = owner, ForClient = forClient };
                Music.MusicLibrary.KeepPicked(job.Music, picked);
                _jobs.Add(job);
                added.Add(job);
            }
        }
        foreach (var j in added)
        {
            JobChanged?.Invoke(j);
            _ = ProbeInBackgroundAsync(j);
        }
        if (added.Count > 0) QueueChanged?.Invoke();
        return added;
    }

    /// <summary>
    /// Music jobs of a Subsonic library (see <see cref="Music.SubsonicImport"/>), queued as they are. Those with a
    /// <see cref="Music.MusicSubsonicSource.ClientFolder"/> wait for their desktop app when they are done.
    /// </summary>
    public IReadOnlyList<QueueJob> AddSubsonic(IEnumerable<Music.MusicJob> jobs, Guid? owner = null)
    {
        var added = jobs.Where(m => m.Tracks.Count > 0)
            .Select(m => new QueueJob { SourcePath = m.Root, Music = m, Owner = owner, ForClient = m.Subsonic?.ClientFolder is not null }).ToList();
        foreach (var j in added) j.AdviseMusic();
        lock (_lock) _jobs.AddRange(added);
        foreach (var j in added) JobChanged?.Invoke(j);
        if (added.Count > 0) QueueChanged?.Invoke();
        return added;
    }

    /// <summary>Title paths to queue for a disc (every episode-length title, or the main one).</summary>
    private IEnumerable<string> DiscTitles(Media.Discs.Disc disc) =>
        Task.Run(() => Media.Discs.DiscSource.TitlePathsAsync(disc, Tools?.Ffprobe, Settings.DiscAllTitles)).GetAwaiter().GetResult();

    /// <summary>Files written by KnA itself ("Name [Profile …].ext") are skipped when importing folders.</summary>
    public static bool IsOwnOutput(string file)
    {
        // working files of KnA next to the sources (segments, pieces, extracted tracks) are never sources
        var sep = Path.DirectorySeparatorChar;
        if (file.Contains(sep + WorkFolders.FolderName + sep, StringComparison.OrdinalIgnoreCase)
            || file.Contains('/' + WorkFolders.FolderName + '/', StringComparison.OrdinalIgnoreCase)) return true;
        var n = Path.GetFileNameWithoutExtension(file);
        return n.EndsWith(']') && n.Contains(" [", StringComparison.Ordinal)
               && Profiles.All.Any(p => n.Contains("[" + p.EnglishName, StringComparison.Ordinal) || n.Contains("[" + p.Name, StringComparison.Ordinal));
    }

    private async Task ProbeInBackgroundAsync(QueueJob job)
    {
        if (Tools is not { } tools) return;
        if (job.Music is { } music)
        {
            await ProbeMusicAsync(job, music, tools);
            return;
        }
        await _probeGate.WaitAsync();
        try
        {
            var media = await MediaProber.For(tools).ProbeAsync(job.SourcePath);
            // Interlaced, telecined or progressive: a few seconds analysed, so "Deinterlace: automatic" does the right thing.
            await ScanDetector.ApplyAsync(tools.Ffmpeg, media);
            // Black bars over the whole film (keyframes at many points): cut by themselves, shown in Filters → Crop.
            await CropDetector.ApplyAsync(tools.Ffmpeg, media);
            job.Media = media;
            job.ProbeError = null;
        }
        catch (Exception ex)
        {
            job.ProbeError = ex.Message;
        }
        finally
        {
            _probeGate.Release();
        }
        Probed(job);
        if (Find(job.Id) is not null) ApplyQuickFit(job);
    }

    /// <summary>
    /// The analysis of a job ended. Removed meanwhile, it must not come back into the lists that follow the events:
    /// nothing is said, or the removal is said again when it happened at this very moment.
    /// </summary>
    private void Probed(QueueJob job)
    {
        if (Find(job.Id) is null) return;
        JobChanged?.Invoke(job);
        if (Find(job.Id) is null) JobRemoved?.Invoke(job.Id);
    }

    /// <summary>Each track's format and length, for the queue (the job probes them again when it runs).</summary>
    private async Task ProbeMusicAsync(QueueJob job, Music.MusicJob music, FfmpegTools tools)
    {
        await _probeGate.WaitAsync();
        try
        {
            foreach (var t in music.Tracks.Where(t => (t.Summary is null || (t.Origin is null && t.Sacd is null && !t.IsFinished)) && (t.Remote is null || File.Exists(t.Source))))
            {
                try
                {
                    var src = await Music.MusicProbe.ProbeAsync(tools.Ffprobe, t.Source);
                    // A damaged or empty file can still name a codec: without a sample rate it is not playable audio.
                    if (src.SampleRate <= 0) { t.Message ??= L.T("Unreadable: no playable audio in this file."); continue; }
                    t.Origin = src.Origin;
                    if (t.Summary is not null) continue;   // a queue saved before KnA kept the origin
                    t.Summary = src.Summary;
                    t.DurationSeconds = src.Duration.TotalSeconds;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException) { t.Message ??= ex.Message.Split('\n')[0]; }
            }
        }
        finally { _probeGate.Release(); }
        job.AdviseMusic();
        Probed(job);
    }

    /// <summary>
    /// Quick mode with a size limit: checks that the file's length fits (see <see cref="QuickFit"/>) and lowers the
    /// resolution or cuts the file into parts, saying so on the job. Parts already cut are only checked.
    /// </summary>
    public void ApplyQuickFit(QueueJob job)
    {
        if (job.IsMusic) return;
        if (job.Settings.Quick is null || job.Media is not { } media || job.Status != JobStatus.Ready || job == CurrentJob) return;
        var s = job.Settings;
        double audio;
        try
        {
            var encoders = JobRunner.AudioEncodersFor(Settings.Capabilities, Tools);
            var all = new Dictionary<string, MediaInfo>(job.ExternalMedia) { [media.Path] = media };
            audio = SizePlanner.AudioKbps(job.Edit.Tracks ?? TrackPlanner.Default(media, s), all, s, s.EffectiveContainer, encoders).Sum();
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { audio = 128; }
        var fit = QuickFit.Assess(s, media, job.Edit, audio);
        if (fit.Kind == QuickFitKind.Split && job.Edit.PartLabel is null && !job.Edit.IsTrimmed)
        {
            SplitEvenly(job, fit);
            return;
        }
        if (fit.Kind == QuickFitKind.Split)   // a part, or a trimmed job: never cut twice
            fit = fit with { Kind = QuickFitKind.TooLong, Message = QuickFit.Assess(s with { Quick = s.Quick with { Split = false } }, media, job.Edit, audio).Message };
        if (fit.Kind != QuickFitKind.Fits && s.Resolution != fit.Height && fit.Height > 0) job.Settings = s with { Resolution = fit.Height };
        job.Message = fit.Message.Length > 0 ? fit.Message : null;
        JobChanged?.Invoke(job);
    }

    /// <summary>Cuts a quick-mode job into equal parts placed one after the other ("part 1 of 3"…), each with the note.</summary>
    private void SplitEvenly(QueueJob j, QuickFitResult fit)
    {
        var result = new List<QueueJob>();
        double total = j.Media!.Duration.TotalSeconds;
        lock (_lock)
        {
            int at = _jobs.IndexOf(j);
            if (at < 0) return;
            for (int i = 0; i < fit.Parts; i++)
            {
                double start = total * i / fit.Parts, end = i == fit.Parts - 1 ? total : total * (i + 1) / fit.Parts;
                var edit = j.Edit with
                {
                    TrimStart = start > 0.0005 ? start : null,
                    TrimEnd = i == fit.Parts - 1 ? null : end,
                    PartLabel = L.T("part {0} of {1}", i + 1, fit.Parts),
                    Tracks = j.Edit.Tracks?.ToList(),
                    ExternalFiles = [.. j.Edit.ExternalFiles],
                    Chapters = j.Edit.Chapters?.ToList(),
                };
                var settings = j.Settings with { Resolution = fit.Height };
                if (i == 0)
                {
                    j.Edit = edit;
                    j.Settings = settings;
                    j.Message = fit.Message;
                    result.Add(j);
                    continue;
                }
                var copy = new QueueJob { SourcePath = j.SourcePath, Settings = settings, Edit = edit, Media = j.Media, Owner = j.Owner, ForClient = j.ForClient, ReturnPieces = j.ReturnPieces, Watched = j.Watched };
                copy.Message = fit.Message;
                foreach (var (k, v) in j.ExternalMedia) copy.ExternalMedia[k] = v;
                _jobs.Insert(at + i, copy);
                result.Add(copy);
            }
        }
        foreach (var x in result) JobChanged?.Invoke(x);
        QueueChanged?.Invoke();
    }

    public void Remove(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        List<QueueJob> removed;
        lock (_lock)
        {
            removed = _jobs.Where(j => set.Contains(j.Id) && j != CurrentJob).ToList();
            foreach (var j in removed) _jobs.Remove(j);
            // A part or title removed before it was converted: only the original has it, so the watch folder leaves it alone.
            foreach (var w in removed.Where(j => j.Status is not (JobStatus.Done or JobStatus.Warning)).Select(j => j.Watched).OfType<WatchedSource>())
                foreach (var j in _jobs.Where(j => j.Watched == w)) j.Watched = null;
        }
        foreach (var j in removed)
        {
            Preview.Forget(j.Id);
            WorkFolders.Forget(j, Store);   // its resumable pieces and segments are no longer needed
            if (j.Music is { Subsonic: not null } m) Music.MusicRunner.ForgetDownloads(m, Store);
            JobRemoved?.Invoke(j.Id);
        }
        if (removed.Count > 0) QueueChanged?.Invoke();
    }

    public void RemoveByStatus(params JobStatus[] statuses) =>
        Remove(Jobs.Where(j => statuses.Contains(j.Status)).Select(j => j.Id));

    public void UpdateSettings(IEnumerable<Guid> ids, Func<JobSettings, JobSettings> update)
    {
        foreach (var id in ids)
        {
            if (Find(id) is not { } j || j == CurrentJob || j.IsMusic) continue;
            j.Settings = update(j.Settings);
            if (j.Status != JobStatus.Running) j.ResetForRun();
            JobChanged?.Invoke(j);
            ApplyQuickFit(j);
        }
    }

    /// <summary>New settings for music jobs (not the one converting): they start again from the first track.</summary>
    public void UpdateMusic(IEnumerable<Guid> ids, Music.MusicSettings settings)
    {
        foreach (var id in ids)
        {
            if (Find(id) is not { Music: { } m } j || j == CurrentJob) continue;
            m.Settings = settings;
            m.FollowSacdArea();
            m.Reset();
            j.ResetForRun();
            j.AdviseMusic();
            JobChanged?.Invoke(j);
        }
        ScheduleSave();
    }

    /// <summary>Replaces the per-file edits (trim, external files, track plan). External files are probed.</summary>
    public async Task<JobAnalysis> SetEditAsync(Guid id, JobEdit edit, CancellationToken ct = default, JobSettings? settings = null)
    {
        var j = Find(id) ?? throw new KeyNotFoundException();
        if (j == CurrentJob) throw new InvalidOperationException(L.T("The file is being processed."));
        j.Edit = edit;
        if (settings is not null) j.Settings = settings;
        if (j.Status != JobStatus.Ready) j.ResetForRun();
        var analysis = await AnalyzeAsync(j, ct);
        JobChanged?.Invoke(j);
        return analysis;
    }

    /// <summary>
    /// Adds external files to a job and switches them on: audio and fonts are included, a subtitle is burned
    /// when the job burns subtitles (replacing the automatic choice), kept as a track otherwise.
    /// </summary>
    public async Task<JobAnalysis> AttachExternalsAsync(Guid id, IReadOnlyList<string> files, CancellationToken ct = default)
    {
        var j = Find(id) ?? throw new KeyNotFoundException();
        var newFiles = files.Where(f => f != j.SourcePath && !j.Edit.ExternalFiles.Contains(f)).ToList();
        if (newFiles.Count == 0) return await AnalyzeAsync(j, ct);
        var withFiles = j.Edit with { ExternalFiles = [.. j.Edit.ExternalFiles, .. newFiles] };
        var a = await SetEditAsync(id, withFiles, ct);
        bool burn = j.Settings.EffectiveSubtitles == SubtitleMode.Hardsub && j.Settings.ProfileDefinition.UsesVideoFilters;
        var newSub = burn ? a.Tracks.FirstOrDefault(t => newFiles.Contains(t.File) && t.Kind == "subtitle") : null;
        var tracks = a.Tracks.Select(t =>
        {
            if (newSub is not null && t.Kind == "subtitle") t = t with { Burn = t == newSub, Include = t != newSub && t.Include };
            if (!newFiles.Contains(t.File) || t == newSub) return t;
            return t.Kind is "audio" or "attachment" or "subtitle" ? t with { Include = true } : t;
        }).ToList();
        return await SetEditAsync(id, withFiles with { Tracks = tracks }, ct);
    }

    /// <summary>
    /// Turns a job with several cut segments into one job per segment (same settings, tracks and chapters),
    /// placed right after it in the queue; each output name gets "part N". Returns the jobs, the original first.
    /// </summary>
    public IReadOnlyList<QueueJob> SplitSegments(Guid id)
    {
        var j = Find(id) ?? throw new KeyNotFoundException();
        if (j == CurrentJob) throw new InvalidOperationException(L.T("The file is being processed."));
        var parts = j.Edit.KeptParts(j.Media?.Duration.TotalSeconds ?? 0);
        if (parts.Count < 2) return [j];
        var result = new List<QueueJob>();
        lock (_lock)
        {
            int at = _jobs.IndexOf(j);
            for (int i = 0; i < parts.Count; i++)
            {
                var (start, end) = parts[i];
                var edit = j.Edit with
                {
                    Segments = null,
                    TrimStart = start > 0.0005 ? start : null,
                    TrimEnd = end,
                    PartLabel = L.T("part {0}", i + 1),
                    Tracks = j.Edit.Tracks?.ToList(),
                    ExternalFiles = [.. j.Edit.ExternalFiles],
                    Chapters = j.Edit.Chapters?.ToList(),
                };
                if (i == 0)
                {
                    j.Edit = edit;
                    if (j.Status != JobStatus.Ready) j.ResetForRun();
                    result.Add(j);
                    continue;
                }
                var copy = new QueueJob { SourcePath = j.SourcePath, Settings = j.Settings, Edit = edit, Media = j.Media, Owner = j.Owner, ForClient = j.ForClient, ReturnPieces = j.ReturnPieces, Watched = j.Watched };
                foreach (var (k, v) in j.ExternalMedia) copy.ExternalMedia[k] = v;
                _jobs.Insert(at + i, copy);
                result.Add(copy);
            }
        }
        foreach (var x in result) JobChanged?.Invoke(x);
        QueueChanged?.Invoke();
        return result;
    }

    /// <summary>Probes the files (when needed) and returns the effective plan, validation and command.</summary>
    public async Task<JobAnalysis> AnalyzeAsync(QueueJob j, CancellationToken ct = default)
    {
        if (j.IsMusic) throw new InvalidOperationException(L.T("A music job has no video editor: its settings are in the music panel."));
        var tools = Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        var prober = MediaProber.For(tools);
        j.Media ??= await prober.ProbeAsync(j.SourcePath, ct);
        JobRunner.EnsureFrameserverScript(j, Store, Settings);
        foreach (var gone in j.ExternalMedia.Keys.Except(j.Edit.ExternalFiles).Where(k => j.Edit.Tracks?.All(t => t.File != k) ?? true).ToList())
            j.ExternalMedia.Remove(gone);
        await JobRunner.ProbeExternalsAsync(j, prober, ct);

        var edit = j.Edit;
        bool isDefault = edit.Tracks is null;
        var tracks = edit.Tracks is { } custom
            // The plan follows the script: its video in place of the file's, or the file's back when no script is used.
            ? TrackPlanner.Complete(EditorModel.ScriptTracks(j, j.Settings, custom, automatic: false), j.Media)
            : TrackPlanner.Default(j.Media, j.Settings, frameserver: JobRunner.FrameserverMedia(j));
        // Offer the streams of external files that are not in the plan yet.
        var extra = edit.ExternalFiles.Where(f => tracks.All(t => t.File != f))
            .SelectMany(f => TrackPlanner.ForExternal(f, j.ExternalMedia.GetValueOrDefault(f), include: false));
        tracks = [.. tracks, .. extra];

        var p = j.Settings.ProfileDefinition;
        var ctx = JobRunner.BuildContext(j, Settings, tools, Store.DataDirectory) with { Edit = edit with { Tracks = tracks } };
        if (p.IsDemux)
        {
            var d = DemuxBuilder.Build(j.Media, j.Settings, edit with { Tracks = tracks }, ctx.Options, forcedFolder: Path.Combine(j.Folder, "(demux)"), chaptersFile: ctx.ChaptersFile);
            j.Issues = d.Issues;
            return new JobAnalysis(j.Media, j.ExternalMedia, tracks, isDefault, d.Issues, "", [], "", d.Plan.CommandLine(tools.Ffmpeg), j.Media.Duration);
        }
        if (p.IsKeyframes)
            return new JobAnalysis(j.Media, j.ExternalMedia, tracks, isDefault, [], "txt", [], "", null, j.Media.Duration);

        var compiled = CommandBuilder.Compile(ctx with { ForcedOutputPath = Path.Combine(j.Folder, "(output)." + j.Settings.EffectiveContainer) });
        j.Issues = j.WithReaderIssue(compiled.Issues);
        j.HdrSummary = compiled.Hdr.Summary;
        return new JobAnalysis(j.Media, j.ExternalMedia, tracks, isDefault, j.Issues, compiled.Container,
            Containers.AllowedFor(j.Settings, tracks, new Dictionary<string, MediaInfo>(j.ExternalMedia) { [j.SourcePath] = j.Media },
                JobRunner.AudioEncodersFor(Settings.Capabilities, tools)), compiled.Hdr.Summary,
            RigayaCommand(compiled, ctx.Options, tools) ?? (compiled.Plan.Arguments.Count > 0 ? compiled.Plan.CommandLine(tools.Ffmpeg) : null), compiled.OutputDuration)
        { Gpu = compiled.Gpu, HdrDetails = compiled.Hdr.Details, Script = j.ScriptNote is { } note && compiled.Script is { } sct ? "# " + note + "\n" + sct : compiled.Script };
    }

    /// <summary>The commands a rigaya encode really runs: the encoder (GPU reader or FFmpeg pipe), then FFmpeg for the rest.</summary>
    private static string? RigayaCommand(CompiledJob c, BuildOptions o, FfmpegTools tools)
    {
        if (c.Rigaya is not { } r) return null;
        var exe = o.RigayaEncoders.GetValueOrDefault(r.Backend) ?? RigayaEncoders.DisplayName(r.Backend);
        var video = r.NativeArgs is { } n
            ? new EncodePlan(n, "video.mkv").CommandLine(exe)
            : "ffmpeg … -f yuv4mpegpipe - | " + new EncodePlan(RigayaEncoders.PipeArgs(r.EncoderArgs, "video.mkv"), "video.mkv").CommandLine(exe)
              + "\n# " + L.T(r.CardDecodes ? "The GPU decodes, FFmpeg filters on the CPU because of: {0}" : "FFmpeg decodes and filters on the CPU because of: {0}", r.PipeReason ?? "");
        return video + "\n\n# " + L.T("Audio, subtitles and the final file (FFmpeg, video copied):") + "\n" + c.Plan.CommandLine(tools.Ffmpeg);
    }

    /// <summary>Marks finished/failed/stopped jobs as ready again.</summary>
    public void Reset(IEnumerable<Guid> ids)
    {
        foreach (var id in ids)
            if (Find(id) is { } j && j != CurrentJob && j.Status != JobStatus.Ready)
            {
                j.Music?.Reset();
                j.ResetForRun();
                j.AdviseMusic();
                JobChanged?.Invoke(j);
            }
    }

    /// <summary>
    /// Moves a job <paramref name="delta"/> places; with <paramref name="among"/>, the places counted are those of the
    /// matching jobs only (a web user moves their job past their own, whatever other accounts queued in between).
    /// </summary>
    void IQueueEngine.Move(Guid id, int delta) => Move(id, delta);

    public void Move(Guid id, int delta, Func<QueueJob, bool>? among = null)
    {
        lock (_lock)
        {
            int i = _jobs.FindIndex(j => j.Id == id);
            if (i < 0) return;
            var places = Enumerable.Range(0, _jobs.Count).Where(x => x == i || among is null || among(_jobs[x])).ToList();
            int p = places.IndexOf(i);
            int k = places[Math.Clamp(p + delta, 0, places.Count - 1)];
            if (i == k) return;
            var j = _jobs[i];
            _jobs.RemoveAt(i);
            _jobs.Insert(k, j);
        }
        QueueChanged?.Invoke();
    }

    // ---------------------------------------------------------------- running

    /// <summary>
    /// Starts the queue. Stopped jobs continue (segmented and resumable encodes pick up where they were, without
    /// asking): all of them, or with <paramref name="resume"/> only the matching ones (a web user's own), also while
    /// the queue is already running.
    /// </summary>
    public void Start(Func<QueueJob, bool>? resume = null)
    {
        if (IsRunning && resume is null) return;
        if (!IsRunning && RefreshTools() is null) throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        List<QueueJob> stopped;
        lock (_lock) stopped = _jobs.Where(j => j.Status == JobStatus.Stopped && (resume is null || resume(j))).ToList();
        foreach (var j in stopped)
        {
            j.ResetForRun();
            JobChanged?.Invoke(j);
        }
        lock (_lock)   // with the end of the queue (RunLoopAsync): a job added before this is never left waiting
        {
            if (IsRunning) return;
            _runCts = new CancellationTokenSource();
            _processes = new ProcessGroup();
            IsPaused = false;
            _held = false;
            _running = true;
        }
        var ct = _runCts.Token;
        _runTask = Task.Run(() => RunLoopAsync(ct));
        QueueChanged?.Invoke();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        bool completed = false;
        void Ended()
        {
            CurrentJob = null;
            IsPaused = false;
            _running = false;
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                QueueJob? next;
                lock (_lock)
                {
                    next = _jobs.FirstOrDefault(j => j.Status == JobStatus.Ready);
                    if (next is null) { completed = true; Ended(); break; }   // from here a Start is a new run
                }
                CurrentJob = next;
                QueueChanged?.Invoke();
                var ctx = new RunnerContext(Tools!, Settings, Store, _processes!, j => JobChanged?.Invoke(j), SubsonicClients, SubsonicFolders, Fingerprints);
                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _jobCts = jobCts;
                try { await JobRunner.RunAsync(next, ctx, jobCts.Token); }
                catch (Exception ex)
                {
                    // JobRunner handles its own errors; this is the last safety net so the queue never dies.
                    Store.WriteCrashLog(ex, "queue");
                    next.Status = JobStatus.Error;
                    next.Message = ex.Message;
                    next.Causes = KnownCauses.Of(JobStatus.Error, ex.Message, "", ex, next.SourcePath);
                    JobChanged?.Invoke(next);
                }
                finally { _jobCts = null; }
                if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(Settings.AfterJobCommand))
                {
                    var cmd = QueueEvents.Expand(Settings.AfterJobCommand, next);
                    var (exit, output) = await QueueEvents.RunAsync(cmd, next.Folder, ct: ct);
                    next.AppendLog($"After-job command (exit {exit}): {cmd}" + (output.Length > 0 ? "\n" + output : ""));
                    JobChanged?.Invoke(next);
                }
            }
        }
        finally
        {
            if (!completed) Ended();
            QueueChanged?.Invoke();
            if (completed && !string.IsNullOrWhiteSpace(Settings.AfterQueueCommand))
            {
                List<QueueJob> all;
                lock (_lock) all = [.. _jobs];
                var cmd = QueueEvents.Expand(Settings.AfterQueueCommand, null,
                    all.Count(j => j.Status is JobStatus.Done or JobStatus.Warning), all.Count(j => j.Status == JobStatus.Error));
                var (exit, output) = await QueueEvents.RunAsync(cmd);
                Store.WriteEventLog($"After-queue command (exit {exit}): {cmd}" + (output.Length > 0 ? "\n" + output : ""));
            }
            if (completed) QueueCompleted?.Invoke(Settings.PostAction);
        }
    }

    /// <param name="closing">KnA is closing, the person did not ask to stop: the file at work is saved as waiting.</param>
    public async Task StopAsync(bool closing = false)
    {
        if (closing) Closing(); else if (IsRunning) _held = true;
        _runCts?.Cancel();
        _processes?.KillAll();
        if (_runTask is { } t) await t.ConfigureAwait(false);
    }

    private void Closing()
    {
        if (IsPaused) _held = true;
        if (!_held && CurrentJob is { Status: not JobStatus.Stopped } current) _interrupted ??= current;
    }

    /// <summary>A service changed the job (its message, its log): shown and saved.</summary>
    internal void Changed(QueueJob job) => JobChanged?.Invoke(job);

    /// <summary>
    /// Stops only the matching jobs (a web user's own) while the queue goes on with the others: the running one, if it
    /// matches, is stopped (and resumes from where it was at the next start); the waiting ones are marked stopped.
    /// </summary>
    public void StopJobs(Func<QueueJob, bool> which)
    {
        List<QueueJob> waiting;
        lock (_lock) waiting = _jobs.Where(j => j.Status == JobStatus.Ready && j != CurrentJob && which(j)).ToList();
        foreach (var j in waiting)
        {
            j.Status = JobStatus.Stopped;
            j.Message = L.T("Stopped by user.");
            JobChanged?.Invoke(j);
        }
        if (CurrentJob is { } current && which(current))
        {
            try { _jobCts?.Cancel(); } catch (ObjectDisposedException) { }   // finished meanwhile
            _processes?.KillAll();
            if (IsPaused) { IsPaused = false; QueueChanged?.Invoke(); }
        }
    }

    public void Pause()
    {
        if (!IsRunning || IsPaused) return;
        _processes?.Pause();
        IsPaused = true;
        if (CurrentJob is { } j) { j.Status = JobStatus.Paused; JobChanged?.Invoke(j); }
        QueueChanged?.Invoke();
    }

    public void Resume()
    {
        if (!IsPaused) return;
        _processes?.Resume();
        IsPaused = false;
        if (CurrentJob is { } j) { j.Status = JobStatus.Running; JobChanged?.Invoke(j); }
        QueueChanged?.Invoke();
    }

    /// <summary>
    /// Client mode, a server without room for the result: the file is finished here from the video the server encoded
    /// (<see cref="QueueJob.Received"/>) and this computer's own source. Not a job of this queue: it runs at once.
    /// </summary>
    public async Task FinishReceivedAsync(QueueJob job, Action<QueueJob> changed, CancellationToken ct)
    {
        if (Tools is null && RefreshTools() is null) throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        await JobRunner.RunAsync(job, new RunnerContext(Tools!, Settings, Store, new ProcessGroup(), changed), ct);
    }

    /// <summary>Command preview for a job without running it.</summary>
    public async Task<string> PreviewCommandAsync(QueueJob job)
    {
        if (job.Music is { } m)
            return L.T("{0} tracks → {1}. Each track's FFmpeg command is in the log once the album runs.", m.Tracks.Count, m.Settings.Label);
        if (Tools is null) return L.T("FFmpeg was not found. Configure it in Settings.");
        var a = await AnalyzeAsync(job);
        var text = a.CommandLine ?? (job.Settings.ProfileDefinition.IsKeyframes
            ? (Tools.Scxvid is null ? "ffmpeg … -vf select='gt(scene,0.3)' (scene detection)" : "ffmpeg … -f yuv4mpegpipe - | scxvid keyframes.txt")
            : "");
        if (a.Issues.Count > 0) text += "\n\n" + string.Join("\n", a.Issues.Select(i => (i.IsError ? "✖ " : "⚠ ") + i.Message));
        return text;
    }

    // ---------------------------------------------------------------- persistence

    // Held: the person had stopped or paused the queue this job waited in.
    // Id, FinishedAt and ForClient: a desktop app in client mode finds its results again after a restart of the server.
    private sealed record SavedJob(string SourcePath, JobSettings Settings, JobEdit Edit, JobStatus Status, string? OutputPath, string? Message, Guid? Owner = null,
        Guid? Id = null, DateTimeOffset? FinishedAt = null, bool ForClient = false, Music.MusicJob? Music = null,
        bool ReturnPieces = false, WatchedSource? Watched = null, bool Held = false, bool LostSomething = false, SizeFix? SizeFix = null,
        IReadOnlyList<string>? Causes = null);

    private string QueuePath => Path.Combine(Store.DataDirectory, "queue.json");

    private void ScheduleSave() => _saveTimer.Change(1000, Timeout.Infinite);

    public void SaveQueue()
    {
        try
        {
            // One at a time: the timer's save and one asked for now would fight over the same file.
            lock (_saveLock)
            {
                bool held = _held || IsPaused;
                var data = Jobs.Select(j =>
                {
                    bool cut = j == _interrupted && j.Status == JobStatus.Stopped;
                    return new SavedJob(j.SourcePath, j.Settings, j.Edit,
                        cut || j.Status is JobStatus.Running or JobStatus.Paused ? JobStatus.Ready : j.Status, j.OutputPath, cut ? null : j.Message, j.Owner,
                        j.Id, j.FinishedAt, j.ForClient, j.Music, j.ReturnPieces, j.Watched, held, j.LostSomething, j.SizeFix, j.Causes.Count > 0 ? j.Causes : null);
                }).ToList();
                var tmp = QueuePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data, SettingsStore.Json));
                File.Move(tmp, QueuePath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void RestoreQueue()
    {
        try
        {
            if (!File.Exists(QueuePath)) return;
            var saved = JsonSerializer.Deserialize<List<SavedJob>>(File.ReadAllText(QueuePath), SettingsStore.Json) ?? [];
            static bool Finished(SavedJob s) => s.Status is JobStatus.Done or JobStatus.Warning;
            // A finished film whose source is still to be put away stays, reachable or not: its watch folder does it when it can.
            var there = saved.ToLookup(s => s.Watched is not null && Finished(s)
                || (s.Music is not null ? Directory.Exists(s.SourcePath) || File.Exists(s.SourcePath) : KnA.Core.Media.Discs.DiscSource.Exists(s.SourcePath)));
            Unreachable = [.. there[false].Select(s => s.Watched).OfType<WatchedSource>().Distinct()];
            _held = saved.Any(s => s.Held);
            lock (_lock)
            {
                foreach (var s in there[true])
                {
                    var j = new QueueJob
                    {
                        Id = s.Id is { } id && _jobs.All(o => o.Id != id) ? id : Guid.NewGuid(),
                        SourcePath = s.SourcePath, Settings = s.Settings, Edit = s.Edit ?? new JobEdit(), Owner = s.Owner, ForClient = s.ForClient, Music = s.Music, ReturnPieces = s.ReturnPieces, Watched = Unreachable.Contains(s.Watched) ? null : s.Watched,   // queued again as a whole when it is back
                    };
                    j.Status = s.Status;
                    j.FinishedAt = s.FinishedAt;
                    j.LostSomething = s.LostSomething;
                    j.SizeFix = s.SizeFix;
                    j.OutputPath = s.OutputPath;
                    j.Message = s.Message;
                    j.Causes = s.Causes ?? (s.Music is null ? KnownCauses.Of(s.Status, s.Message, "", null, s.SourcePath, s.OutputPath) : []);
                    _jobs.Add(j);
                }
            }
            foreach (var j in Jobs) _ = ProbeInBackgroundAsync(j);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            try { File.Move(QueuePath, QueuePath + ".broken", overwrite: true); } catch (IOException) { }
        }
    }

    public void Dispose()
    {
        Closing();
        _runCts?.Cancel();
        _processes?.KillAll();
        _saveTimer.Dispose();
        SaveQueue();
        _runCts?.Dispose();
        _probeGate.Dispose();
    }
}
