using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

public enum CheckState { Ok, Warning, Failed, Skipped }

/// <summary>One line of the hardware check's report; <see cref="Log"/> (commands, errors) follows at the end of the file.</summary>
public sealed record CheckResult(string Area, string Name, CheckState State, string Detail, double Seconds,
    [property: System.Text.Json.Serialization.JsonIgnore] string? Log = null)
{
    public CheckTopic Topic { get; init; }
    public EncoderBackend? Backend { get; init; }
    public VideoCodec? Codec { get; init; }
    /// <summary>Measured speed (topic Speed), at 1080p unless <see cref="Uhd"/>.</summary>
    public double? Fps { get; init; }
    /// <summary>The card or processor behind <see cref="Backend"/>, by its own name.</summary>
    public string? Device { get; init; }
    /// <summary>Bits per colour the encoder was tried at.</summary>
    public int? Bits { get; init; }
    /// <summary>What the person can do about it.</summary>
    public string? Advice { get; init; }
    /// <summary>The speed is that of a 4K film.</summary>
    public bool Uhd { get; init; }
    /// <summary>The speed is that of a quality profile (<see cref="MachineProfiles"/>).</summary>
    public string? Profile { get; init; }
    /// <summary>What the encoder made of the quality clip (<see cref="EncoderQuality"/>).</summary>
    public ProfileQuality? Quality { get; init; }
}

/// <summary>
/// Proves on the real machine what no test server can (docs/TODO.md, point 5): the GPU encoders, their filters, HDR10+ and
/// Dolby Vision, the quality measure, and whole jobs from the source to the checked result (HardwareCheckFlows.cs). One command,
/// no file needed: the clips are made here, encoded by the same queue as the app's, and every output is opened again and checked. The result is one text file to send back, without names or
/// paths of the user; it starts with a plain answer for whoever wonders whether KnA suits the device (<see cref="CheckVerdict"/>).
/// Works in a data folder of its own: settings, presets and queue of the app are not touched.
/// </summary>
public sealed partial class HardwareCheck : IDisposable
{
    private const int Rate = 24, HdrSeconds = 6, ShotFrames = Rate, SdrSeconds = 8, Bar = 140;
    /// <summary>First frame kept by the trimmed HDR encode, and the brightness written in the metadata of each shot / frame.</summary>
    private const int TrimFrame = 2 * Rate, MaxPqBase = 2200, MaxPqStep = 150, AverageBase = 1000;

    internal const string WorkPrefix = "hardware-check-";

    private readonly string _dir;
    private readonly QueueService _queue;
    private readonly TextWriter _out;
    private readonly string _reportPath;
    private readonly List<CheckResult> _results = [];
    private readonly StringBuilder _machine = new();
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private readonly Action<CheckEvent>? _events;
    private readonly string? _outputFolder;
    private bool _finished;

    public IReadOnlyList<CheckResult> Results => _results;
    public string ReportPath => _reportPath;

    public HardwareCheck(SettingsStore user, string reportFolder, TextWriter output, Action<CheckEvent>? events = null)
    {
        _events = events;
        _out = output;
        Directory.CreateDirectory(reportFolder);
        _reportPath = Path.Combine(reportFolder, $"KnA-hardware-{DateTime.Now:yyyyMMdd-HHmm}.txt");
        _dir = Path.Combine(user.TempDirectory, WorkPrefix + Guid.NewGuid().ToString("N")[..8]);
        var mine = user.Load();
        _outputFolder = mine.OutputDirectory;
        var tools = FfmpegLocator.Locate(mine.FfmpegPath, user.DataDirectory, mine.ToolPaths);
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        var paths = new Dictionary<string, string>(mine.ToolPaths);
        void Tool(string id, string? path) { if (path is not null) paths[id] = path; }
        Tool(ToolIds.Ffprobe, tools?.Ffprobe);
        Tool(ToolIds.DoviTool, tools?.DoviTool);
        Tool(ToolIds.Hdr10PlusTool, tools?.Hdr10PlusTool);
        Tool(ToolIds.VsPipe, tools?.VsPipe);
        Tool(ToolIds.NvencC, tools?.NvencC);
        Tool(ToolIds.QsvencC, tools?.QsvencC);
        Tool(ToolIds.VceencC, tools?.VceencC);
        Tool(ToolIds.Mkvmerge, tools?.Mkvmerge);
        Tool(ToolIds.Fdkaac, tools?.Fdkaac);
        store.Save(new AppSettings
        {
            Language = mine.Language, FfmpegPath = tools?.Ffmpeg, ToolPaths = paths, CustomFfmpegBuilds = mine.CustomFfmpegBuilds,
            VaapiDevice = mine.VaapiDevice, Priority = ProcessPriority.Normal,
        });
        // Tesseract is looked for in the data folder, which here is the check's: the person's own copy is named (own process).
        var ocr = Ocr.SubtitleOcr.Folder(user.DataDirectory);
        if (Directory.Exists(ocr) && Ocr.SubtitleOcr.LocateTesseract(user.DataDirectory) is { } tesseract)
        {
            Environment.SetEnvironmentVariable("KNA_TESSERACT", tesseract);
            if (AppEnv.Get("TESSDATA_PREFIX") is null) Environment.SetEnvironmentVariable("KNA_TESSDATA_PREFIX", Ocr.SubtitleOcr.ModelFolder(user.DataDirectory));
        }
        _queue = new QueueService(store, restoreQueue: false);
    }

    public CheckVerdict Verdict => CheckVerdict.From(_results);

    /// <summary>
    /// Runs the checks. <paramref name="only"/>: one encoder; null = every GPU encoder that works here (the CPU when none
    /// does). <paramref name="full"/>: also what only the developers read (every filter preset, every command).
    /// </summary>
    public async Task RunAsync(EncoderBackend? only, IReadOnlyList<string> films, CancellationToken ct, bool full = true)
    {
        _events?.Invoke(new CheckEvent("report", _reportPath));
        await RunChecksAsync(only, films, full, ct);
        _finished = true;
        File.WriteAllText(_reportPath, Clean(Report()));
        _events?.Invoke(new CheckEvent("done", Verdict: Verdict));
    }

