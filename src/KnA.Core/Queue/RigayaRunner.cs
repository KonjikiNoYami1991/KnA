using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>
/// Video encode with NVEncC / QSVEncC / VCEEncC, GPU first:
///  • native: the encoder opens the source with GPU decoding (--avhw; --avsw for formats its GPU lacks) or the
///    VapourSynth / AviSynth script (--vpy / --avs), runs KnA's filters as its --vpp-* GPU filters (crop, deinterlace,
///    HDR → SDR, denoise, deband, resize, sharpen, burned subtitles, trim) and writes Dolby Vision / HDR10+ (the
///    StaxRip way: decode → filters → encode never leave the GPU);
///  • pipe: FFmpeg decodes, filters, burns subtitles and trims exactly as in a single-pass encode and sends y4m
///    frames to the encoder's stdin (a VapourSynth or AI-upscaler process can sit in front of FFmpeg).
/// If the native path fails (a format the GPU reader rejects) or its video does not last as long as the source
/// (<see cref="VideoLength"/>), the pipe path runs instead. Audio, subtitles,
/// attachments and chapters are made meanwhile by FFmpeg and muxed with the video at the end.
/// A stopped or crashed encode goes on after its last whole GOP (<see cref="ContinueAsync"/>).
/// </summary>
public static class RigayaRunner
{
    /// <summary>A finished stretch of the video: <paramref name="Frames"/> frames, <paramref name="Seconds"/> long (null = up to the end).</summary>
    private sealed record Part(string File, long Frames, double? Seconds);
    private sealed record State(string Key, EncoderBackend Backend, bool Pipe, double Start, List<Part> Parts, bool Complete);

