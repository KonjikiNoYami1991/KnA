using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

/// <summary>
/// Still frames, thumbnails, audio waveforms and short clips for the editors.
/// "Final" frames go through exactly the same pipeline as the real job (track plan, delays,
/// filters, HDR conversion, burned subtitles with their fonts), so what you see is what you get.
/// Results are cached per job and settings.
/// </summary>
public sealed class PreviewService(QueueService queue)
{
    // Frames and clips (what the user is looking at) never wait behind the timeline strip and the waveform,
    // which can take minutes on a long film.
    private readonly SemaphoreSlim _gate = new(2);
    private readonly SemaphoreSlim _bgGate = new(2);
    // Timeline thumbnails have their own lane: a waveform of a long film no longer keeps the strip black for minutes.
    private readonly SemaphoreSlim _thumbGate = new(Math.Clamp(Environment.ProcessorCount / 4, 2, 4));
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new();

    private string JobDir(Guid id) => Path.Combine(queue.Store.TempDirectory, "preview", id.ToString("N"));

    public void Forget(Guid id)
    {
        try { if (Directory.Exists(JobDir(id))) Directory.Delete(JobDir(id), true); } catch (IOException) { }
    }

    /// <summary>A frame at <paramref name="seconds"/>: the untouched source, or the final result.</summary>
    public Task<string> FrameAsync(Guid id, double seconds, bool final, int maxWidth = 1280, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        var key = $"frame-{(final ? "final-" + SettingsHash(job) : "orig")}-{Ms(seconds)}-{maxWidth}.png";
        return Cached(job, key, async (dir, path) =>
        {
            var media = await EnsureMedia(job, ct);
            var settings = final ? job.Settings : job.Settings with { VideoFilters = new(), Resolution = 0, Profile = ProfileKind.UniversalMkv };
            var planned = JobRunner.BuildContext(job, queue.Settings, queue.Tools, queue.Store.DataDirectory).Edit;
            var edit = final ? planned : planned with { Tracks = (planned.Tracks ?? TrackPlanner.Default(media, job.Settings)).Select(t => t with { Burn = false }).ToList() };
            PreparedSubtitles? subs = final ? await PrepareBurnAsync(job, dir, ct) : null;
            var ctx = JobRunner.BuildContext(job, queue.Settings, queue.Tools, queue.Store.DataDirectory) with
            {
                Settings = settings with { Profile = settings.ProfileDefinition.UsesVideoFilters ? settings.Profile : ProfileKind.UniversalMkv },
                Edit = edit.Untrimmed,
                Burn = subs,
                Preview = new PreviewRequest(PreviewKind.Frame, Math.Max(0, seconds), MaxWidth: maxWidth),
                ForcedOutputPath = path,
            };
            await RunCompiled(CommandBuilder.Compile(ctx), dir, ct);
        }, ct);
    }

    /// <summary>Small JPEG of the source at a keyframe near <paramref name="seconds"/> (timeline strip).</summary>
    public Task<string> ThumbnailAsync(Guid id, double seconds, int width = 192, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        return Cached(job, $"thumb-{Ms(seconds)}-{width}.jpg", async (dir, path) =>
        {
            await EnsureMedia(job, ct);
            if (Frameserver.IsVapourSynth(job.SourcePath))
            {
                // Script sources: one frame through vspipe.
                var v = job.Media!.PrimaryVideo!;
                long f = Math.Clamp((long)(Math.Max(0, seconds) * v.FrameRate), 0, Math.Max(0, v.FrameCount - 1));
                await RunPipe(["-hide_banner", "-nostdin", "-y", "-v", "error", "-f", "yuv4mpegpipe", "-i", "pipe:0", "-frames:v", "1",
                    "-vf", $"scale={width}:-2", "-q:v", "5", "-update", "1", path], new PipeSource(job.SourcePath, f, f), dir, ct);
                return;
            }
            // Fast path: decode keyframes only. After the last keyframe of the file it finds nothing: decode normally then.
            foreach (bool keyOnly in new[] { true, false })
            {
                var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-v", "error" };
                if (keyOnly) args.AddRange(["-skip_frame", "nokey"]);
                args.AddRange(MediaProber.RobustInputArgs(job.SourcePath));
                args.AddRange(["-ss", CommandBuilder.Sec(Math.Max(0, seconds)), .. KnA.Core.Media.Discs.DiscSource.InputArgs(job.SourcePath), "-map", "0:v:0", "-frames:v", "1",
                    "-vf", ThumbFilter(job.Media?.PrimaryVideo, width), "-q:v", "5", "-update", "1", path]);
                try { await Run(args, dir, ct, gate: _thumbGate); } catch (InvalidOperationException) when (keyOnly) { }
                if (File.Exists(path) && new FileInfo(path).Length > 0) return;
            }
        }, ct);
    }