    private async Task RunChecksAsync(EncoderBackend? only, IReadOnlyList<string> films, bool full, CancellationToken ct)
    {
        Stage(L.T("Programs and graphics card"));
        _nvidiaSmi = await ComponentNames.NvidiaSmiAsync(ct);
        await DescribeMachineAsync(ct);
        if (_queue.Tools is not { } tools)
        {
            Add(new CheckResult(L.T("Programs"), "FFmpeg", CheckState.Failed, L.T("FFmpeg was not found. Configure it in Settings."), 0) { Topic = CheckTopic.Programs });
            return;
        }
        await CheckProgramsAsync(tools, ct);
        await StepAsync(L.T("Hardware"), L.T("Encoders found"), async () =>
        {
            await _queue.DetectHardwareAsync(null, ct);
            return Detected();
        }, ct, new CheckTag(CheckTopic.Hardware));
        if (_queue.Settings.Capabilities is not { } caps) return;
        List<EncoderBackend> backends = only is { } one ? [one]
            : new[] { EncoderBackend.Nvenc, EncoderBackend.Qsv, EncoderBackend.Amf, EncoderBackend.VideoToolbox }.Where(b => caps.IsUsable(VideoCodec.H264, b, false)).ToList();
        // Linux without the makers' own runtimes (AMD above all): VA-API is what KnA encodes with there, also next to another
        // maker's card (integrated + dedicated). Not next to Quick Sync: that would be the same Intel card twice.
        if (only is null && !backends.Contains(EncoderBackend.Qsv) && caps.IsUsable(VideoCodec.H264, EncoderBackend.Vaapi, false)) backends.Add(EncoderBackend.Vaapi);
        // A card none of whose encoders answers has its column in the comparison too.
        if (only is null)
            foreach (var (b, why) in BrokenBackends(MachineFingerprint.Makers(), caps, OperatingSystem.IsLinux()))
                Add(new CheckResult(L.T("Hardware"), ComponentName(b) ?? b.Display(), CheckState.Skipped, L.T("its video encoder does not answer") + (why is null ? "" : $" ({why})"), 0) { Topic = CheckTopic.Hardware, Backend = b });
        if (backends.Count == 0) backends = [EncoderBackend.Software];

        _processorAlone = backends is [EncoderBackend.Software];

        // What the processor alone does, next to the graphics card.
        bool processorToo = only is null && !backends.Contains(EncoderBackend.Software);
        // Two that could be compared; with one there is nothing to ask.
        List<EncoderBackend> rivals = [.. backends.Where(b => Comparable(b, caps)), .. processorToo && Comparable(EncoderBackend.Software, caps) ? new[] { EncoderBackend.Software } : []];
        _stages = 5 + backends.Count + (processorToo ? 1 : 0) + (rivals.Count > 1 ? 1 : 0) + (full ? 1 : 0);

        Stage(L.T("Health of the computer"));
        await HealthChecksAsync(caps, ct);

        Stage(L.T("Test clips"));
        string? sdr = null, interlaced = null, hdr = null;
        await StepAsync(L.T("Test clips"), "SDR", async () => { sdr = await SdrClipAsync(tools, ct); interlaced = await InterlacedClipAsync(tools, ct); return (CheckState.Ok, "1080p"); }, ct, new CheckTag(CheckTopic.Convert));
        await StepAsync(L.T("Test clips"), "Dolby Vision + HDR10+", async () =>
        {
            var clip = await HdrClipAsync(tools, ct);
            // The sample itself first: a wrong clip must not be blamed on an encoder.
            var r = await VerifyHdrAsync(tools, clip, HdrSeconds * Rate, 0, true, true, ct);
            if (r.State == CheckState.Ok) hdr = clip;
            return (r.State, r.Detail);
        }, ct, new CheckTag(CheckTopic.Hdr));

        foreach (var b in backends)
        {
            ct.ThrowIfCancellationRequested();
            Stage(b.Display());
            if (sdr is not null) await SdrChecksAsync(b, caps, sdr, interlaced!, full, ct);
            if (hdr is not null) await HdrChecksAsync(tools, b, caps, hdr, full, ct);
            if (sdr is not null) await SpeedAsync(tools, b, caps, sdr, ct);
            if (full && RigayaEncoders.ToolId(b) is not null && sdr is not null) await RigayaChecksAsync(tools, b, sdr, interlaced!, ct);
            foreach (var film in films) await FilmChecksAsync(b, caps, film, ct);
        }
        Stage(L.T("Videos of every kind"));
        await SourceChecksAsync(tools, full ? backends : backends[..1], caps, ct);
        Stage(L.T("Whole jobs"));
        await FlowChecksAsync(tools, backends[0], only, caps, sdr, full, ct);
        if (processorToo) Stage(L.T("Processor"));
        if (processorToo && sdr is not null)
        {
            await SpeedAsync(tools, EncoderBackend.Software, caps, sdr, ct);
            // What it does alone, next to the cards; a processor that would take minutes for these seconds is not kept busy.
            if (_results.LastOrDefault(r => r is { Topic: CheckTopic.Speed, Backend: EncoderBackend.Software, Uhd: false })?.Fps >= LeastProcessorFps)
            {
                await SdrChecksAsync(EncoderBackend.Software, caps, sdr, interlaced!, false, ct);
                if (hdr is not null) await HdrChecksAsync(tools, EncoderBackend.Software, caps, hdr, false, ct);
            }
        }
        AmfDriver();
        if (rivals.Count > 1)
        {
            Stage(L.T("Quality at the same file size"));
            await QualityChecksAsync(tools, rivals, caps, ct);
        }
        if (!full) return;
        Stage(L.T("Technical details"));
        foreach (var b in RigayaEncoders.Installed.Except(backends))
            if (sdr is not null) await SyntaxCheckAsync(tools, b, sdr, ct);
        foreach (var b in VideoEncoders.AllBackends) await FfmpegSyntaxCheckAsync(tools, b, ct);
        if (sdr is not null) await GpuPluginChecksAsync(caps, sdr, ct);
    }

    private int _stage, _stages;

    /// <summary>The next part of the test begins; how many there are is known once the encoders are.</summary>
    private void Stage(string name) => _events?.Invoke(new CheckEvent("stage", name) { Stage = ++_stage, Stages = _stages });

    // ---------------------------------------------------------------- the machine

    private async Task DescribeMachineAsync(CancellationToken ct)
    {
        _machine.AppendLine($"KnA {AppUpdater.CurrentVersion}  ·  {RuntimeInformation.OSDescription}  ·  {RuntimeInformation.OSArchitecture} (KnA: {RuntimeInformation.ProcessArchitecture})  ·  {Environment.ProcessorCount} threads");
        _machine.AppendLine($"CPU: {MachineFingerprint.Cpu()} ({CpuFeatures.Description})  ·  RAM: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024):0} GB");
        foreach (var g in OperatingSystem.IsMacOS() ? await MacGpusAsync(ct) : MachineFingerprint.Gpus()) _machine.AppendLine("GPU: " + g);
        if (_queue.Tools is { } t)
        {
            var v = await ProcessRunner.RunAsync(t.Ffmpeg, ["-hide_banner", "-version"], timeout: TimeSpan.FromMinutes(1), ct: ct);
            _machine.AppendLine(v.StdOut.Split('\n')[0].Trim());
        }
        lock (_out) _out.WriteLine(Clean(_machine.ToString()));
    }

    /// <summary>macOS has no list to read: its own program tells the graphics cards (half a second, so only here).</summary>
    private static async Task<IReadOnlyList<string>> MacGpusAsync(CancellationToken ct)
    {
        try
        {
            var r = await ProcessRunner.RunAsync("/usr/sbin/system_profiler", ["SPDisplaysDataType", "-json"], timeout: TimeSpan.FromSeconds(30), ct: ct);
            if (r.ExitCode == 0 && ComponentNames.MacCards(r.StdOut) is { Count: > 0 } cards) return cards;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or TimeoutException) { }
        // No card in the list (a virtual Mac): Apple's chips hold it, and it has their name.
        return [MachineFingerprint.Cpu() is var cpu && cpu.StartsWith("Apple", StringComparison.Ordinal) ? cpu : "?"];
    }

    /// <summary>Every program of the package starts here (missing or broken ones are what a wrong package looks like).</summary>
    private async Task CheckProgramsAsync(FfmpegTools t, CancellationToken ct)
    {
        foreach (var p in ProgramCheck.List(t, _queue.Store.DataDirectory))
        {
            if (p.Path is null)
            {
                Add(new CheckResult(L.T("Programs"), p.Name, p.Expected ? CheckState.Failed : CheckState.Skipped, L.T("not in this package"), 0) { Topic = CheckTopic.Programs });
                continue;
            }
            var sw = Stopwatch.StartNew();
            var (ok, text) = await ProgramCheck.StartsAsync(p, ct);
            Add(new CheckResult(L.T("Programs"), p.Name, ok ? CheckState.Ok : CheckState.Failed, text, sw.Elapsed.TotalSeconds) { Topic = CheckTopic.Programs });
        }
    }

    private (CheckState, string) Detected()
    {
        var caps = _queue.Settings.Capabilities;
        if (caps is null) return (CheckState.Failed, "");
        var found = caps.Encoders.Where(e => e.Usable && e.Backend != EncoderBackend.Software).Select(e => e.Encoder + (e.Works10Bit ? " (10 bit)" : e.Rigaya10 is not null ? $" (10 bit: {RigayaEncoders.DisplayName(e.Backend)})" : "")).ToList();
        // A card of that maker is there but none of its encoders work: a driver problem, or ours.
        var broken = Broken(MachineFingerprint.Makers(), caps, OperatingSystem.IsLinux());
        var text = found.Count > 0 ? string.Join(", ", found) : L.T("no GPU encoder works here: the CPU is checked");
        return broken.Count > 0 ? (CheckState.Warning, text + " — " + string.Join("; ", broken)) : (CheckState.Ok, text);
    }

    /// <summary>The encoders that serve a maker's cards: on Linux Intel and AMD also encode through VA-API, which is enough.</summary>
    internal static IReadOnlyList<EncoderBackend> BackendsOf(GpuMaker maker, bool linux) => maker switch
    {
        GpuMaker.Nvidia => [EncoderBackend.Nvenc],
        GpuMaker.Intel => linux ? [EncoderBackend.Qsv, EncoderBackend.Vaapi] : [EncoderBackend.Qsv],
        _ => linux ? [EncoderBackend.Amf, EncoderBackend.Vaapi] : [EncoderBackend.Amf],
    };

    /// <summary>The makers whose card is in the machine while none of its encoders passed the test, with the first reason.</summary>
    internal static List<string> Broken(IEnumerable<GpuMaker> makers, FfmpegCapabilities caps, bool linux)
    {
        return BrokenBackends(makers, caps, linux).Select(b => $"{b.Backend.Display()}: {b.Error}").ToList();
    }

    internal static List<(EncoderBackend Backend, string? Error)> BrokenBackends(IEnumerable<GpuMaker> makers, FfmpegCapabilities caps, bool linux)
    {
        var broken = new List<(EncoderBackend, string?)>();
        foreach (var maker in makers.Order())
        {
            var backends = BackendsOf(maker, linux);
            if (caps.Encoders.Any(e => backends.Contains(e.Backend) && e.Usable)) continue;
            var why = caps.Encoders.Where(e => backends.Contains(e.Backend) && e.Error is not null).OrderByDescending(e => e.Compiled).FirstOrDefault();
            broken.Add((why?.Backend ?? backends[0], why?.Error));
        }
        return broken;
    }