    public static async Task<int> RunAsync(QueueJob job, RunnerContext ctx, CompileContext baseCtx, CompiledJob final, string workDir, CancellationToken ct)
    {
        var plan = final.Rigaya!;
        var name = RigayaEncoders.DisplayName(plan.Backend);
        var exe = ExeOf(baseCtx, plan);
        var media = job.Media!;
        var videoTrack = final.Tracks.First(t => t.Include && t.Kind == "video");
        var videoMedia = job.ExternalMedia.GetValueOrDefault(videoTrack.File) ?? media;
        double frameRate = ExactRate(job.Settings, videoMedia.PrimaryVideo);

        var key = ChunkedEncoder.Key(job);
        var dir = Path.Combine(WorkFolders.Chunks(job, ctx.Store), "x-" + key[..16]);
        Directory.CreateDirectory(dir);
        var statePath = Path.Combine(dir, "state.json");
        double delay = videoTrack.DelaySeconds;
        double pipeStart = Math.Max(job.Edit.TrimStart ?? 0, Math.Max(0, delay + ChunkedEncoder.Late(final, videoMedia.PrimaryVideo)));
        // Not trimmed: a second more than the file says. Frames without times of their own (VC-1 in .wmv) are counted one late, and
        // the last would be cut off.
        double end = Math.Min(job.Edit.TrimEnd is > 0 and var te ? te : double.MaxValue, videoMedia.Duration.TotalSeconds + delay + (job.Edit.IsTrimmed ? 0 : 1));

        var state = await ContinueAsync(job, ctx, final, dir, statePath, key, frameRate, ct)
                    ?? new State(key, plan.Backend, plan.NativeArgs is null, plan.NativeArgs is null ? pipeStart : plan.TrimStart, [], false);
        var restTask = ChunkedEncoder.BuildRestAsync(job, ctx, baseCtx, dir, workDir, ct);
        if (!state.Complete)
        {
            job.LengthWarning = null;
            var want = await VideoLength.WantedAsync(ctx.Tools.Ffprobe, videoTrack.File, videoMedia, job.Edit, delay, ct);
            // Frames and seconds an earlier run left: the encoder goes on after them.
            long skip = state.Parts.Sum(p => p.Frames);
            double done = state.Parts.Sum(p => p.Seconds ?? 0);
            long doneBytes = state.Parts.Sum(p => FileSize(p.File));
            var video = RunFile(dir, state.Parts.Count);
            TryDelete(video);
            job.BeginStage(skip > 0 ? L.T("Encoding (resumed at {0})", TimeSpan.FromSeconds(done).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)) : L.T("Encoding ({0})", name));
            ctx.Changed(job);
            void Whole(EncodeProgress? p)
            {
                if (p is null) return;
                job.Progress = skip == 0 ? p : p with
                {
                    Position = p.Position + TimeSpan.FromSeconds(done), Duration = final.OutputDuration, SizeBytes = p.SizeBytes + doneBytes, Frame = p.Frame + skip,
                };
                ctx.Changed(job);
            }
            int exit = -1;
            var runStart = DateTimeOffset.Now;
            if (final.Gpu is { } gpu)
            {
                job.AppendLog(gpu.Summary);
                foreach (var st in gpu.Steps.Where(x => x.Note is not null || x.GpuAlternative is not null))
                    job.AppendLog($"  {st.Name} [{GpuPipeline.Place(st.Place)}]: {st.Note}{(st.GpuAlternative is { } alt ? " → " + L.T("GPU alternative: {0}", alt) : "")}");
            }
            if (plan.NativeArgs is { } native && !state.Pipe)
            {
                Save(statePath, state);
                var args = RigayaEncoders.SkipFrames(native, skip);
                args[^1] = video;
                SmallBuffer(args);
                // Portable VapourSynth (Windows package): the encoder loads it from KnA's folder (--vsdir, Windows only).
                if (args.Contains("--vpy") && OperatingSystem.IsWindows() && ctx.Tools.VsPipe is { } vspipe && Path.GetDirectoryName(vspipe) is { Length: > 0 } vsdir)
                    args.InsertRange(0, ["--vsdir", vsdir]);
                job.CommandLine = new EncodePlan(args, video).CommandLine(exe);
                job.AppendLog($"Command ({name}, GPU reader): " + job.CommandLine);
                exit = await RunEncoderAsync([], exe, args, plan.Backend, workDir, ctx, line =>
                {
                    // The encoder's percentage is of what it reads: after a stop the frames written say where it is.
                    var p = RigayaEncoders.ParseProgress(line, skip == 0 ? final.OutputDuration : TimeSpan.Zero, frameRate);
                    Whole(p);
                }, job, null, ct);
                if (exit != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    job.AppendLog(L.T("{0} did not finish while reading the source itself (exit code {1}): FFmpeg decodes it instead.", name, exit));
                    TryDelete(video);
                }
                // An encoder that ends well can still have read the times wrong: a picture out of step with its sound, never in silence.
                else if (want is { } w && await VideoLength.DiffersAsync(ctx.Tools.Ffprobe, video, w, done, ct) is { } got)
                {
                    job.AppendLog(L.T("{0} wrote {1} s of video instead of {2} s while reading the source itself: FFmpeg decodes it instead.", name, Seconds(got), Seconds(w.Seconds - done)));
                    TryDelete(video);
                    exit = -1;
                }
            }
            else job.AppendLog($"{name}: FFmpeg decodes the video ({plan.PipeReason ?? "as before the stop"}).");
            if (exit != 0 && final.Hdr.Hdr10Plus == HdrCarry.Copy)
                job.AppendLog("Warning: " + L.T("HDR10+ is copied only while {0} reads the source itself: this encode keeps static HDR10.", name));

            if (exit != 0)
            {
                state = state with { Pipe = true, Start = skip > 0 ? state.Start : pipeStart };
                Save(statePath, state);
                var encoderArgs = plan.EncoderArgs.ToList();
                double from = pipeStart;
                if (skip > 0)
                {
                    // Half a frame before the first missing one: whatever the rounding of the times, never one twice or one lost.
                    double first = await FirstFrameAsync(ctx, videoTrack.File, videoMedia.StartTime, videoMedia.PrimaryVideo?.Index ?? 0, pipeStart - delay, ct) is { } t ? t + delay : pipeStart;
                    if (job.Settings.VideoFilters.Fps is > 0 and var fps) first = Math.Round(first * fps) / fps;
                    from = Math.Max(0, first + (skip - 0.5) / frameRate);
                    if (encoderArgs.IndexOf("--dolby-vision-rpu") is >= 0 and var at)
                        encoderArgs[at + 1] = await HdrMetadata.SkipRpuAsync(ctx, encoderArgs[at + 1], skip, workDir, ct);
                }
                runStart = DateTimeOffset.Now;
                exit = await EncodePipeAsync(job, ctx, baseCtx, plan, encoderArgs, new ChunkRequest(from, end) { Y4m = true }, video, workDir, Whole, null, ct);
                if (exit == 0 && want is { } w && await VideoLength.DiffersAsync(ctx.Tools.Ffprobe, video, w, done, ct) is { } got)
                {
                    job.LengthWarning = L.T("The video lasts {0} s instead of {1} s: picture and sound may be out of step.", Seconds(got + done), Seconds(w.Seconds));
                    job.AppendLog("Warning: " + job.LengthWarning);
                }
            }

            // The client went away: FFmpeg may have taken it for the end of the file. What was written is continued later.
            if (Remote.StreamRelay.StalledSince(job.SourcePath, runStart) is { } stalled) throw new InvalidOperationException(stalled);
            if (exit != 0 || FileSize(video) == 0)
            {
                try { await restTask; } catch (Exception) { /* the encode error is the one to report */ }
                return exit != 0 ? exit : -1;
            }
            // An encoder that ends well can still have written another depth than the one asked for: never in silence.
            if (plan.EncoderArgs.ToList() is var asked && asked.IndexOf("--output-depth") is >= 0 and var od && asked[od + 1] == "10"
                && await DepthAsync(ctx, video, ct) is { } wrote && !RigayaTenBit.Is10Bit(wrote))
                job.AppendLog("Warning: " + L.T("10 bit was asked for, {0} wrote {1}.", name, $"{wrote.CodecName} {wrote.Profile}, {wrote.BitDepth} bit"));
            state = state with { Parts = [.. state.Parts, new Part(video, 0, null)], Complete = true };
            Save(statePath, state);
        }
        int code = await ChunkedEncoder.AssembleAsync(job, ctx, baseCtx, final, dir, state.Parts.Select(p => p.File).ToList(), state.Start, workDir, ct, restTask,
            state.Parts.Select(p => p.Seconds).ToList());
        if (code == 0)
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        return code;
    }

    private static string Seconds(double s) => s.ToString("0.0", CultureInfo.InvariantCulture);

    private static string ExeOf(CompileContext cc, RigayaPlan plan) => cc.Options.RigayaEncoders.GetValueOrDefault(plan.Backend)
        ?? throw new InvalidOperationException(L.T("{0} is not installed: add it in Settings → Components, or choose FFmpeg as the encoder program.", RigayaEncoders.DisplayName(plan.Backend)));

    /// <summary>
    /// The encoder keeps up to 8 MB (--output-buf, its default) before writing: lost at a stop, that is half a minute of a
    /// light encode. With 1 MB next to nothing is.
    /// </summary>
    private static async Task<VideoStream?> DepthAsync(RunnerContext ctx, string file, CancellationToken ct)
    {
        try { return (await new MediaProber(ctx.Tools.Ffprobe).ProbeAsync(file, ct)).PrimaryVideo; }
        catch (InvalidOperationException) { return null; }
    }

    private static void SmallBuffer(List<string> args)
    {
        if (!args.Contains("--output-buf")) args.InsertRange(args.Count - 2, ["--output-buf", "1"]);
    }

    /// <summary>
    /// One stretch of the video through the pipe: FFmpeg decodes, filters and cuts <paramref name="chunk"/> (y4m), the
    /// encoder writes <paramref name="output"/>. Used for whole encodes and for the segments of <see cref="ChunkedEncoder"/>.
    /// </summary>
    /// <param name="log">Where the programs' messages go; null = the job's log.</param>
    internal static async Task<int> EncodePipeAsync(QueueJob job, RunnerContext ctx, CompileContext baseCtx, RigayaPlan plan, IReadOnlyList<string> encoderArgs,
        ChunkRequest chunk, string output, string workDir, Action<EncodeProgress> progress, Action<string>? log, CancellationToken ct)
    {
        var name = RigayaEncoders.DisplayName(plan.Backend);
        var exe = ExeOf(baseCtx, plan);
        var y4m = CommandBuilder.Compile(baseCtx with { Chunk = chunk });
        if (y4m.HasErrors) throw new InvalidOperationException(y4m.Issues.First(x => x.IsError).Message);
        var encArgs = RigayaEncoders.PipeArgs(encoderArgs, output);
        SmallBuffer(encArgs);
        var chain = new List<(string, IReadOnlyList<string>, string)>();
        if (y4m.Pipe is { } src)
            chain.Add(src.Command is { Count: > 0 } cmd
                ? (cmd[0], cmd.Skip(1).ToList(), "[kna-ai] ")
                : (ctx.Tools.VsPipe ?? throw new InvalidOperationException(L.T("vspipe was not found: install VapourSynth (or set KNA_VSPIPE).")),
                    Frameserver.VsPipeVideoArgs(src.Script, src.StartFrame, src.EndFrame), "[vspipe] "));
        chain.Add((ctx.Tools.Ffmpeg, y4m.Plan.Arguments.ToList(), "[ffmpeg] "));
        job.CommandLine = y4m.Plan.CommandLine(ctx.Tools.Ffmpeg) + " | " + new EncodePlan(encArgs, output).CommandLine(exe);
        lock (job) job.AppendLog($"Command ({name}, FFmpeg pipe): " + job.CommandLine);
        var parser = new ProgressParser(y4m.OutputDuration);
        return await RunEncoderAsync(chain, exe, encArgs, plan.Backend, workDir, ctx, line =>
        {
            // FFmpeg's total_size is the raw y4m stream sent to the encoder (~600 Mb/s at 1080p): the size shown
            // (and the final size estimated from it) must be the encoded file the encoder is writing.
            if (line.StartsWith("[ffmpeg] ", StringComparison.Ordinal) && parser.Feed(line[9..]) is { } pr)
                progress(pr with { SizeBytes = FileSize(output) });
        }, job, log, ct);
    }

    /// <summary>
    /// The encoder, after the programs that feed it. If NVEncC stops because it gave a frame a time before the previous one's
    /// (<see cref="RigayaEncoders.AvoidOneBFrame"/>: which presets lead there is the driver's choice), the same command runs again
    /// without B-frames, and the log says so.
    /// </summary>
    private static async Task<int> RunEncoderAsync(IReadOnlyList<(string, IReadOnlyList<string>, string)> feeders, string exe, IReadOnlyList<string> args, EncoderBackend backend,
        string workDir, RunnerContext ctx, Action<string> onLine, QueueJob job, Action<string>? log, CancellationToken ct)
    {
        void Log(string line)
        {
            if (log is not null) log(line);
            else lock (job) job.AppendLog(line);
        }
        bool order = false;
        int exit = await RunChainAsync([.. feeders, (exe, args, "")], workDir, ctx, onLine, job, ct, line =>
        {
            if (RigayaEncoders.IsFrameOrderError(line)) order = true;
            Log(line);
        });
        if (exit == 0 || !order || backend != EncoderBackend.Nvenc) return exit;
        TryDelete(args[^1]);
        var plain = RigayaEncoders.WithoutBFrames(args);
        Log(L.T("{0} could not put the B-frames in order in the file: it encodes again without them.", RigayaEncoders.DisplayName(backend)));
        Log("Command: " + new EncodePlan(plain, plain[^1]).CommandLine(exe));
        return await RunChainAsync([.. feeders, (exe, plain, "")], workDir, ctx, onLine, job, ct, Log);
    }

    // ---------------------------------------------------------------- going on after a stop

    private static string RunFile(string dir, int index) => Path.Combine(dir, $"run_{index.ToString("00000", CultureInfo.InvariantCulture)}.mkv");

    /// <summary>
    /// What an earlier run left, or null when the encode starts from the beginning. These encoders write one file and are
    /// left alone while they do (no cost, --parallel included): after a stop or a crash everything before the last closed
    /// keyframe of that file is whole, and is kept as a part of the result.
    /// </summary>
    private static async Task<State?> ContinueAsync(QueueJob job, RunnerContext ctx, CompiledJob final, string dir, string statePath, string key, double frameRate, CancellationToken ct)
    {
        State? state = null;
        try { if (File.Exists(statePath)) state = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath)); }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        var videoTrack = final.Tracks.First(t => t.Include && t.Kind == "video");
        var video = (job.ExternalMedia.GetValueOrDefault(videoTrack.File) ?? job.Media!).PrimaryVideo;
        string? why = null;
        if (state is not null && (state.Key != key || state.Backend != final.Rigaya!.Backend || !ctx.Settings.ResumableEncoding || state.Parts.Any(p => !File.Exists(p.File)))) state = null;
        if (state is { Complete: false })
        {
            var left = RunFile(dir, state.Parts.Count);
            why = Media.Discs.DiscSource.IsTitlePath(job.SourcePath) ? L.T("a disc is read from its start")
                : video?.VariableFrameRate == true || frameRate <= 0 ? L.T("the frame rate is variable")
                : final.Hdr.Hdr10Plus == HdrCarry.Copy ? L.T("the encoder copies HDR10+ only from the whole source") : null;
            if (why is null && File.Exists(left))
            {
                job.BeginStage(L.T("Recovering the part already encoded"));
                ctx.Changed(job);
                var (part, uneven) = await RecoverAsync(job, ctx, left, dir, state.Parts.Count, frameRate, ct);
                if (uneven && state.Parts.Count == 0) why = L.T("its frames are not evenly spaced");
                if (part is not null)
                {
                    state = state with { Parts = [.. state.Parts, part] };
                    Save(statePath, state);
                }
                TryDelete(left);
            }
            if (why is null && state.Parts.Count == 0) why = L.T("no complete part was written yet");
            if (why is not null)
            {
                job.AppendLog(L.T("The part already encoded can't be continued ({0}): the encode starts again from the beginning.", why));
                state = null;
            }
        }
        if (state is null)
        {
            // The audio and subtitles already made stay: they belong to the same settings and source (the folder's key).
            foreach (var f in Directory.GetFiles(dir, "*.mkv").Where(f => Path.GetFileName(f) != "rest.mkv")) TryDelete(f);
            TryDelete(statePath);
        }
        else if (state.Complete) job.AppendLog("Resuming: the video is already encoded.");
        else job.AppendLog(string.Create(CultureInfo.InvariantCulture,
            $"Resuming: {state.Parts.Sum(p => p.Frames)} frames ({state.Parts.Sum(p => p.Seconds ?? 0):0.###} s) already encoded in {state.Parts.Count} part(s)."));
        return state;
    }

    /// <summary>The whole GOPs of an interrupted encode as a file of their own, or null when there is none (uneven: because they cannot be counted).</summary>
    private static async Task<(Part? Part, bool Uneven)> RecoverAsync(QueueJob job, RunnerContext ctx, string file, string dir, int index, double frameRate, CancellationToken ct)
    {
        long frames = WholeFrames(await PacketsAsync(ctx, file, ct), frameRate);
        if (frames <= 0) return (null, frames < 0);
        var part = Path.Combine(dir, $"part_{index.ToString("00000", CultureInfo.InvariantCulture)}.mkv");
        var tmp = part + ".tmp.mkv";
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", file, "-map", "0:v:0", "-c", "copy",
            "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-f", "matroska", tmp], timeout: TimeSpan.FromHours(2), ct: ct);
        if (r.ExitCode != 0 || (await PacketsAsync(ctx, tmp, ct)).Count != frames)
        {
            job.AppendLog("The part already encoded could not be copied: " + r.StdErr.Trim());
            TryDelete(tmp);
            return (null, false);
        }
        File.Move(tmp, part, overwrite: true);
        return (new Part(part, frames, frames / frameRate), false);
    }

    private static async Task<List<(double Pts, bool Key)>> PacketsAsync(RunnerContext ctx, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", file],
            timeout: TimeSpan.FromMinutes(30), ct: ct);
        var list = new List<(double, bool)>();
        foreach (var line in r.StdOut.Split('\n'))
            if (line.Trim().Split(',') is [var t, var flags, ..] && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var pts))
                list.Add((pts, flags.Contains('K')));
        return list;
    }

    /// <summary>
    /// How many packets (in file order) at the start of an interrupted encode are complete by themselves: up to the last
    /// keyframe that nothing after it is shown before, with every frame in its place at <paramref name="rate"/>. 0 = none;
    /// -1 = the times are uneven: a source with gaps (files joined together), or the encoder's filters change the number of frames, where counting them would not say where to go on.
    /// </summary>
    internal static int WholeFrames(IReadOnlyList<(double Pts, bool Key)> packets, double rate)
    {
        if (packets.Count == 0 || rate <= 0 || !packets[0].Key) return 0;
        var after = new double[packets.Count];   // the earliest time from this packet on
        double min = double.MaxValue;
        for (int i = packets.Count - 1; i >= 0; i--) after[i] = min = Math.Min(min, packets[i].Pts);
        double start = packets[0].Pts;
        var before = new double[packets.Count];   // the latest time before this packet
        double max = double.MinValue;
        for (int i = 0; i < packets.Count; i++) { before[i] = max; max = Math.Max(max, packets[i].Pts); }
        for (int k = packets.Count - 1; k > 0; k--)
        {
            if (!packets[k].Key || after[k] < packets[k].Pts || before[k] >= packets[k].Pts) continue;
            var times = packets.Take(k).Select(p => p.Pts).Order().ToList();
            bool inPlace = Math.Abs(packets[k].Pts - start - k / rate) < 0.5 / rate;
            for (int i = 0; inPlace && i < k; i++) inPlace = Math.Abs(times[i] - start - i / rate) < 0.5 / rate;
            return inPlace ? k : -1;
        }
        return 0;
    }

    /// <summary>The time of the first video frame at or after <paramref name="from"/> (the source's own timeline).</summary>
    private static async Task<double?> FirstFrameAsync(RunnerContext ctx, string file, double begin, int stream, double from, CancellationToken ct)
    {
        if (Frameserver.KindOf(file) != FrameserverKind.None) return null;
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffprobe, ["-v", "error", "-select_streams", stream.ToString(CultureInfo.InvariantCulture),
            "-read_intervals", CommandBuilder.Sec(begin + Math.Max(0, from)) + "%+3", "-show_entries", "packet=pts_time", "-of", "csv=p=0", file], timeout: TimeSpan.FromMinutes(2), ct: ct);
        var times = r.StdOut.Split('\n').Select(l => double.TryParse(l.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t - begin : double.NaN)
            .Where(t => t >= from - 0.001).ToList();
        return times.Count > 0 ? times.Min() : null;
    }

    /// <summary>Frames per second of the encoded video, exact ("24000/1001"): a film has enough frames for 23.976 to be wrong.</summary>
    private static double ExactRate(JobSettings s, VideoStream? video)
    {
        if (s.VideoFilters.Fps is > 0 and var fps) return fps;
        if (video?.FrameRateRational?.Split('/') is [var n, var d] && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && num > 0 && den > 0) return num / den;
        return video?.FrameRate is > 0 and var r ? r : 25;
    }

    private static void Save(string path, State st)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(st));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Runs processes connected stdout → stdin (the last one's stdout is discarded). Every stderr line goes to
    /// <paramref name="onLine"/> with the step's prefix; lines that aren't progress go to the job log.
    /// </summary>
    internal static async Task<int> RunChainAsync(IReadOnlyList<(string Exe, IReadOnlyList<string> Args, string Prefix)> steps, string workDir,
        RunnerContext ctx, Action<string> onLine, QueueJob job, CancellationToken ct, Action<string>? log = null)
    {
        log ??= line => { lock (job) job.AppendLog(line); };
        var procs = new List<Process>();
        var copies = new List<Task>();
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var (exe, args, prefix) = steps[i];
                var psi = ProcessRunner.CreateStartInfo(exe, args, workDir);
                psi.RedirectStandardInput = true;
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                bool last = i == steps.Count - 1;
                p.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not { Length: > 0 } d) return;
                    var line = prefix + d;
                    onLine(line);
                    if (!ProgressParser.IsProgressLine(d) && RigayaEncoders.ParseProgress(d, TimeSpan.Zero, 0) is null)
                        log(line);
                };
                if (last) p.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 } d) log(prefix + d); };
                p.Start();
                JobRunner.SetPriority(p, ctx.Settings.Priority);
                ctx.Processes.Add(p);
                procs.Add(p);
                p.BeginErrorReadLine();
                if (last) p.BeginOutputReadLine();
                if (i == 0) p.StandardInput.Close();
                else
                {
                    var from = procs[i - 1];
                    var to = p;
                    copies.Add(Task.Run(async () =>
                    {
                        try { await from.StandardOutput.BaseStream.CopyToAsync(to.StandardInput.BaseStream, 1 << 22); }
                        catch (IOException) { /* the reader stopped */ }
                        catch (ObjectDisposedException) { }
                        finally { try { to.StandardInput.Close(); } catch (IOException) { } }
                    }));
                }
            }
            using var reg = ct.Register(() => { foreach (var p in procs) ProcessControl.KillTree(p); });
            var lastProc = procs[^1];
            await lastProc.WaitForExitAsync(CancellationToken.None);
            lastProc.WaitForExit();
            // The encoder stopped: the producers have nobody to write to.
            var killed = new HashSet<Process>();
            foreach (var p in procs.Take(procs.Count - 1))
                if (!p.HasExited && !p.WaitForExit(lastProc.ExitCode == 0 ? 5000 : 0)) { killed.Add(p); ProcessControl.KillTree(p); }
            await Task.WhenAll(copies);
            ct.ThrowIfCancellationRequested();
            // FFmpeg failing (the step that feeds the encoder) leaves the video incomplete even if the encoder ended cleanly.
            if (lastProc.ExitCode == 0 && procs.Count >= 2 && procs[^2] is var feeder && !killed.Contains(feeder) && feeder.ExitCode != 0)
                return feeder.ExitCode;
            return lastProc.ExitCode;
        }
        finally
        {
            foreach (var p in procs) { ctx.Processes.Remove(p); p.Dispose(); }
        }
    }

    private static long FileSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