    /// <summary>PNG waveform of an audio track (whole duration, delay not applied).</summary>
    public Task<string> WaveformAsync(Guid id, string file, int stream, int width = 1600, int height = 120, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        var key = $"wave-{Hash(file)}-{stream}-{width}x{height}.png";
        return Cached(job, key, async (dir, path) =>
        {
            if (Frameserver.IsVapourSynth(file))
            {
                // Script audio (output N): render it once, then draw the waveform of the rendered file.
                var ctx = new RunnerContext(queue.Tools!, queue.Settings, queue.Store, new ProcessGroup(), _ => { });
                var rendered = await JobRunner.RenderScriptAudioAsync([new TrackPlan { File = file, Stream = stream, Kind = "audio" }],
                    Path.Combine(dir, "script-audio"), ctx, job, ct);
                file = rendered.Values.First();
                stream = 0;
            }
            var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-v", "error" };
            args.AddRange(MediaProber.RobustInputArgs(file));
            args.AddRange([.. KnA.Core.Media.Discs.DiscSource.InputArgs(file), "-filter_complex",
                $"[0:{stream}]aformat=channel_layouts=mono,showwavespic=s={width}x{height}:colors=#9B7CFF[w]",
                "-map", "[w]", "-frames:v", "1", "-update", "1", path]);
            await Run(args, dir, ct, TimeSpan.FromMinutes(20), background: true);
        }, ct);
    }

    /// <summary>A short playable MP4 (H.264/AAC, SDR) of the final result starting at <paramref name="seconds"/>.</summary>
    public Task<string> ClipAsync(Guid id, double seconds, double length = 6, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        var key = $"clip-{SettingsHash(job)}-{Ms(seconds)}-{Ms(length)}.mp4";
        return Cached(job, key, async (dir, path) =>
        {
            await EnsureMedia(job, ct);
            var subs = await PrepareBurnAsync(job, dir, ct);
            var baseCtx = JobRunner.BuildContext(job, queue.Settings, queue.Tools, queue.Store.DataDirectory);
            var ctx = baseCtx with
            {
                Edit = baseCtx.Edit.Untrimmed,
                ScriptAudio = await ScriptAudioAsync(job, dir, ct),
                Burn = subs,
                Settings = job.Settings.ProfileDefinition.UsesVideoFilters ? job.Settings : job.Settings with { Profile = ProfileKind.UniversalMkv },
                Preview = new PreviewRequest(PreviewKind.Clip, Math.Max(0, seconds), Math.Clamp(length, 1, 30), 1280),
                ForcedOutputPath = path,
            };
            await RunCompiled(CommandBuilder.Compile(ctx), dir, ct, TimeSpan.FromMinutes(3));
        }, ct);
    }