    // ---------------------------------------------------------------- the clips

    private async Task FfmpegAsync(FfmpegTools t, IReadOnlyList<string> args, CancellationToken ct) => await ToolAsync(t.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args], ct);

    private async Task ToolAsync(string exe, IReadOnlyList<string> args, CancellationToken ct, int maxExit = 0)
    {
        var r = await ProcessRunner.RunAsync(exe, args, workingDirectory: _dir, timeout: TimeSpan.FromMinutes(10), ct: ct);
        if (r.ExitCode < 0 || r.ExitCode > maxExit) throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(exe)}: {(r.StdErr + "\n" + r.StdOut).Trim()}");
    }

    /// <summary>Moving detail plus light noise, a tone and a subtitle track.</summary>
    private async Task<string> SdrClipAsync(FfmpegTools t, CancellationToken ct)
    {
        var srt = Path.Combine(_dir, "s.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:00,000 --> 00:00:08,000\nKonjiki no Autoencoder\n", ct);
        var path = Path.Combine(_dir, "sdr.mkv");
        await FfmpegAsync(t, ["-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate={Rate}:duration={SdrSeconds}", "-f", "lavfi", "-i", $"sine=frequency=440:duration={SdrSeconds}", "-i", srt,
            "-map", "0", "-map", "1", "-map", "2", "-vf", "noise=alls=3:allf=t,format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", "16",
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-c:a", "aac", "-c:s", "srt", path], ct);
        return path;
    }

    private async Task<string> InterlacedClipAsync(FfmpegTools t, CancellationToken ct)
    {
        var path = Path.Combine(_dir, "interlaced.mkv");
        await FfmpegAsync(t, ["-f", "lavfi", "-i", "testsrc2=size=720x576:rate=50:duration=6", "-vf", "tinterlace=interleave_top,setfield=tff,format=yuv420p",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-flags", "+ildct+ilme", "-x264-params", "tff=1", path], ct);
        return path;
    }

    /// <summary>
    /// HDR10 with bars, Dolby Vision 8.1 and HDR10+ whose values change along the clip, so a wrong frame after a trim is
    /// seen: each second is a Dolby Vision shot with its own peak, each frame has its own HDR10+ average. Formats:
    /// dovi_tool docs/generator.md, hdr10plus_tool hdr10plus/src/metadata_json.rs.
    /// </summary>
    private async Task<string> HdrClipAsync(FfmpegTools t, CancellationToken ct)
    {
        if (t.DoviTool is not { } dovi || t.Hdr10PlusTool is not { } h10 || t.Mkvmerge is not { } mkvmerge)
            throw new InvalidOperationException(L.T("dovi_tool, hdr10plus_tool and mkvmerge are needed."));
        const int frames = HdrSeconds * Rate;
        var raw = Path.Combine(_dir, "hdr.hevc");
        await FfmpegAsync(t, ["-f", "lavfi", "-i", $"testsrc2=size=1920x{1080 - 2 * Bar}:rate={Rate}:duration={HdrSeconds}", "-vf", $"pad=1920:1080:0:{Bar},format=yuv420p10le",
            "-c:v", "libx265", "-preset", "ultrafast", "-crf", "18", "-x265-params",
            "log-level=error:hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400",
            "-f", "hevc", raw], ct);

        var shots = Enumerable.Range(0, HdrSeconds).Select(i => new
        {
            start = i * ShotFrames, duration = ShotFrames,
            metadata_blocks = new object[] { new { Level1 = new { min_pq = 0, max_pq = MaxPqBase + i * MaxPqStep, avg_pq = 1300 } } },
        });
        var config = Path.Combine(_dir, "dovi.json");
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
        {
            cm_version = "V40", profile = "8.1", length = frames,
            level5 = new { active_area_left_offset = 0, active_area_right_offset = 0, active_area_top_offset = Bar, active_area_bottom_offset = Bar },
            level6 = new { max_display_mastering_luminance = 1000, min_display_mastering_luminance = 1, max_content_light_level = 1000, max_frame_average_light_level = 400 },
            shots,
        }), ct);
        var rpu = Path.Combine(_dir, "dovi.bin");
        await ToolAsync(dovi, ["generate", "-j", config, "-o", rpu], ct);

        var json = Path.Combine(_dir, "hdr10plus-source.json");
        await File.WriteAllTextAsync(json, JsonSerializer.Serialize(new
        {
            JSONInfo = new { HDR10plusProfile = "A", Version = "1.0" },
            SceneInfo = Enumerable.Range(0, frames).Select(i => new
            {
                LuminanceParameters = new
                {
                    AverageRGB = AverageBase + i,
                    LuminanceDistributions = new { DistributionIndex = new[] { 1, 5, 10, 25, 50, 75, 90, 95, 99 }, DistributionValues = new[] { 3, 9000, 95, 300, 800, 1500, 3000, 5000, 8000 } },
                    MaxScl = new[] { 9000, 8800, 8600 },
                },
                NumberOfWindows = 1, TargetedSystemDisplayMaximumLuminance = 0,
                SceneFrameIndex = i, SceneId = 0, SequenceFrameIndex = i,
            }),
            SceneInfoSummary = new { SceneFirstFrameIndex = new[] { 0 }, SceneFrameNumbers = new[] { frames } },
            ToolInfo = new { Tool = "KnA", Version = "1" },
        }), ct);
        var withPlus = Path.Combine(_dir, "hdr.plus.hevc");
        await ToolAsync(h10, ["inject", "-i", raw, "-j", json, "-o", withPlus], ct);
        var withBoth = Path.Combine(_dir, "hdr.both.hevc");
        await ToolAsync(dovi, ["inject-rpu", "-i", withPlus, "--rpu-in", rpu, "-o", withBoth], ct);
        var path = Path.Combine(_dir, "hdr.mkv");
        await ToolAsync(mkvmerge, ["-q", "-o", path, "--default-duration", $"0:{Rate}fps", withBoth], ct, maxExit: 1);
        return path;
    }

    // ---------------------------------------------------------------- encodes through the queue

    private static JobSettings Settings(EncoderBackend b, VideoCodec codec, bool tenBit, EncoderProgram program) => new()
    {
        Profile = ProfileKind.UniversalMkv, Codec = codec, Backend = b, TenBit = tenBit, Resolution = 0, Subtitles = SubtitleMode.None,
        Encoder = new EncoderOverrides { Program = program }, VideoFilters = new VideoFilterSettings { AutoCrop = false },
    };

    /// <summary>The job in the queue, already analysed: as when a person presses Start.</summary>
    private async Task<QueueJob> AddAsync(string source, JobSettings s, JobEdit edit, CancellationToken ct, string name = "out")
    {
        var folder = Path.Combine(_dir, "out", name);
        Directory.CreateDirectory(folder);
        var job = _queue.AddPaths([source], s, null, edit with { OutputFolder = folder }).Single();
        for (int i = 0; i < 1200 && job.Media is null && job.ProbeError is null; i++) await Task.Delay(50, ct);
        // Quick mode checks the length against the destination right after the analysis; asked again, it answers the same.
        _queue.ApplyQuickFit(job);
        return job;
    }

    /// <summary>Completes when the queue has finished with the job, whatever its end; to be called before the queue starts.</summary>
    private async Task JobEndAsync(QueueJob job, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed() { if (!_queue.IsRunning && job.Status is not (JobStatus.Ready or JobStatus.Running)) done.TrySetResult(); }
        _queue.QueueChanged += Changed;
        try
        {
            // A clip of a few seconds: ten minutes mean that a driver or an encoder hangs.
            await done.Task.WaitAsync(TimeSpan.FromMinutes(10), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            await _queue.StopAsync();
            // The next Start would continue it, and hang again.
            _queue.Remove([job.Id]);
            throw;
        }
        finally { _queue.QueueChanged -= Changed; }
    }

    private async Task<QueueJob> EncodeAsync(string source, JobSettings s, JobEdit edit, string name, CancellationToken ct)
    {
        var job = await AddAsync(source, s, edit, ct, name);
        var end = JobEndAsync(job, ct);
        _queue.Start();
        await end;
        return job;
    }

    /// <summary>An encode and its checks as one line of the report; the job's log goes with it unless all is well.</summary>
    private Task JobAsync(string area, string name, string source, JobSettings s, JobEdit edit, bool native, Func<QueueJob, Task<(CheckState, string)>> verify, CancellationToken ct, CheckTag? tag = null) =>
        StepAsync(area, name, async () =>
        {
            var job = await EncodeAsync(source, s, edit, (_results.Count + 1).ToString(CultureInfo.InvariantCulture), ct);
            _lastLog = job.Log;
            _amf ??= ComponentHealth.ParseAmf(job.Log);
            if (job.Status is not (JobStatus.Done or JobStatus.Warning) || job.OutputPath is null) return (CheckState.Failed, job.Message ?? job.Status.ToString());
            var (state, detail) = await verify(job);
            // Encoded, but not by the path that should have: the GPU reader gave up and FFmpeg decoded instead.
            if (native && state == CheckState.Ok && (job.CommandLine ?? "").Contains(" | ", StringComparison.Ordinal))
                (state, detail) = (CheckState.Warning, detail + "; " + L.T("the encoder could not read the source itself, FFmpeg decoded it"));
            if (state == CheckState.Ok && job.Status == JobStatus.Warning) (state, detail) = (CheckState.Warning, detail + "; " + job.Message);
            return (state, detail);
        }, ct, tag);

    /// <summary>What a check says to a person (<see cref="CheckVerdict"/>); without it, a technical detail.</summary>
    private sealed record CheckTag(CheckTopic Topic, EncoderBackend? Backend = null, VideoCodec? Codec = null, bool Uhd = false, int? Bits = null, string? Profile = null);

    private string? _lastLog;
    private double? _lastFps;

    private async Task<(CheckState, string)> VerifyAsync(string file, VideoCodec codec, bool tenBit, int frames, int width, int height, CancellationToken ct)
    {
        var tools = _queue.Tools!;
        var v = (await new MediaProber(tools.Ffprobe).ProbeAsync(file, ct)).PrimaryVideo;
        if (v is null) return (CheckState.Failed, L.T("The file has no video."));
        int n = await FramesAsync(tools, file, ct);
        string want = codec switch { VideoCodec.H264 => "h264", VideoCodec.HEVC => "hevc", _ => "av1" };
        var wrong = new List<string>();
        if (v.CodecName != want) wrong.Add(want);
        if (v.BitDepth != (tenBit ? 10 : 8)) wrong.Add(tenBit ? "10 bit" : "8 bit");
        else if (tenBit && !RigayaTenBit.Is10Bit(v)) wrong.Add("Main 10");
        if (v.Width != width || v.Height != height) wrong.Add($"{width}x{height}");
        if (Math.Abs(n - frames) > 1) wrong.Add($"{frames} frames");
        // Decoded from start to end without an error: a file that only looks right is not enough. In the file's own time base:
        // the default, one unit per frame, rounds a source with gaps (files joined together) onto the same number twice.
        var d = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-map", "0:v:0", .. OwnTimes, "-f", "null", "-"], timeout: TimeSpan.FromMinutes(5), ct: ct);
        // FFmpeg says this of every MP4 with chapters it wrote itself; the chapters are read all the same.
        var errors = d.StdErr.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains("QT chapter track not found", StringComparison.Ordinal)).ToList();
        if (d.ExitCode != 0 || errors.Count > 0) wrong.Add(L.T("a clean decode") + " (" + errors.FirstOrDefault() + ")");
        var got = $"{v.CodecName}, {v.BitDepth} bit, {v.Width}x{v.Height}, {n} frames";
        return wrong.Count == 0 ? (CheckState.Ok, got) : (CheckState.Failed, L.T("{0}; expected: {1}", got, string.Join(", ", wrong)));
    }

    /// <summary>Each frame with its own time, not rounded (https://ffmpeg.org/ffmpeg.html, -enc_time_base): one really doubled is still an error.</summary>
    internal static readonly string[] OwnTimes = ["-fps_mode", "passthrough", "-enc_time_base", "demux"];

    private static async Task<int> FramesAsync(FfmpegTools t, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(t.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", file], timeout: TimeSpan.FromMinutes(5), ct: ct);
        return int.TryParse(r.StdOut.Trim().TrimEnd(','), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private async Task SdrChecksAsync(EncoderBackend b, FfmpegCapabilities caps, string sdr, string interlaced, bool full, CancellationToken ct)
    {
        var area = b.Display();
        const int frames = SdrSeconds * Rate;
        bool rigaya = RigayaEncoders.Installed.Contains(b);
        foreach (var codec in new[] { VideoCodec.H264, VideoCodec.HEVC, VideoCodec.AV1 })
        {
            // An encoder that works at 8 bit only is checked at 8 bit: it does encode this codec.
            if (TestDepth(caps, codec, b) is not { } ten)
            {
                Add(new CheckResult(area, codec.Display(), CheckState.Skipped, L.T("this GPU does not encode it"), 0) { Topic = CheckTopic.Convert, Backend = b, Codec = codec });
                continue;
            }
            // "Automatic", as the user leaves it: it must pick rigaya's encoder by itself.
            var auto = Settings(b, codec, ten, EncoderProgram.Auto);
            await JobAsync(area, $"{codec.Display()} · {L.T("Automatic")}", sdr, auto, new JobEdit(), rigaya, async job =>
            {
                var r = await VerifyAsync(job.OutputPath!, codec, ten, frames, 1920, 1080, ct);
                return rigaya && r.Item1 == CheckState.Ok && RigayaEncoders.Resolve(auto) != EncoderProgram.Rigaya
                    ? (CheckState.Warning, r.Item2 + "; " + L.T("{0} was not chosen", RigayaEncoders.DisplayName(b))) : r;
            }, ct, new CheckTag(CheckTopic.Convert, b, codec, Bits: ten ? 10 : 8));
            bool ffTen = ten && caps.Resolve(codec, b, true) is not null;
            if (rigaya && full)
                await JobAsync(area, $"{codec.Display()} · FFmpeg", sdr, Settings(b, codec, ffTen, EncoderProgram.FFmpeg), new JobEdit(), false,
                    job => VerifyAsync(job.OutputPath!, codec, ffTen, frames, 1920, 1080, ct), ct);
            if (!ffTen && VideoEncoders.Supports10Bit(codec, b)) await TenBitAsync(area, codec, b, caps, ct);
        }
        if (TestDepth(caps, VideoCodec.HEVC, b) is not { } deep) return;
        // KnA's own filters, a trim and burned subtitles in one encode: with rigaya's encoders all of it stays on the GPU.
        var busy = Settings(b, VideoCodec.HEVC, deep, EncoderProgram.Auto) with
        {
            Resolution = 720, Subtitles = SubtitleMode.Hardsub,
            VideoFilters = new VideoFilterSettings { AutoCrop = false, Denoise = FilterStrength.Light, Deband = FilterStrength.Light, Sharpen = FilterStrength.Light },
        };
        await JobAsync(area, L.T("Filters, resize, trim and burned subtitles"), sdr, busy, new JobEdit { TrimStart = 2, TrimEnd = 6 }, rigaya,
            job => VerifyAsync(job.OutputPath!, VideoCodec.HEVC, deep, 4 * Rate, 1280, 720, ct), ct, new CheckTag(CheckTopic.Filters, b));
        await JobAsync(area, L.T("Deinterlacing found by itself"), interlaced, Settings(b, VideoCodec.HEVC, deep, EncoderProgram.Auto), new JobEdit(), rigaya, async job =>
        {
            int n = await FramesAsync(_queue.Tools!, job.OutputPath!, ct);
            bool done = DeinterlaceOption().IsMatch(job.CommandLine ?? "");
            return (done && n is >= 148 and <= 302 ? CheckState.Ok : CheckState.Failed, $"{n} frames; " + (done ? DeinterlaceOption().Match(job.CommandLine!).Value : L.T("no deinterlacer in the command")));
        }, ct, new CheckTag(CheckTopic.Filters, b));
        // The quality measure: VMAF must be in the packaged FFmpeg.
        await StepAsync(area, L.T("Quality check (VMAF)"), async () =>
        {
            var s = Settings(b, VideoCodec.HEVC, deep, EncoderProgram.Auto);
            var job = _queue.Jobs.First(j => j.SourcePath == sdr && j.Media is not null);
            var q = await QualityCheck.RunAsync(_queue, job, s, new JobEdit(), samples: 2, sampleSeconds: 2, ct: ct);
            return (q.IsVmaf ? q.Score >= 80 ? CheckState.Ok : CheckState.Warning : CheckState.Failed, q.Describe());
        }, ct, new CheckTag(CheckTopic.Filters, b));
    }

    /// <summary>The depth a codec is checked at: 10 bit where the encoder has it (not H.264), else 8 bit; null = it does not encode it.</summary>
    internal static bool? TestDepth(FfmpegCapabilities caps, VideoCodec codec, EncoderBackend b) =>
        codec != VideoCodec.H264 && caps.IsUsable(codec, b, true) ? true : caps.IsUsable(codec, b, false) ? false : null;

    /// <summary>8 bit works, FFmpeg's 10 bit does not: its reason, and what rigaya's encoder makes on the same card, read back from the file.</summary>
    private Task TenBitAsync(string area, VideoCodec codec, EncoderBackend b, FfmpegCapabilities caps, CancellationToken ct) =>
        StepAsync(area, codec.Display() + " · 10 bit", async () =>
        {
            var why = caps.Find(codec, b)?.Error10 ?? "?";
            if (JobRunner.RigayaFor(_queue.Tools).GetValueOrDefault(b) is not { } exe) return (CheckState.Skipped, L.T("8 bit only here ({0})", why));
            var r = await RigayaTenBit.TestAsync(_queue.Tools!, exe, b, codec, caps, ct);
            _machine.AppendLine().AppendLine($"== {codec.Display()} 10 bit · {b.Display()}").AppendLine("FFmpeg: " + why).AppendLine(r.Log.Trim());
            var name = RigayaEncoders.DisplayName(b);
            return r.Mode is not null
                ? (CheckState.Ok, L.T("{0} makes it ({1}), FFmpeg does not ({2})", name, r.Found, why))
                : (CheckState.Skipped, L.T("8 bit only here ({0})", $"FFmpeg: {why}; {name}: {r.Found}"));
        }, ct, new CheckTag(CheckTopic.Technical, b, codec, Bits: 10));

    [GeneratedRegex(@"--vpp-(yadif|nnedi|decomb|afs|deinterlace)|bwdif\w*|yadif\w*|estdif|w3fdif|Bwdif|QTGMC|deinterlace", RegexOptions.IgnoreCase)]
    private static partial Regex DeinterlaceOption();

    // ---------------------------------------------------------------- how long a film takes

    /// <summary>Length of the 4K clip, and the least a device must be expected to do (from its 1080p speed) to be tried with it.</summary>
    private const int UhdSeconds = 2;
    private const double UhdLeastFps = 1;
    /// <summary>In Full HD, HEVC: under this the processor is only timed when a card does the work.</summary>
    private const double LeastProcessorFps = 5;

    private Task SpeedAsync(FfmpegTools t, EncoderBackend b, FfmpegCapabilities caps, string sdr, CancellationToken ct) => WatchedAsync(b, async () =>
    {
        await SpeedAsync(t, b, caps, L.T("Speed of a film at 1080p"), () => Task.FromResult(sdr), SdrSeconds, uhd: false, ct);
        var normal = _results[^1].Fps ?? 0;
        // A processor that would take minutes for two seconds of 4K is not kept busy: its time stays an estimate.
        if (normal / 4 >= UhdLeastFps)
            await SpeedAsync(t, b, caps, L.T("Speed of a film in 4K"), () => UhdClipAsync(t, ct), UhdSeconds, uhd: true, ct);
        // The quality profiles: on a card, or on a processor that works alone and would not be kept busy for minutes.
        if (normal < LeastProcessorFps || b == EncoderBackend.Software && !_processorAlone) return;
        foreach (var id in MachineProfiles.Ids)
            await SpeedAsync(t, b, caps, MachineProfiles.Name(id), () => b == EncoderBackend.Software ? ShortClipAsync(t, sdr, ct) : Task.FromResult(sdr),
                b == EncoderBackend.Software ? ShortSeconds : SdrSeconds, uhd: false, ct, id);
    }, ct);

    private const int ShortSeconds = 1;
    private bool _processorAlone;

    /// <summary>The beginning of the clip, for the slow steps of a processor.</summary>
    private async Task<string> ShortClipAsync(FfmpegTools t, string sdr, CancellationToken ct)
    {
        var path = Path.Combine(_dir, "short.mkv");
        if (!File.Exists(path))
            await FfmpegAsync(t, ["-i", sdr, "-t", ShortSeconds.ToString(CultureInfo.InvariantCulture), "-map", "0:v", "-map", "0:a", "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-c:a", "copy", path], ct);
        return path;
    }

    /// <summary>HEVC at 10 bit, as 4K films are: reading it is part of the work.</summary>
    private async Task<string> UhdClipAsync(FfmpegTools t, CancellationToken ct)
    {
        var path = Path.Combine(_dir, "uhd.mkv");
        if (!File.Exists(path))
            await FfmpegAsync(t, ["-f", "lavfi", "-i", $"testsrc2=size=3840x2160:rate={Rate}:duration={UhdSeconds}", "-f", "lavfi", "-i", $"sine=frequency=440:duration={UhdSeconds}",
                "-vf", "noise=alls=3:allf=t,format=yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "20", "-x265-params", "log-level=error",
                "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-c:a", "aac", path], ct);
        return path;
    }

    /// <summary>
    /// Frames per second of KnA's own encode (HEVC, or what this encoder has). Two lengths of the same clip: their
    /// difference leaves out the start of the programs, which weighs a lot on a clip of seconds and nothing on a film.
    /// </summary>
    private Task SpeedAsync(FfmpegTools t, EncoderBackend b, FfmpegCapabilities caps, string name, Func<Task<string>> source, int seconds, bool uhd, CancellationToken ct, string? profile = null) =>
        StepAsync(b.Display(), name, async () =>
        {
            var options = new[] { (Codec: VideoCodec.HEVC, Ten: true), (Codec: VideoCodec.HEVC, Ten: false), (Codec: VideoCodec.H264, Ten: false) }
                .Where(o => caps.IsUsable(o.Codec, b, o.Ten) && (profile is null || o.Codec == VideoCodec.HEVC)).ToList();
            if (options.Count == 0) return (CheckState.Skipped, L.T("this GPU does not encode it"));
            var (codec, ten) = options[0];
            var s = profile is null ? Settings(b, codec, ten, EncoderProgram.Auto)
                : MachineProfiles.Settings(profile, b, ten) with { Subtitles = SubtitleMode.None, VideoFilters = new VideoFilterSettings { AutoCrop = false } };
            var sample = await source();
            string? made = null;
            async Task<double> Time(string clip)
            {
                var job = await EncodeAsync(clip, s, new JobEdit(), "speed", ct);
                _lastLog = job.Log;
                if (job.Status is not (JobStatus.Done or JobStatus.Warning)) throw new InvalidOperationException(job.Message ?? job.Status.ToString());
                made = job.OutputPath;
                return (job.FinishedAt - job.StartedAt)?.TotalSeconds ?? throw new InvalidOperationException(job.Status.ToString());
            }
            int frames = seconds * Rate;
            double shortTime = await Time(sample), fps = frames / Math.Max(0.05, shortTime);
            // The first 4K of the whole test: also right, not only fast.
            if (uhd && await VerifyAsync(made!, codec, ten, frames, 3840, 2160, ct) is { Item1: not CheckState.Ok } bad) return bad;
            // About fifteen seconds of work: enough to be right, and a slow processor is not kept busy for minutes.
            int times = Math.Clamp((int)Math.Round((profile is null ? 15 : b == EncoderBackend.Software ? 5 : 12) / Math.Max(0.1, shortTime)), 1, 12);
            if (times > 1)
            {
                var clip = Path.Combine(_dir, $"long-{Path.GetFileNameWithoutExtension(sample)}-{times}.mkv");
                if (!File.Exists(clip))
                    await FfmpegAsync(t, ["-stream_loop", (times - 1).ToString(CultureInfo.InvariantCulture), "-i", sample, "-map", "0:v", "-map", "0:a", "-c", "copy", clip], ct);
                double longTime = await Time(clip);
                fps = longTime - shortTime > 0.5 ? frames * (times - 1) / (longTime - shortTime) : frames * times / Math.Max(0.05, longTime);
            }
            _lastFps = fps;
            return (CheckState.Ok, $"{codec.Display()}{(ten ? " 10 bit" : "")}: {fps.ToString("0.0", CultureInfo.InvariantCulture)} fps");
        }, ct, new CheckTag(profile is null ? CheckTopic.Speed : CheckTopic.Technical, b, Uhd: uhd, Profile: profile));

    // ---------------------------------------------------------------- HDR10+ / Dolby Vision

    private async Task HdrChecksAsync(FfmpegTools t, EncoderBackend b, FfmpegCapabilities caps, string hdr, bool full, CancellationToken ct)
    {
        var area = b.Display() + " · HDR";
        var tag = new CheckTag(CheckTopic.Hdr, b);
        const int frames = HdrSeconds * Rate;
        bool rigaya = RigayaEncoders.Installed.Contains(b);
        if (caps.IsUsable(VideoCodec.HEVC, b, true))
        {
            await JobAsync(area, $"HEVC · {L.T("Automatic")}", hdr, Settings(b, VideoCodec.HEVC, true, EncoderProgram.Auto), new JobEdit(), rigaya,
                async job => { var r = await VerifyHdrAsync(t, job.OutputPath!, frames, 0, true, true, ct); return (r.State, r.Detail); }, ct, tag);
            if (rigaya && full && caps.Resolve(VideoCodec.HEVC, b, true) is not null)
                await JobAsync(area, "HEVC · FFmpeg", hdr, Settings(b, VideoCodec.HEVC, true, EncoderProgram.FFmpeg), new JobEdit(), false,
                    async job => { var r = await VerifyHdrAsync(t, job.OutputPath!, frames, 0, true, true, ct); return (r.State, r.Detail); }, ct, tag);
            // The metadata must follow a trim and a crop: the first kept frame keeps its own values.
            var crop = Settings(b, VideoCodec.HEVC, true, EncoderProgram.Auto) with { VideoFilters = new VideoFilterSettings { AutoCrop = false, Crop = new CropSettings(0, Bar, 0, Bar) } };
            await JobAsync(area, $"HEVC · {L.T("trim and crop")}", hdr, crop, new JobEdit { TrimStart = (double)TrimFrame / Rate, TrimEnd = 5 }, rigaya,
                async job => { var r = await VerifyHdrAsync(t, job.OutputPath!, 5 * Rate - TrimFrame, TrimFrame, true, true, ct, cropped: true); return (r.State, r.Detail); }, ct, tag);
            await JobAsync(area, L.T("HDR to SDR"), hdr, Settings(b, VideoCodec.HEVC, true, EncoderProgram.Auto) with { Hdr = HdrMode.ToneMapSdr }, new JobEdit(), rigaya, async job =>
            {
                var v = (await new MediaProber(t.Ffprobe).ProbeAsync(job.OutputPath!, ct)).PrimaryVideo!;
                return (!v.Hdr.IsHdr && v.ColorTransfer == "bt709" ? CheckState.Ok : CheckState.Failed, $"{v.Hdr.Description}, {v.ColorTransfer}");
            }, ct, tag);
        }
        // AV1 carries them only through rigaya's encoders (dovi_tool can't add them afterwards).
        if (rigaya && caps.IsUsable(VideoCodec.AV1, b, true))
            await JobAsync(area, $"AV1 · {L.T("Automatic")}", hdr, Settings(b, VideoCodec.AV1, true, EncoderProgram.Auto), new JobEdit(), true, async job =>
            {
                var v = (await new MediaProber(t.Ffprobe).ProbeAsync(job.OutputPath!, ct)).PrimaryVideo!;
                bool ok = v.Hdr is { DolbyVisionProfile: 10, HasHdr10Plus: true, Mastering: not null };
                return (ok ? CheckState.Ok : CheckState.Failed, v.Hdr.Description + (v.Hdr.Mastering is null ? ", " + L.T("no mastering metadata") : ""));
            }, ct, tag);
    }

    private sealed record HdrVerdict(CheckState State, string Detail);

    /// <summary>
    /// HEVC: the record in the container, static HDR10, one RPU and one HDR10+ entry per frame, and the values of the first
    /// and last frame, which tell which source frame they came from.
    /// </summary>
    private async Task<HdrVerdict> VerifyHdrAsync(FfmpegTools t, string file, int frames, int firstFrame, bool dv, bool plus, CancellationToken ct, bool cropped = false)
    {
        var v = (await new MediaProber(t.Ffprobe).ProbeAsync(file, ct)).PrimaryVideo!;
        var wrong = new List<string>();
        int n = await FramesAsync(t, file, ct);
        if (Math.Abs(n - frames) > 1) wrong.Add($"{n} frames ≠ {frames}");
        if (v.Hdr.Mastering is null) wrong.Add(L.T("no mastering metadata"));
        if (v.Hdr.MaxCll != 1000) wrong.Add($"MaxCLL {v.Hdr.MaxCll}");
        if (cropped && v.Height != 1080 - 2 * Bar) wrong.Add($"{v.Width}x{v.Height}");
        var raw = Path.Combine(_dir, "verify.hevc");
        await FfmpegAsync(t, ["-i", file, "-map", "0:v:0", "-c:v", "copy", "-bsf:v", "hevc_mp4toannexb", "-f", "hevc", raw], ct);
        if (dv)
        {
            if (v.Hdr.DolbyVisionProfile != 8) wrong.Add(L.T("no Dolby Vision profile 8 record") + $" ({v.Hdr.Description})");
            var rpu = Path.Combine(_dir, "verify.bin");
            File.Delete(rpu);
            try { await ToolAsync(t.DoviTool!, ["extract-rpu", raw, "-o", rpu], ct); }
            catch (InvalidOperationException ex) { wrong.Add(ex.Message); }
            var count = HdrMetadata.ParseRpuCount((await ProcessRunner.RunAsync(t.DoviTool!, ["info", "-i", rpu, "--summary"], timeout: TimeSpan.FromMinutes(1), ct: ct)).StdOut);
            if (count != n) wrong.Add($"RPU {count} ≠ {n}");
            foreach (var i in new[] { 0, n - 1 })
            {
                var info = (await ProcessRunner.RunAsync(t.DoviTool!, ["info", "-i", rpu, "-f", i.ToString(CultureInfo.InvariantCulture)], timeout: TimeSpan.FromMinutes(1), ct: ct)).StdOut;
                int want = MaxPqBase + (firstFrame + i) / ShotFrames * MaxPqStep;
                int got = Number(MaxPq().Match(info));
                if (got != want) wrong.Add($"RPU[{i}] max_pq {got} ≠ {want}");
                int top = Number(TopOffset().Match(info));
                if (i == 0 && top != (cropped ? 0 : Bar) && !(cropped && top < 0)) wrong.Add($"RPU active area {top}");
            }
        }
        if (plus)
        {
            if (!v.Hdr.HasHdr10Plus) wrong.Add(L.T("no HDR10+"));
            var json = Path.Combine(_dir, "verify.json");
            var averages = new List<int>();
            try { await ToolAsync(t.Hdr10PlusTool!, ["extract", raw, "-o", json], ct); averages = Averages(await File.ReadAllTextAsync(json, ct)); }
            catch (InvalidOperationException ex) { wrong.Add(ex.Message); }
            if (averages.Count != n) wrong.Add($"HDR10+ {averages.Count} ≠ {n}");
            else if (averages[0] != AverageBase + firstFrame || averages[^1] != AverageBase + firstFrame + n - 1)
                wrong.Add($"HDR10+ {averages[0]}…{averages[^1]} ≠ {AverageBase + firstFrame}…{AverageBase + firstFrame + n - 1}");
        }
        File.Delete(raw);
        var text = $"{v.Hdr.Description}, {n} frames";
        return wrong.Count == 0 ? new HdrVerdict(CheckState.Ok, text) : new HdrVerdict(CheckState.Failed, text + " — " + string.Join("; ", wrong));
    }

    private static int Number(Match m) => m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
    [GeneratedRegex(@"""max_pq"":\s*(\d+)")] private static partial Regex MaxPq();
    [GeneratedRegex(@"""active_area_top_offset"":\s*(\d+)")] private static partial Regex TopOffset();

    /// <summary>AverageRGB of every frame of an HDR10+ JSON.</summary>
    internal static List<int> Averages(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("SceneInfo").EnumerateArray().Select(s => s.GetProperty("LuminanceParameters").GetProperty("AverageRGB").GetInt32()).ToList();
    }

    // ---------------------------------------------------------------- rigaya's encoders: every filter preset, speeds

    private async Task RigayaChecksAsync(FfmpegTools t, EncoderBackend b, string sdr, string interlaced, CancellationToken ct)
    {
        if (JobRunner.RigayaFor(t).GetValueOrDefault(b) is not { } exe) return;
        var name = RigayaEncoders.DisplayName(b);
        foreach (var arg in new[] { "--check-device", "--check-features", "--check-environment" })
        {
            var r = await ProcessRunner.RunAsync(exe, [arg], timeout: TimeSpan.FromMinutes(1), ct: ct);
            _machine.AppendLine().AppendLine($"== {name} {arg}").AppendLine((r.StdOut + r.StdErr).Trim());
        }
        var area = name + " · " + L.T("GPU filters");
        var s = Settings(b, VideoCodec.HEVC, true, EncoderProgram.Rigaya);
        var offered = VppPresets.Available((await _queue.ParameterOptionsAsync(QueueService.ParameterTools.Vpp, s, ct)).Options);
        foreach (var f in VppPresets.All)
        {
            if (!offered.Contains(f)) { Add(new CheckResult(area, f.Name, CheckState.Skipped, L.T("this encoder does not have it"), 0)); continue; }
            await StepAsync(area, f.Name, async () =>
            {
                bool fields = f.Option is "--vpp-yadif" or "--vpp-nnedi" or "--vpp-afs";
                var failed = new List<string>();
                var log = new StringBuilder();
                foreach (var p in f.Presets)
                {
                    var output = Path.Combine(_dir, "vpp.264");
                    File.Delete(output);
                    List<string> args = ["--avhw", "-i", fields ? interlaced : sdr];
                    if (fields) args.AddRange(["--interlace", "tff"]);
                    args.AddRange(["--frames", "24", f.Option, p.Value, "-c", "h264", "-o", output]);
                    var r = await ProcessRunner.RunAsync(exe, args, workingDirectory: _dir, timeout: TimeSpan.FromMinutes(2), ct: ct);
                    if (r.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0) continue;
                    failed.Add($"{p.Id} ({p.Value})");
                    log.AppendLine(new EncodePlan(args, output).CommandLine(name)).AppendLine((r.StdErr + r.StdOut).Trim());
                }
                _lastLog = log.ToString();
                return failed.Count == 0 ? (CheckState.Ok, L.T("{0} presets", f.Presets.Count)) : (CheckState.Failed, string.Join(", ", failed));
            }, ct);
        }
        await StepAsync(area, L.T("Before/after frame"), async () =>
        {
            var job = _queue.Jobs.First(j => j.SourcePath == sdr && j.Media is not null);
            var r = new FilterPreviewRequest { Seconds = 3, Vpp = "--vpp-unsharp radius=4,weight=1", Settings = s };
            var before = await File.ReadAllBytesAsync(await _queue.Preview.FilterFrameAsync(job.Id, r, false, ct), ct);
            var after = await File.ReadAllBytesAsync(await _queue.Preview.FilterFrameAsync(job.Id, r, true, ct), ct);
            return before.AsSpan().SequenceEqual(after) ? (CheckState.Failed, L.T("the filter changed nothing")) : (CheckState.Ok, "PNG");
        }, ct);
        await StepAsync(name, L.T("Speed at 1080p"), async () =>
        {
            var r = await GpuBenchmark.RunAsync(_queue, b, VideoCodec.HEVC, null, ct);
            return (CheckState.Ok, string.Join(" · ", r.Select(x => $"{x.Profile} {x.Fps1080.ToString("0", CultureInfo.InvariantCulture)} fps")));
        }, ct);
    }

    /// <summary>
    /// An encoder without its GPU here: it cannot encode, but it reads its command line before it looks for the card. An
    /// option it refuses is an "Error: " of its own, which a plain command does not have.
    /// </summary>
    internal Task SyntaxCheckAsync(FfmpegTools t, EncoderBackend b, string sdr, CancellationToken ct) =>
        StepAsync(RigayaEncoders.DisplayName(b), L.T("Commands accepted (its GPU is not here)"), async () =>
        {
            var exe = JobRunner.RigayaFor(t)[b];
            async Task<(bool Refused, string All, bool Stopped)> Run(IEnumerable<string> options, int number = 0)
            {
                // Without its driver VCEEncC sometimes hangs at the end: the command line was read long before, and what it said about
                // it is kept. QSVEncC does not hang, but can take half a second a command.
                var r = await ProcessRunner.RunAsync(exe, ["--avhw", "-i", sdr, "--frames", "2", .. options, "-o", Path.Combine(_dir, $"syntax-{number}.264")],
                    workingDirectory: _dir, timeout: TimeSpan.FromSeconds(5), ct: ct);
                var all = (r.TimedOut ? r.Partial : r.StdErr + "\n" + r.StdOut).Trim();
                return (RefusedOption().IsMatch(all), all, r.TimedOut);
            }
            var plain = await Run(["-c", "h264"]);
            var wrong = await Run(["-c", "h264", "--vpp-knn", "radius=none"]);
            _lastLog = plain.All + "\n----\n" + wrong.All;
            if (plain.Refused || !wrong.Refused) return (CheckState.Warning, L.T("a wrong option is not told apart from the missing GPU"));

            var tries = new List<(string Name, IReadOnlyList<string> Options)>();
            var video = new VideoStream { Index = 0, Kind = "video", CodecName = "h264", Width = 1920, Height = 1080, FrameRate = Rate };
            foreach (var codec in new[] { VideoCodec.H264, VideoCodec.HEVC, VideoCodec.AV1 })
                foreach (var p in RigayaProfiles.For(b, codec))
                    tries.Add(($"{codec.Display()} {p.Id}", RigayaEncoders.EncoderArgs(b, codec, QualityLevel.Normal, codec != VideoCodec.H264,
                        RigayaProfiles.Apply(new EncoderOverrides { Program = EncoderProgram.Rigaya }, p), Rate, new HdrPlan(), video, true)));
            var offered = VppPresets.Available((await _queue.ParameterOptionsAsync(QueueService.ParameterTools.Vpp, Settings(b, VideoCodec.HEVC, true, EncoderProgram.Rigaya), ct)).Options);
            foreach (var f in offered)
                foreach (var p in f.Presets) tries.Add(($"{f.Option} {p.Value}", ["-c", "h264", f.Option, p.Value]));

            var refused = new List<string>();
            var log = new StringBuilder();
            // Several at a time: nothing is encoded, and the slow ones (half a minute in all with QSVEncC, minutes with VCEEncC) wait together.
            var answers = new (bool Refused, string All, bool Stopped)[tries.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, tries.Count), new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct },
                async (k, _) => answers[k] = await Run(tries[k].Options, k + 1));
            foreach (var ((name, options), r) in tries.Zip(answers))
            {
                if (!r.Refused) continue;
                refused.Add(name);
                log.AppendLine("== " + string.Join(' ', options)).AppendLine(r.All);
            }
            _lastLog = log.ToString();
            int stopped = answers.Count(r => r.Stopped);
            return refused.Count > 0 ? (CheckState.Failed, string.Join("; ", refused))
                : (CheckState.Ok, L.T("{0} commands", tries.Count) + (stopped > 0 ? " · " + L.T("{0} read but never ended (stopped)", stopped) : ""));
        }, ct);

    /// <summary>
    /// FFmpeg's encoders of every maker, with or without its card here: FFmpeg prints each one's options, ranges, named
    /// values and pixel formats without the card, and every command KnA writes is held against them
    /// (<see cref="EncoderCommandCheck"/>). So Intel, AMD, NVIDIA, Apple, VA-API, Vulkan and CPU commands are read on every
    /// machine; the encodes above prove the rest only for the cards that are there.
    /// </summary>
    private Task FfmpegSyntaxCheckAsync(FfmpegTools t, EncoderBackend b, CancellationToken ct) =>
        StepAsync(b.Display() + " (FFmpeg)", L.T("Commands held against the encoder's own options"), async () =>
        {
            var compiled = (await HardwareDetector.DescribeAsync(t.Ffmpeg, false, null, ct)).Encoders;
            int commands = 0;
            var encoders = new List<string>();
            var refused = new List<string>();
            foreach (var codec in Enum.GetValues<VideoCodec>())
                foreach (var encoder in VideoEncoders.Candidates(codec, b).Where(compiled.Contains))
                {
                    var options = await ToolHelp.FfmpegEncoderAsync(t.Ffmpeg, encoder, 'V', ct);
                    var formats = await ToolHelp.FfmpegEncoderPixelFormatsAsync(t.Ffmpeg, encoder, ct);
                    encoders.Add(encoder);
                    foreach (var (name, args) in EncoderCommandCheck.Commands(codec, b, encoder))
                    {
                        commands++;
                        foreach (var problem in EncoderCommandCheck.Problems(args, options, formats)) refused.Add($"{encoder} ({name}): {problem}");
                    }
                }
            if (encoders.Count == 0) return (CheckState.Skipped, L.T("not in this FFmpeg build"));
            _lastLog = string.Join('\n', refused);
            if (refused.Count == 0) return (CheckState.Ok, L.T("{0} commands", commands) + " — " + string.Join(", ", encoders));
            // A tune is only ever set by hand, and an older FFmpeg has fewer of them: to look at, while KnA's own commands are fine.
            bool onlyTunes = refused.All(r => r.Contains(": -tune ", StringComparison.Ordinal));
            return (onlyTunes ? CheckState.Warning : CheckState.Failed, string.Join("; ", refused.Take(4)) + (refused.Count > 4 ? $" (+{refused.Count - 4})" : ""));
        }, ct);

    /// <summary>rigaya's answer to an option it does not take: "Error: Invalid value "none" for "--vpp-knn radius="" (coloured).</summary>
    [GeneratedRegex(@"^(\x1b\[[\d;]*m)*Error: ", RegexOptions.Multiline)] private static partial Regex RefusedOption();

    /// <summary>GPU plugins outside the encoders: libplacebo (Vulkan) in FFmpeg, KNLMeansCL (OpenCL) and placebo.Deband in VapourSynth.</summary>
    private async Task GpuPluginChecksAsync(FfmpegCapabilities caps, string sdr, CancellationToken ct)
    {
        var area = L.T("Other GPU filters");
        Add(new CheckResult(area, "FFmpeg libplacebo (Vulkan)", caps.HasLibplacebo ? CheckState.Ok : CheckState.Warning, caps.HasLibplacebo ? "" : L.T("needs a GPU with Vulkan"), 0));
        if (_queue.Tools?.VsPipe is null) return;
        foreach (var (id, plugin, ten) in new[] { ("vs.knlm", "knlm", false), ("vs.placebo", "placebo", false), ("vs.placebo", "placebo", true) })
            await StepAsync(area, FilterCatalog.Get(id)!.Name + (ten ? " · 10 bit" : ""), async () =>
            {
                if (!VapourSynthRuntime.Has(plugin)) return (CheckState.Skipped, L.T("not in this package"));
                var job = _queue.Jobs.First(j => j.SourcePath == sdr && j.Media is not null);
                var r = new FilterPreviewRequest { Seconds = 3, Frameserver = new FrameserverSettings { Kind = FrameserverKind.VapourSynth, Chain = ten ? [new FrameserverFilter("vs.depth", new() { ["format"] = "YUV420P10" }), new FrameserverFilter(id)] : [new FrameserverFilter(id)] } };
                try { await _queue.Preview.FilterFrameAsync(job.Id, r, true, ct); return (CheckState.Ok, "PNG"); }
                // No OpenCL / Vulkan device (a virtual machine): nothing KnA could do.
                catch (InvalidOperationException ex) { _lastLog = ex.Message; return (CheckState.Warning, ex.Message.Split('\n')[^1]); }
            }, ct);
    }

    // ---------------------------------------------------------------- the user's own films

    private async Task FilmChecksAsync(EncoderBackend b, FfmpegCapabilities caps, string film, CancellationToken ct)
    {
        if (!caps.IsUsable(VideoCodec.HEVC, b, true)) return;
        MediaInfo media;
        try { media = await MediaProber.For(_queue.Tools!).ProbeAsync(film, ct); }
        catch (InvalidOperationException ex) { Add(new CheckResult(L.T("Your film"), b.Display(), CheckState.Failed, ex.Message, 0)); return; }
        if (media.PrimaryVideo is not { } src) return;
        double start = Math.Round(media.Duration.TotalSeconds * 0.3), end = Math.Min(media.Duration.TotalSeconds, start + 20);
        var s = Settings(b, VideoCodec.HEVC, true, EncoderProgram.Auto) with { VideoFilters = new VideoFilterSettings() };
        var edit = new JobEdit { TrimStart = start, TrimEnd = end };
        await JobAsync(L.T("Your film"), $"{b.Display()} · {src.CodecName} {src.Width}x{src.Height} {src.Hdr.Description}", film, s, edit, false, async job =>
        {
            var v = (await new MediaProber(_queue.Tools!.Ffprobe).ProbeAsync(job.OutputPath!, ct)).PrimaryVideo!;
            var lost = new List<string>();
            if (src.Hdr.IsHdr && !v.Hdr.IsHdr) lost.Add("HDR");
            if (src.Hdr.IsDolbyVision && !v.Hdr.IsDolbyVision) lost.Add("Dolby Vision");
            if (src.Hdr.HasHdr10Plus && !v.Hdr.HasHdr10Plus) lost.Add("HDR10+");
            if (src.Hdr.Mastering is not null && v.Hdr.Mastering is null) lost.Add(L.T("mastering metadata"));
            var q = await QualityCheck.RunAsync(_queue, job, s, edit, samples: 2, sampleSeconds: 3, ct: ct);
            var text = $"{v.CodecName} {v.Width}x{v.Height} {v.Hdr.Description}; {q.Describe()}";
            return lost.Count == 0 ? (CheckState.Ok, text) : (CheckState.Failed, text + " — " + L.T("lost: {0}", string.Join(", ", lost)));
        }, ct);
    }

    // ---------------------------------------------------------------- report

    private async Task StepAsync(string area, string name, Func<Task<(CheckState State, string Detail)>> run, CancellationToken ct, CheckTag? tag = null)
    {
        CheckResult Tagged(CheckResult r) => tag is null ? r : r with { Topic = tag.Topic, Backend = tag.Backend, Codec = tag.Codec, Fps = _lastFps, Uhd = tag.Uhd, Bits = tag.Bits, Profile = tag.Profile, Quality = _lastQuality };
        _lastLog = null;
        _lastFps = null;
        _lastQuality = null;
        _events?.Invoke(new CheckEvent("step", $"{area}: {name}"));
        lock (_out) _out.WriteLine($"… {area}: {name}");
        var sw = Stopwatch.StartNew();
        try
        {
            var (state, detail) = await run();
            Add(Tagged(new CheckResult(area, name, state, detail, sw.Elapsed.TotalSeconds, state is CheckState.Ok or CheckState.Skipped ? null : _lastLog)));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // One check that breaks must not hide the others: it is a line of the report like any failure.
            Add(Tagged(new CheckResult(area, name, CheckState.Failed, ex.Message.Trim().Split('\n')[0], sw.Elapsed.TotalSeconds, _lastLog + "\n" + ex)));
        }
    }

    private void Add(CheckResult r)
    {
        if (r is { Backend: { } b, Device: null }) r = r with { Device = ComponentName(b) };
        _results.Add(r);
        lock (_out) _out.WriteLine(Clean(Line(r)));
        _events?.Invoke(new CheckEvent("result", Result: r with { Detail = Clean(r.Detail) }));
        // Written after every check: a driver that takes the machine down still leaves what was done.
        File.WriteAllText(_reportPath, Clean(Report()));
    }

    private static string Line(CheckResult r) =>
        $"[{r.State switch { CheckState.Ok => "OK", CheckState.Warning => "!!", CheckState.Failed => "KO", _ => "--" }}] {r.Area}: {r.Name}{(r.Detail.Length > 0 ? " — " + r.Detail : "")}{(r.Seconds >= 0.05 ? $"  ({r.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s)" : "")}";

    public string Summary => L.T("{0} passed, {1} to look at, {2} failed, {3} skipped",
        _results.Count(r => r.State == CheckState.Ok), _results.Count(r => r.State == CheckState.Warning),
        _results.Count(r => r.State == CheckState.Failed), _results.Count(r => r.State == CheckState.Skipped));

    private string Report()
    {
        var b = new StringBuilder();
        b.AppendLine($"{L.T("KnA hardware check")} · {_started:yyyy-MM-dd HH:mm} · {Summary}").AppendLine();
        b.AppendLine(_finished ? Verdict.Describe() : L.T("The test did not get to the end.") + "\n");
        if (CheckComparison.From(_results) is { } parts) b.AppendLine(Clean(parts.Describe()));
        if (_finished && MachineProfiles.From(_results) is { Count: > 0 } speeds)
            b.AppendLine(L.T("Quality profiles for this computer")).AppendLine(string.Concat(MachineProfiles.Build(_queue.Settings.Capabilities, speeds, MachineProfiles.QualityFrom(_results)).Select(p => $"  {p.Name}: {p.Description}\n")));
        if (CheckCause.Describe(CheckCause.From(_results)) is { Length: > 0 } why) b.AppendLine(Clean(why));
        foreach (var r in _results) b.AppendLine(Line(r));
        b.AppendLine().AppendLine(_machine.ToString());
        foreach (var r in _results.Where(r => r.Log is { Length: > 0 }))
        {
            var log = r.Log!.Trim();
            b.AppendLine().AppendLine($"======== {r.Area}: {r.Name}").AppendLine(log.Length > 12000 ? log[..4000] + "\n[…]\n" + log[^8000..] : log);
        }
        return b.ToString();
    }

    /// <summary>The report is made to be sent: no folder, account or computer name of the user in it.</summary>
    private string Clean(string text) => Anonymous(text, _dir, AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    internal static string Anonymous(string text, string work, string app, string home, string user, string machine)
    {
        foreach (var (what, with) in new[] { (work, "<work>"), (app, "<kna>"), (home, "<home>") })
        {
            var path = what.TrimEnd('/', '\\');
            if (path.Length < 3) continue;
            foreach (var form in new[] { path, path.Replace("\\", "\\\\"), path.Replace('\\', '/') }.Distinct())
                text = text.Replace(form, with, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var (word, with) in new[] { (machine, "<pc>"), (user, "<user>") })
            if (word.Length > 2) text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(word)}(?!\w)", with, RegexOptions.IgnoreCase);
        return text;
    }

    public void Dispose()
    {
        _queue.Dispose();
        try { Directory.Delete(_dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