    /// <summary>
    /// One frame before or after one filter (the editor's before/after comparison): the VapourSynth / AviSynth chain up
    /// to that filter (excluded or included), or the GPU encoder's own filters (--vpp-*) up to that option, run by the
    /// encoder itself on a few frames. Cached per request.
    /// </summary>
    public Task<string> FilterFrameAsync(Guid id, FilterPreviewRequest r, bool after, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        var key = $"filter-{Hash(JsonSerializer.Serialize(r, SettingsStore.Json))}-{(after ? "after" : "before")}.png";
        return Cached(job, key, async (dir, path) =>
        {
            var media = await EnsureMedia(job, ct);
            var video = media.PrimaryVideo ?? throw new InvalidOperationException(L.T("The file has no video."));
            double duration = Math.Max(0.04, media.Duration.TotalSeconds);
            double seconds = Math.Clamp(r.Seconds, 0, Math.Max(0, duration - 0.1));
            var picture = ThumbFilter(video, Math.Clamp(r.MaxWidth, 160, 3840));
            if (r.Frameserver is { Kind: not FrameserverKind.None, Chain: { } chain } fs)
            {
                if (r.Index < 0 || r.Index >= chain.Count) throw new ArgumentOutOfRangeException(nameof(r), L.T("Unknown filter: left out of the script."));
                var text = FilterPreviewScript(fs, r.Index, after, seconds / duration);
                var script = Frameserver.WriteScript(Path.Combine(dir, "filter-scripts"), new Guid(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key))),
                    new FrameserverSettings { Kind = fs.Kind, Script = text }, job.SourcePath);
                if (fs.Kind == FrameserverKind.VapourSynth)
                {
                    if (queue.Tools?.VsPipe is null) throw new InvalidOperationException(L.T("VapourSynth is not installed: add it in Settings → Updates & components."));
                    await RunPipe(["-hide_banner", "-nostdin", "-y", "-v", "error", "-f", "yuv4mpegpipe", "-i", "pipe:0", "-frames:v", "1",
                        "-vf", picture, "-update", "1", path], new PipeSource(script, 0, 0), dir, ct);
                }
                else
                    await Run(["-hide_banner", "-nostdin", "-y", "-v", "error", "-i", script, "-frames:v", "1", "-vf", picture, "-update", "1", path], dir, ct);
                return;
            }
            // rigaya's own GPU filters: FFmpeg cuts a few frames at that exact time, the encoder filters
            // and encodes them almost losslessly, FFmpeg turns the first one into the picture. The encoder's own --seek is not
            // used: it starts at the first keyframe *after* the time (rgy_input_avcodec.cpp), so the frame could be another one,
            // and past the last keyframe of a file there was none ("failed to initialize file reader(s)").
            var settings = r.Settings ?? job.Settings;
            if (settings.Backend == EncoderBackend.Software)
                throw new InvalidOperationException(L.T("The GPU filters work with a GPU encoder (NVEncC, QSVEncC, VCEEncC): choose one in the Video tab."));
            var exe = JobRunner.RigayaFor(queue.Tools).GetValueOrDefault(settings.Backend)
                ?? throw new InvalidOperationException(L.T("The GPU filters need {0}, which is not installed.", RigayaEncoders.DisplayName(settings.Backend)));
            var pairs = Tools.ToolHelp.Parse(r.Vpp);
            if (r.Index < 0 || r.Index >= pairs.Count) throw new ArgumentOutOfRangeException(nameof(r), L.T("Unknown filter: left out of the script."));
            // rigaya applies its GPU filters in a fixed order whatever the command line says (NVEncC_Options.en.md,
            // "Vpp Filtering order"): "before" is every filter but this one, "after" all of them.
            var active = pairs.Where((_, i) => after || i != r.Index).ToList();
            var stem = Path.Combine(dir, Path.GetFileNameWithoutExtension(path));
            var (cut, reader) = FilterFrameInput(video, active.Select(p => p.Option), stem);
            var encoded = stem + ".264";
            var args = new List<string>(reader);
            foreach (var (option, value) in active) { args.Add(option); if (value is not null) args.Add(value); }
            args.AddRange(["-c", "h264", "--cqp", "1", "-o", encoded]);
            try
            {
                await Run(["-hide_banner", "-nostdin", "-y", "-v", "error", .. MediaProber.RobustInputArgs(job.SourcePath),
                    .. FilterBuilder.OrientationInputArgs(video, settings.VideoFilters), "-ss", CommandBuilder.Sec(seconds),
                    .. KnA.Core.Media.Discs.DiscSource.InputArgs(job.SourcePath), "-map", $"0:{video.Index}", .. cut], dir, ct);
                var res = await ProcessRunner.RunAsync(exe, args, workingDirectory: dir, timeout: TimeSpan.FromSeconds(90), ct: ct);
                if (res.ExitCode != 0 || !File.Exists(encoded))
                {
                    var said = (res.StdErr + "\n" + res.StdOut).Trim();
                    // The last line only says that it ended badly; the whole output goes with the error, for the hardware check's report.
                    var reason = JobRunner.LastError(string.Join('\n', said.Split('\n').Where(l => !l.Contains("Finished with error", StringComparison.Ordinal))));
                    throw new InvalidOperationException(reason ?? L.T("{0} could not filter the frame.", RigayaEncoders.DisplayName(settings.Backend)),
                        new InvalidOperationException(new EncodePlan(args, encoded).CommandLine(exe) + $"\nexit {res.ExitCode}\n" + said));
                }
                await Run(["-hide_banner", "-nostdin", "-y", "-v", "error", "-i", encoded, "-frames:v", "1", "-vf", picture, "-update", "1", path], dir, ct);
            }
            finally
            {
                foreach (var f in new[] { cut[^1], encoded })
                    try { File.Delete(f); } catch (IOException) { }
            }
        }, ct);
    }

    /// <summary>
    /// The few frames a GPU filter is shown on: FFmpeg's output options (the file last) and the options with which the
    /// encoder reads them. Uncompressed (y4m), but for NVDEC's own deinterlacer, which works only inside its decoder
    /// ("vpp-deinterlace requires to be used with avhw reader"). The field order is said only to a deinterlacer: without one
    /// interlaced frames would ask for an interlaced encode, which many cards do not have.
    /// </summary>
    internal static (List<string> Cut, List<string> Reader) FilterFrameInput(VideoStream video, IEnumerable<string> options, string stem)
    {
        var used = options.ToList();
        string order = video.FieldOrder is "bb" or "bt" ? "bff" : "tff";
        if (used.Contains("--vpp-deinterlace"))
            return (["-frames:v", "3", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "1", "-pix_fmt", "yuv420p", "-flags", "+ildct+ilme",
                "-x264-params", order + "=1", stem + ".cut.mkv"], ["--avhw", "-i", stem + ".cut.mkv", "--interlace", order]);
        bool fields = used.Any(o => o is "--vpp-afs" or "--vpp-nnedi" or "--vpp-yadif" or "--vpp-bwdif" or "--vpp-decomb" or "--vpp-kfm" or "--vpp-ivtc" or "--vpp-onnx-deint");
        return (["-frames:v", "3", "-pix_fmt", video.BitDepth > 8 ? "yuv420p10le" : "yuv420p", "-strict", "-1", "-f", "yuv4mpegpipe", stem + ".y4m"],
            ["--y4m", "-i", stem + ".y4m", "--interlace", fields ? order : "progressive"]);
    }

    /// <summary>
    /// The catalogue chain up to the filter at <paramref name="index"/> (excluded or included) that outputs the single
    /// frame at <paramref name="position"/> (0–1 of the clip). The frame is picked after the filters, so temporal
    /// filters still see their neighbours and rate changes (double-rate deinterlacing, IVTC) land on the same moment.
    /// </summary>
    internal static string FilterPreviewScript(FrameserverSettings fs, int index, bool after, double position)
    {
        var part = fs with { Chain = [.. (fs.Chain ?? []).Take(after ? index + 1 : index)], AudioFromScript = false };
        var text = FilterCatalog.Build(part);
        string pos = Math.Clamp(position, 0, 1).ToString("0.######", CultureInfo.InvariantCulture);
        return fs.Kind == FrameserverKind.VapourSynth
            ? text.Replace("clip.set_output(0)", $"clip = clip[min(len(clip) - 1, int(len(clip) * {pos}))]\nclip.set_output(0)")
            : text + $"Trim(Int(FrameCount() * {pos}), -1)\n";
    }

    /// <summary>Finds black borders by sampling a few points of the video (cropdetect), in displayed orientation.</summary>
    public async Task<CropSettings?> DetectCropAsync(Guid id, CancellationToken ct = default)
    {
        var job = queue.Find(id) ?? throw new KeyNotFoundException();
        var media = await EnsureMedia(job, ct);
        var v = FilterBuilder.Oriented(media.PrimaryVideo!, job.Settings.VideoFilters);
        double dur = Math.Max(1, media.Duration.TotalSeconds);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
        // Union of the boxes: never crop away content that appears in any sample.
        void Union((int W, int H, int X, int Y) b)
        {
            minX = Math.Min(minX, b.X); minY = Math.Min(minY, b.Y);
            maxX = Math.Max(maxX, b.X + b.W); maxY = Math.Max(maxY, b.Y + b.H);
        }
        foreach (var f in new[] { 0.15, 0.35, 0.5, 0.65, 0.85 })
        {
            string? cropLine;
            if (Frameserver.IsVapourSynth(job.SourcePath))
            {
                long start = (long)(dur * f * media.PrimaryVideo!.FrameRate);
                var err = new StringBuilder();
                await JobRunner.RunStreamingAsync(queue.Tools!.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "info", "-f", "yuv4mpegpipe", "-i", "pipe:0",
                        "-frames:v", "12", "-vf", "cropdetect=limit=24:round=2:reset=0", "-f", "null", "-"],
                    null, new ProcessGroup(), ProcessPriority.Normal, new PipeSource(job.SourcePath, start, start + 12), queue.Tools.VsPipe,
                    null, l => { lock (err) err.AppendLine(l); }, ct);
                cropLine = err.ToString().Split('\n').LastOrDefault(l => l.Contains("crop=", StringComparison.Ordinal));
                if (ParseCrop(cropLine) is { } box) Union(box);
                continue;
            }
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "info" };
            args.AddRange(MediaProber.RobustInputArgs(job.SourcePath));
            args.AddRange(FilterBuilder.OrientationInputArgs(media.PrimaryVideo!, job.Settings.VideoFilters));
            args.AddRange(["-ss", CommandBuilder.Sec(dur * f), .. KnA.Core.Media.Discs.DiscSource.InputArgs(job.SourcePath), "-map", $"0:{media.PrimaryVideo!.Index}",
                "-frames:v", "12", "-vf", "cropdetect=limit=24:round=2:reset=0", "-f", "null", "-"]);
            var r = await ProcessRunner.RunAsync(queue.Tools!.Ffmpeg, args, timeout: TimeSpan.FromSeconds(60), ct: ct);
            if (ParseCrop(r.StdErr.Split('\n').LastOrDefault(l => l.Contains("crop=", StringComparison.Ordinal))) is { } b2) Union(b2);
        }
        if (minX == int.MaxValue) return null;
        var crop = new CropSettings(minX, minY, Math.Max(0, v.Width - maxX), Math.Max(0, v.Height - maxY));
        return crop.IsEmpty ? null : crop;
    }

    private static (int W, int H, int X, int Y)? ParseCrop(string? line)
    {
        if (line is null) return null;
        var c = line[(line.LastIndexOf("crop=", StringComparison.Ordinal) + 5)..].Trim().Split(':');
        if (c.Length < 4 || !int.TryParse(c[0], out var w) || !int.TryParse(c[1], out var h)
            || !int.TryParse(c[2], out var x) || !int.TryParse(c[3].Split(' ')[0], out var y) || w <= 0 || h <= 0) return null;
        return (w, h, x, y);
    }

    private async Task RunPipe(List<string> args, PipeSource pipe, string dir, CancellationToken ct)
    {
        var tools = queue.Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        await _gate.WaitAsync(ct);
        try
        {
            var err = new StringBuilder();
            int exit = await JobRunner.RunStreamingAsync(tools.Ffmpeg, args, dir, new ProcessGroup(), ProcessPriority.Normal, pipe, tools.VsPipe,
                null, l => { lock (err) err.AppendLine(l); }, ct);
            if (exit != 0) throw new InvalidOperationException(JobRunner.LastError(err.ToString()) ?? err.ToString().Trim());
        }
        finally { _gate.Release(); }
    }

    // ---------------------------------------------------------------- internals

    private async Task<MediaInfo> EnsureMedia(QueueJob job, CancellationToken ct)
    {
        var tools = queue.Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        var prober = MediaProber.For(tools);
        job.Media ??= await prober.ProbeAsync(job.SourcePath, ct);
        JobRunner.EnsureFrameserverScript(job, queue.Store, queue.Settings);
        await JobRunner.ProbeExternalsAsync(job, prober, ct);
        return job.Media;
    }

    private async Task<PreparedSubtitles?> PrepareBurnAsync(QueueJob job, string dir, CancellationToken ct)
    {
        var media = await EnsureMedia(job, ct);
        var tracks = JobRunner.BuildContext(job, queue.Settings, queue.Tools, queue.Store.DataDirectory).Edit.Tracks ?? TrackPlanner.Default(media, job.Settings);
        if (!job.Settings.ProfileDefinition.UsesVideoFilters || tracks.FirstOrDefault(t => t.Burn && t.Kind == "subtitle") is not { } burn) return null;
        var subDir = Path.Combine(dir, "subs-" + Hash($"{burn.File}|{burn.Stream}|{burn.DelayMs}|{string.Join(',', job.Edit.ExternalFiles)}"));
        Directory.CreateDirectory(subDir);
        var marker = Path.Combine(subDir, "ready.json");
        if (File.Exists(marker))
            return JsonSerializer.Deserialize<PreparedSubtitles>(File.ReadAllText(marker), SettingsStore.Json);
        var ctx = new RunnerContext(queue.Tools!, queue.Settings, queue.Store, new ProcessGroup(), _ => { });
        var prepared = await JobRunner.PrepareSubtitlesAsync(job, burn, tracks, subDir, ctx, ct);
        if (prepared is null) return null;
        // Commands run in the preview folder: relative names must point inside subDir.
        var rel = Path.GetFileName(subDir);
        var result = prepared with
        {
            RelativeSubtitleFile = prepared.RelativeSubtitleFile is { } f ? rel + "/" + f : null,
            RelativeFontsDir = prepared.RelativeFontsDir is { } d ? rel + "/" + d : null,
        };
        File.WriteAllText(marker, JsonSerializer.Serialize(result, SettingsStore.Json));
        return result;
    }

    private async Task RunCompiled(CompiledJob compiled, string dir, CancellationToken ct, TimeSpan? timeout = null)
    {
        if (compiled.HasErrors) throw new InvalidOperationException(compiled.Issues.First(i => i.IsError).Message);
        if (compiled.Pipe is null)
        {
            await Run(compiled.Plan.Arguments, dir, ct, timeout);
            return;
        }
        // VapourSynth video: vspipe (frame range around the requested time) → ffmpeg stdin.
        var tools = queue.Tools!;
        await _gate.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(120));
            var err = new StringBuilder();
            int exit = await JobRunner.RunStreamingAsync(tools.Ffmpeg, compiled.Plan.Arguments, dir, new ProcessGroup(), ProcessPriority.Normal,
                compiled.Pipe, tools.VsPipe, null, l => { lock (err) err.AppendLine(l); }, cts.Token);
            if (exit != 0) throw new InvalidOperationException(JobRunner.LastError(err.ToString()) ?? err.ToString().Trim());
        }
        finally { _gate.Release(); }
    }

    /// <summary>Script audio for clip previews, rendered once per job.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ScriptAudioAsync(QueueJob job, string dir, CancellationToken ct)
    {
        var tracks = JobRunner.BuildContext(job, queue.Settings, queue.Tools, queue.Store.DataDirectory).Edit.Tracks
                     ?? TrackPlanner.Default(job.Media!, job.Settings, frameserver: JobRunner.FrameserverMedia(job));
        if (!tracks.Any(t => t.Include && t.Kind == "audio" && Frameserver.IsVapourSynth(t.File))) return new Dictionary<string, string>();
        var ctx = new RunnerContext(queue.Tools!, queue.Settings, queue.Store, new ProcessGroup(), _ => { });
        return await JobRunner.RenderScriptAudioAsync(tracks, Path.Combine(dir, "script-audio"), ctx, job, ct);
    }

    /// <summary>
    /// Thumbnail filter: scaled first (cheap), then HDR sources are tone mapped (zscale, a simple curve is enough for a
    /// 192-pixel strip) so the timeline doesn't show grey, washed-out pictures.
    /// </summary>
    internal string ThumbFilter(VideoStream? v, int width)
    {
        var f = $"scale={width}:-2";
        bool zscale = queue.Settings.Capabilities?.Main?.HasZscale ?? true;
        if (v is { Hdr.IsHdr: true } && zscale && !v.Hdr.DolbyVisionWithoutFallback)
        {
            string tin = v.Hdr.IsHlg ? "arib-std-b67" : "smpte2084";
            f += $",zscale=tin={tin}:min=bt2020nc:pin=bt2020:rin=tv:t=linear:npl=100,format=gbrpf32le," +
                 "zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";
        }
        return f;
    }

    private async Task Run(IEnumerable<string> args, string dir, CancellationToken ct, TimeSpan? timeout = null, bool background = false, SemaphoreSlim? gate = null)
    {
        var tools = queue.Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        gate ??= background ? _bgGate : _gate;
        await gate.WaitAsync(ct);
        try
        {
            var list = args.ToList();
            try { File.WriteAllText(Path.Combine(dir, "last-command.txt"), new EncodePlan(list, "").CommandLine(tools.Ffmpeg)); } catch (IOException) { }
            var r = await ProcessRunner.RunAsync(tools.Ffmpeg, list, workingDirectory: dir, timeout: timeout ?? TimeSpan.FromSeconds(180), ct: ct);
            if (r.ExitCode != 0) throw new InvalidOperationException(JobRunner.LastError(r.StdErr) ?? r.StdErr.Trim());
        }
        finally { gate.Release(); }
    }

    private async Task<string> Cached(QueueJob job, string key, Func<string, string, Task> produce, CancellationToken ct)
    {
        var dir = JobDir(job.Id);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, key);
        var gate = _keyLocks.GetOrAdd(path, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
            await produce(dir, path);
            if (!File.Exists(path)) throw new InvalidOperationException(L.T("The preview could not be generated."));
            return path;
        }
        finally { gate.Release(); }
    }

    private static string SettingsHash(QueueJob job) =>
        Hash(JsonSerializer.Serialize(job.Settings, SettingsStore.Json) + JsonSerializer.Serialize(job.Edit.Untrimmed, SettingsStore.Json));

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..12].ToLowerInvariant();

    private static string Ms(double seconds) => ((long)Math.Round(seconds * 1000)).ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// A before/after frame of one filter: the VapourSynth / AviSynth chain (<see cref="Frameserver"/>, <see cref="Index"/> =
/// position in the chain) or the GPU encoder's filters (<see cref="Vpp"/>, <see cref="Index"/> = position of the option).
/// </summary>
public sealed record FilterPreviewRequest
{
    public double Seconds { get; init; }
    public int MaxWidth { get; init; } = 960;
    public int Index { get; init; }
    public FrameserverSettings? Frameserver { get; init; }
    public string? Vpp { get; init; }
    /// <summary>The editor's settings (the GPU and its encoder) when they differ from the job's saved ones.</summary>
    public JobSettings? Settings { get; init; }
}
