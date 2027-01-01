using System.Diagnostics;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

public sealed record RunnerContext(
    FfmpegTools Tools,
    AppSettings Settings,
    SettingsStore Store,
    ProcessGroup Processes,
    Action<QueueJob> Changed,
    Func<QueueJob, string, Music.SubsonicClient?>? Subsonic = null,
    Func<QueueJob, string, Music.ISubsonicFolder?>? SubsonicFolder = null,
    Func<QueueJob, Music.FingerprintSource?>? Fingerprints = null);

/// <summary>Runs a single job end to end: probe → validate → prepare → encode → verify → log → clean up.</summary>
public static class JobRunner
{
    public static async Task RunAsync(QueueJob job, RunnerContext ctx, CancellationToken ct)
    {
        if (job.Music is not null)
        {
            await Music.MusicRunner.RunAsync(job, ctx, ct);
            return;
        }
        // next to the source (hidden ".kna-work") or in the data folder: WorkFolders decides
        string workDir = WorkFolders.Temp(job, ctx.Store);
        job.ResetForRun();
        job.Status = JobStatus.Running;
        job.StartedAt = DateTimeOffset.Now;
        ctx.Changed(job);
        string? createdFolder = null;

        try
        {
            if (!KnA.Core.Media.Discs.DiscSource.Exists(job.SourcePath)) throw new FileNotFoundException(L.T("Source file not found."), job.SourcePath);

            job.BeginStage(L.T("Analysing"));
            ctx.Changed(job);
            var prober = MediaProber.For(ctx.Tools);
            var probed = await prober.ProbeAsync(job.SourcePath, ct);
            // Of a video the server encoded only Dolby Vision / HDR10+ still depend on the picture (cropped, frames removed).
            bool analyse = job.Received is null || probed.PrimaryVideo?.Hdr is { IsDolbyVision: true } or { HasHdr10Plus: true };
            if (job.Media?.PrimaryVideo?.Scan is { } known && probed.PrimaryVideo is { } pv) pv.Scan = known;
            else if (analyse) await ScanDetector.ApplyAsync(ctx.Tools.Ffmpeg, probed, ct);
            if (job.Media?.PrimaryVideo?.DetectedCrop is { } bars && probed.PrimaryVideo is { } pc) pc.DetectedCrop = bars;
            else if (analyse && job.Settings.VideoFilters is { Crop: null, AutoCrop: true }) await CropDetector.ApplyAsync(ctx.Tools.Ffmpeg, probed, ct);
            job.Media = probed;
            if (probed.PrimaryVideo?.Scan is { } scan) job.AppendLog("Scan analysis (idet): " + scan);
            if (probed.PrimaryVideo?.DetectedCrop is { IsEmpty: false } dc)
                job.AppendLog($"Black bars found over the film: {dc.Left}/{dc.Top}/{dc.Right}/{dc.Bottom} (left/top/right/bottom)"
                              + (job.Settings.VideoFilters is { Crop: null, AutoCrop: true } ? ", cut automatically." : "."));
            if (job.Received is null) EnsureFrameserverScript(job, ctx.Store, ctx.Settings);
            await ProbeExternalsAsync(job, prober, ct);
            if (job.ScriptNote is { } note) job.AppendLog(note);
            job.AppendLog($"KnA {AppInfo.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            job.AppendLog($"Source: {job.SourcePath}");
            job.AppendLog($"Media: {job.Media.Summary}");
            if (job.Media.Ignored.Count > 0)
                job.AppendLog("Ignored streams: " + string.Join(", ", job.Media.Ignored.Select(s => $"#{s.Index} {s.Kind} {s.CodecName}")));
            foreach (var ext in job.Edit.ExternalFiles) job.AppendLog("External: " + ext);

            var s = job.Settings;
            var p = s.ProfileDefinition;
            ctx = WithBestBuild(ctx, s, job);
            ctx = await EnsureQaacAsync(job, ctx, ct);

            if (p.IsKeyframes)
            {
                job.BeginStage(L.T("Generating keyframes"));
                ctx.Changed(job);
                job.OutputPath = await KeyframeGenerator.RunAsync(job, ctx, ct);
                Complete(job, JobStatus.Done, null, ctx);
                return;
            }

            if (p.IsDemux)
            {
                createdFolder = await RunDemuxAsync(job, ctx, ct);
                Complete(job, JobStatus.Done, null, ctx);
                return;
            }

            // ------------------------------------------------------------ validate
            var baseCtx = BuildContext(job, ctx);
            var check = CommandBuilder.Compile(baseCtx);
            if (job.ReturnPieces && PiecesBlocker(job, baseCtx, check) is { } blocker)
                throw new InvalidOperationException(L.T("The server has no room for the result, and this video can't be sent back in pieces: {0}. Free space on the server and send it again, or encode it on your computer.", blocker));
            job.Issues = job.WithReaderIssue(check.Issues);
            job.HdrSummary = check.Hdr.Summary;
            foreach (var i in job.Issues) job.AppendLog((i.IsError ? "ERROR: " : "Warning: ") + i.Message);
            if (check.HasErrors) throw new InvalidOperationException(check.Issues.First(i => i.IsError).Message);
            job.AppendLog("HDR: " + check.Hdr.Summary);
            foreach (var d in check.Hdr.Details) job.AppendLog("  " + d);

            if (job.ReturnPieces) CheckDestination(WorkFolders.Chunks(job, ctx.Store), job.Media, PiecesRoom);
            else CheckDestination(Path.GetDirectoryName(check.Plan.OutputPath)!, job.Media);

            // ------------------------------------------------------------ prepare
            Directory.CreateDirectory(workDir);
            if (!job.ReturnPieces) baseCtx = await OcrSubtitlesAsync(job, baseCtx, check.Container, workDir, ctx, ct);
            PreparedSubtitles? subs = null;
            var burnTrack = check.Tracks.FirstOrDefault(t => t.Burn && t.Kind == "subtitle");
            if (burnTrack is not null && p.UsesVideoFilters && job.Received is null)
            {
                job.BeginStage(L.T("Preparing subtitles"));
                ctx.Changed(job);
                subs = await PrepareSubtitlesAsync(job, burnTrack, check.Tracks, workDir, ctx, ct);
            }

            HdrSideFiles? sideFiles = null;
            // With pieces the client adds Dolby Vision / HDR10+ to the finished file, from its own source.
            if (!job.ReturnPieces && (check.Hdr.UseDolbyVisionRpu || check.Hdr.UseHdr10PlusJson))
            {
                job.BeginStage(L.T("Extracting HDR metadata"));
                ctx.Changed(job);
                sideFiles = await HdrMetadata.PrepareAsync(job, check.Hdr, workDir, ctx, ct);
            }

            if (baseCtx.Upscale is { ModelPath: { } model, ModelKnown: true } && !File.Exists(model))
            {
                job.BeginStage(L.T("Downloading the AI model"));
                ctx.Changed(job);
                job.AppendLog("AI model: downloading " + Path.GetFileName(model));
                await Ai.UpscaleModels.EnsureAsync(job.Settings.Upscale.Model, ctx.Store.DataDirectory,
                    new Progress<double>(pc => { job.StagePercent = Math.Clamp(pc, 0, 100); ctx.Changed(job); }), ct);
            }

            if (!job.ReturnPieces)   // with pieces the audio is made on the client, which has the source
            {
                var scriptAudio = await RenderScriptAudioAsync(check.Tracks, workDir, ctx, job, ct);
                baseCtx = baseCtx with { ScriptAudio = scriptAudio };
                var preEncoded = await PreEncodeExternalAudioAsync(job, baseCtx, check, workDir, ctx, ct);
                baseCtx = baseCtx with { PreEncodedAudio = preEncoded };
            }
            var full = baseCtx with { Burn = subs, HdrFiles = sideFiles };
            var compiled = CommandBuilder.Compile(full);
            if (compiled.HasErrors) throw new InvalidOperationException(compiled.Issues.First(i => i.IsError).Message);
            if (job.ReturnPieces)
            {
                await ReturnPiecesAsync(job, ctx, baseCtx with { Burn = subs }, compiled, workDir, ct);
                return;
            }
            job.OutputPath = compiled.Plan.OutputPath;
            job.CommandLine = compiled.Plan.CommandLine(ctx.Tools.Ffmpeg);
            job.AppendLog("");
            // With NVEncC/QSVEncC/VCEEncC the FFmpeg-only command is never run: the runner logs the real ones
            // (one command per step), so the log no longer shows two different video encoders.
            if (compiled.Rigaya is null && job.Received is null) job.AppendLog("Command: " + job.CommandLine);
            // Nothing disappears silently: the tracks left out (profile, track rules or the user's choice) are listed.
            var skipped = compiled.Tracks.Where(t => !t.Include && !t.Burn && t.Kind is "audio" or "subtitle").ToList();
            if (skipped.Count > 0)
                job.AppendLog(L.T("Tracks not included (enable them in Tracks): {0}", string.Join(", ", skipped.Select(t =>
                    $"#{t.Stream} {t.Kind} {t.Codec}{(t.Language is { Length: > 0 } lg ? " " + lg : "")}{(t.Title is { Length: > 0 } ti ? " \"" + ti + "\"" : "")}"))));
            job.AppendLog("");
            if (p.IsImages)
            {
                Directory.CreateDirectory(compiled.Plan.OutputPath);
                createdFolder = compiled.Plan.OutputPath;
            }
            else Directory.CreateDirectory(Path.GetDirectoryName(compiled.Plan.OutputPath)!);

            // ------------------------------------------------------------ run
            job.BeginStage(p.IsRemux ? L.T("Remuxing") : p.IsImages ? L.T("Exporting images") : L.T("Encoding"));
            ctx.Changed(job);
            bool videoCopied = compiled.Tracks.FirstOrDefault(t => t.Include && t.Kind == "video")?.CopyVideo == true;
            // What an encode writes in the working folder goes before the file is encoded again.
            var prepared = Directory.EnumerateFileSystemEntries(workDir).ToHashSet();
            Task<int> EncodeAsync() => job.Received is { } got
                ? ChunkedEncoder.AssembleAsync(job, ctx, baseCtx, compiled, got.Folder, got.Files, got.Start, workDir, ct)
                : job.Edit.IsMultiSegment
                ? RunSegmentsAsync(job, ctx, full, compiled, workDir, ct)
                : compiled.Rigaya is not null
                ? RigayaRunner.RunAsync(job, ctx, full, compiled, workDir, ct)
                : ResumableEncoder.CanUse(job, compiled, ctx.Settings)
                ? ResumableEncoder.RunAsync(job, ctx, full, compiled, workDir, ct)
                : s.Chunks.Enabled && p.EncodesVideo && !videoCopied
                ? ChunkedEncoder.RunAsync(job, ctx, full, compiled, workDir, ct)
                // The encoder can't write resumable pieces: the segment logic with one worker, one segment at a time,
                // so a stop or a crash still only loses the segment being encoded.
                : ChunkedEncoder.CanResumeOneByOne(job, compiled, ctx.Settings)
                ? ChunkedEncoder.RunAsync(job, ctx, full, compiled, workDir, ct,
                    s.Chunks with { Enabled = true, Workers = 1 })
                : RunFfmpegWithProgressAsync(job, compiled.Plan.Arguments, workDir, compiled.OutputDuration, ctx, ct, compiled.Pipe);

            var hdrWarnings = new List<string>();
            string? overLimit = null;
            (long Video, int Kbps)? before = null;
            var tries = new List<string>();
            while (true)
            {
                int exit = await EncodeAsync();
                if (exit != 0)
                {
                    Cleanup(job.OutputPath, createdFolder);
                    Complete(job, JobStatus.Error, LastError(job.Log) ?? L.T("FFmpeg exited with code {0}.", exit), ctx);
                    return;
                }

                if (KnA.Core.Remote.StreamRelay.StalledSince(job.SourcePath, job.StartedAt!.Value) is { } stalled)
                    throw new InvalidOperationException(stalled);   // FFmpeg took the client's absence for the end of the file

                // Dolby Vision / HDR10+ the encoder couldn't take: injected into the finished HEVC; Dolby Vision's
                // configuration record written with mkvmerge when the encoder left it out.
                if ((compiled.Hdr.NeedsInjection || compiled.Hdr.DolbyVision != HdrCarry.None) && File.Exists(job.OutputPath))
                {
                    hdrWarnings = await HdrMetadata.FinishAsync(job, compiled, sideFiles ?? new HdrSideFiles(null, null), workDir, ctx, ct);
                    foreach (var w in hdrWarnings) job.AppendLog("Warning: " + w);
                }

                // The maximum size is a promise: an encoder that missed the bitrate it was given is asked again for less.
                if (p.IsImages || SizePlanner.For(full) is not { } budget) break;
                long limit = (long)SizePlanner.MiB(s.Encoder.TargetSizeMB!.Value);
                long size = File.Exists(job.OutputPath) ? new FileInfo(job.OutputPath).Length : 0;
                int kbps = full.SizeKbps ?? budget.EffectiveKbps;
                tries.Add($"{kbps} kb/s → {Megabytes(size, s, up: true)} MB");
                if (size <= limit) break;
                int retry = (ChunkedEncoder.SizeFix(job)?.Retries ?? 0) + 1;
                bool again = job.Received is null && !videoCopied;
                long video = again ? await VideoBytesAsync(ctx, job.OutputPath, ct) : 0;
                int? lower = again ? SizePlanner.Lower(kbps, size, video, limit, retry, before) : null;
                if (lower is not { } next)
                {
                    overLimit = L.T("The file is {0} MB, over the limit of {1} MB.", Megabytes(size, s, up: true), Megabytes(limit, s, up: false));
                    job.AppendLog("Warning: " + overLimit);
                    break;
                }
                job.AppendLog(L.T("The file came out at {0} MB, over the limit of {1} MB: it is encoded again with the video at {2} kb/s instead of {3}.",
                    Megabytes(size, s, up: true), Megabytes(limit, s, up: false), next, kbps));
                job.SizeFix = new SizeFix(ChunkedEncoder.PlainKey(job), next, retry);
                job.StagePrefix = L.T("Again, to fit the size");
                File.Delete(job.OutputPath);
                foreach (var left in Directory.EnumerateFileSystemEntries(workDir).Where(x => !prepared.Contains(x)).ToList())
                    if (Directory.Exists(left)) TryDeleteDirectory(left); else File.Delete(left);
                hdrWarnings.Clear();
                before = (video, kbps);
                full = full with { SizeKbps = next };
                compiled = CommandBuilder.Compile(full);
                if (compiled.HasErrors) throw new InvalidOperationException(compiled.Issues.First(i => i.IsError).Message);
                job.OutputPath = compiled.Plan.OutputPath;
                job.CommandLine = compiled.Plan.CommandLine(ctx.Tools.Ffmpeg);
                if (compiled.Rigaya is null) job.AppendLog("Command: " + job.CommandLine);
                job.BeginStage(L.T("Encoding"));
                ctx.Changed(job);
            }
            job.StagePrefix = null;
            // Every go in one line: a long log is cut in the middle, and the ones before the last would be lost with it.
            if (tries.Count > 1) job.AppendLog(L.T("Encoded {0} times to fit the size: {1}.", tries.Count, string.Join(", ", tries)));

            // ------------------------------------------------------------ verify
            job.BeginStage(L.T("Checking the result"));
            ctx.Changed(job);
            if (p.IsImages)
            {
                int n = Directory.Exists(createdFolder) ? Directory.GetFiles(createdFolder).Length : 0;
                if (n == 0) throw new InvalidOperationException(L.T("No image was written."));
                job.AppendLog($"{n} images written.");
            }
            else if (!File.Exists(job.OutputPath) || new FileInfo(job.OutputPath).Length == 0)
                throw new InvalidOperationException(L.T("FFmpeg finished but the output file is empty."));

            var warnings = new List<string>();
            if (job.Log.Contains("Glyph 0x", StringComparison.Ordinal)) warnings.Add(L.T("Some glyphs were missing from the fonts."));
            warnings.AddRange(compiled.Issues.Where(i => !i.IsError).Select(i => i.Message));
            warnings.AddRange(hdrWarnings);
            if (overLimit is not null) warnings.Add(overLimit);
            if (job.LengthWarning is { } length) warnings.Add(length);
            job.LostSomething = hdrWarnings.Count > 0 || job.LengthWarning is not null || compiled.Issues.Any(i => i.Loss) || job.Log.Contains("Glyph 0x", StringComparison.Ordinal);
            Complete(job, warnings.Count == 0 ? JobStatus.Done : JobStatus.Warning, warnings.Count == 0 ? null : string.Join(" ", warnings.Distinct()), ctx);
        }
        catch (OperationCanceledException)
        {
            Cleanup(job.OutputPath, createdFolder);
            Complete(job, JobStatus.Stopped, L.T("Stopped by user."), ctx);
        }
        catch (Exception ex)
        {
            Cleanup(job.Status == JobStatus.Running ? job.OutputPath : null, createdFolder);
            job.AppendLog("ERROR: " + ex);
            Complete(job, JobStatus.Error, ex.Message, ctx, ex);
        }
        finally
        {
            TryDeleteDirectory(workDir);
            WorkFolders.TidyUp(job);
            WriteLogFile(job, ctx.Store);
        }
    }

    /// <summary>Bytes of the video in a finished file, without its container (0 = could not be read).</summary>
    private static async Task<long> VideoBytesAsync(RunnerContext ctx, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffprobe, ["-v", "error", "-select_streams", "V:0", "-show_entries", "packet=size", "-of", "csv=p=0", file],
            timeout: TimeSpan.FromMinutes(30), ct: ct);
        long total = 0;
        foreach (var line in r.StdOut.Split('\n'))
            if (long.TryParse(line.Trim().TrimEnd(','), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) total += n;
        return total;
    }

    /// <summary>A size as the person set its limit: decimal megabytes in quick mode (as apps state them), else Windows' MB (MiB).</summary>
    private static string Megabytes(long bytes, JobSettings s, bool up)
    {
        double mb = bytes / (s.Quick is { SizeMb: > 0 } ? 1e6 : 1024.0 * 1024.0);
        return (up ? Math.Ceiling(mb * 100) / 100 : mb).ToString(up ? "0.##" : "0.#", System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>Room the server needs for the pieces of a job: the ones being written and waiting, never the whole result.</summary>
    internal const long PiecesRoom = 256L << 20;

    /// <summary>
    /// Only the video, in pieces that go back to the client as they are finished (<see cref="ResultPieces"/>): the
    /// result never exists on this server. The job ends when the last piece is written; the client takes the ones left.
    /// </summary>
    private static async Task ReturnPiecesAsync(QueueJob job, RunnerContext ctx, CompileContext cc, CompiledJob compiled, string workDir, CancellationToken ct)
    {
        job.AppendLog("The server has no room for the result: the encoded video goes back to the client in pieces, which makes the file there.");
        job.BeginStage(L.T("Encoding"));
        ctx.Changed(job);
        int exit = ResumableEncoder.CanUse(job, compiled, ctx.Settings)
            ? await ResumableEncoder.RunAsync(job, ctx, cc, compiled, workDir, ct)
            : await ChunkedEncoder.RunAsync(job, ctx, cc, compiled, workDir, ct,
                job.Settings.Chunks.Enabled ? null : job.Settings.Chunks with { Enabled = true, Workers = 1 });
        if (exit != 0)
        {
            Complete(job, JobStatus.Error, LastError(job.Log) ?? L.T("FFmpeg exited with code {0}.", exit), ctx);
            return;
        }
        job.OutputPath = ResultPieces.FolderFor(job, ctx.Store);
        Complete(job, JobStatus.Done, L.T("The video is encoded: the computer that sent it takes the last pieces and makes the file."), ctx);
    }

    /// <summary>
    /// Why the video of this job can't go back in pieces, or null. Also refused: metadata a single encode would keep and
    /// pieces would lose (Dolby Vision profile 5, a variable frame rate with dynamic metadata) — said, never dropped.
    /// </summary>
    private static string? PiecesBlocker(QueueJob job, CompileContext cc, CompiledJob check)
    {
        if (ResultPieces.Blocker(job.Settings, job.Edit) is { } why) return why;
        if (check.HasErrors) return null;   // the job's own error is the one to say
        // The frames reach these encoders on a pipe without their times, a constant rate: each piece would round it, and
        // over a film the sound would drift.
        if (check.Rigaya is { } plan && job.Media?.PrimaryVideo?.VariableFrameRate == true)
            return L.T("its frame rate is variable (choose FFmpeg as the encoder program instead of {0})", RigayaEncoders.DisplayName(plan.Backend));
        var whole = CommandBuilder.Compile(cc with { InPieces = false }).Hdr;
        return whole.DolbyVision != HdrCarry.None && check.Hdr.DolbyVision == HdrCarry.None ? L.T("its Dolby Vision would be lost")
            : whole.Hdr10Plus != HdrCarry.None && check.Hdr.Hdr10Plus == HdrCarry.None ? L.T("its HDR10+ would be lost") : null;
    }

    private static int _qaacTried;

    /// <summary>
    /// qaac without a manual step (Windows): the first job that would encode AAC with fdkaac only because Apple's
    /// CoreAudioToolbox is missing installs it by itself — extracted on this computer from Apple's own iTunes installer,
    /// never redistributed — and then uses qaac. Tried once per session; on failure fdkaac simply goes on.
    /// </summary>
    private static async Task<RunnerContext> EnsureQaacAsync(QueueJob job, RunnerContext ctx, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || ctx.Tools.Qaac is not null || Volatile.Read(ref _qaacTried) != 0) return ctx;
        var p = job.Settings.ProfileDefinition;
        if (!p.UsesAudio || p.IsImages || p.IsDemux || p.IsKeyframes) return ctx;
        try
        {
            var cc = BuildContext(job, ctx);
            var c = CommandBuilder.Compile(cc);
            var media = new Dictionary<string, MediaInfo>(job.ExternalMedia) { [job.SourcePath] = job.Media! };
            bool needed = c.Tracks.Where(t => t.Include && t.Kind == "audio").Any(t => TrackPlanner.Lookup(t, media) is AudioStream a
                && AudioPlanner.PlanTrack(t, a, cc.Settings, c.Container, cc.Options.AudioEncoders).Encoder == AudioEncoderSet.Fdkaac);
            if (!needed || Interlocked.Exchange(ref _qaacTried, 1) != 0) return ctx;
            job.BeginStage(L.T("Installing qaac (Apple AAC)"));
            ctx.Changed(job);
            job.AppendLog(L.T("qaac: Apple's CoreAudioToolbox is extracted on this computer from Apple's iTunes installer (first AAC encode)."));
            await new ComponentManager(ctx.Store.DataDirectory).InstallAsync("qaac",
                new Progress<double>(pc => { job.StagePercent = Math.Clamp(pc, 0, 100); ctx.Changed(job); }),
                new Progress<string>(l => job.AppendLog("  " + l)), ct);
            if (FfmpegLocator.LocateQaac(ctx.Store.DataDirectory) is { } qaac) return ctx with { Tools = ctx.Tools with { Qaac = qaac } };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            job.AppendLog("Warning: " + L.T("qaac could not be installed ({0}): fdkaac is used.", ex.Message));
        }
        return ctx;
    }

    /// <summary>
    /// Several kept parts joined into one file: every part is made with the job's own command (cut to that part,
    /// no chapters) in the working folder, then the parts are joined without re-encoding (concat demuxer) and
    /// the chapters, moved onto the joined timeline, are added.
    /// </summary>
    private static async Task<int> RunSegmentsAsync(QueueJob job, RunnerContext ctx, CompileContext cc, CompiledJob full, string workDir, CancellationToken ct)
    {
        // The size target is for the whole file: resolved before the parts change the trim (and so the duration).
        cc = SizePlanner.Resolve(cc);
        var parts = job.Edit.KeptParts(job.Media!.Duration.TotalSeconds);
        var ext = full.Container is "mp4" or "mov" or "mkv" or "webm" or "avi" or "ts" or "mxf" ? full.Container : "mkv";
        var files = new List<string>();
        for (int i = 0; i < parts.Count; i++)
        {
            var (start, end) = parts[i];
            var file = Path.Combine(workDir, $"part{i + 1:000}.{ext}");
            var partCtx = cc with
            {
                Edit = cc.Edit with { Segments = null, TrimStart = start > 0.0005 ? start : null, TrimEnd = end, KeepChapters = false },
                ForcedOutputPath = file,
                ChaptersFile = null,
                HdrFiles = null,   // the whole edited metadata is injected after the join
            };
            var c = CommandBuilder.Compile(partCtx);
            if (c.HasErrors) throw new InvalidOperationException(c.Issues.First(x => x.IsError).Message);
            job.BeginStage(L.T("Encoding segment {0} of {1}", i + 1, parts.Count));
            ctx.Changed(job);
            job.AppendLog($"Segment {i + 1}/{parts.Count}: {start:0.###}s → {end:0.###}s");
            job.AppendLog("Command: " + c.Plan.CommandLine(ctx.Tools.Ffmpeg));
            int exit = await RunFfmpegWithProgressAsync(job, c.Plan.Arguments, workDir, c.OutputDuration, ctx, ct, c.Pipe);
            if (exit != 0) return exit;
            if (!File.Exists(file)) throw new InvalidOperationException(L.T("FFmpeg finished but the output file is empty."));
            files.Add(file);
        }

        job.BeginStage(L.T("Joining segments"));
        ctx.Changed(job);
        var list = Path.Combine(workDir, "parts.txt");
        await File.WriteAllLinesAsync(list, files.Select(f => "file '" + f.Replace("'", "'\\''") + "'"), ct);
        var args = new List<string> { "-hide_banner", "-nostdin", "-n", "-f", "concat", "-safe", "0", "-i", list };
        var chapters = Encoding.Chapters.Remap(Encoding.Chapters.Effective(job.Media!, job.Edit), parts);
        if (chapters.Count > 0)
        {
            var chapFile = Encoding.Chapters.Write(Path.Combine(workDir, "chapters.txt"), chapters, full.OutputDuration.TotalSeconds);
            args.AddRange(["-f", "ffmetadata", "-i", chapFile, "-map_chapters", "1"]);
        }
        else args.AddRange(["-map_chapters", "-1"]);
        args.AddRange(["-map", "0", "-c", "copy", "-map_metadata", "0", "-max_muxing_queue_size", "4096"]);
        switch (full.Container)
        {
            case "mp4" or "mov": args.AddRange(["-movflags", "+faststart"]); break;
            case "avi": args.AddRange(["-f", "avi"]); break;
            case "ts": args.AddRange(["-f", "mpegts"]); break;
            case "webm": args.AddRange(["-f", "webm"]); break;
            case "mxf": args.AddRange(["-f", "mxf"]); break;
        }
        args.AddRange(CommandBuilder.ProgressArgs);
        args.Add(full.Plan.OutputPath);
        job.AppendLog("Join: " + new EncodePlan(args, full.Plan.OutputPath).CommandLine(ctx.Tools.Ffmpeg));
        return await RunFfmpegWithProgressAsync(job, args, workDir, full.OutputDuration, ctx, ct);
    }

    /// <summary>Writes the edited chapters of a job (FFmetadata) and returns the file, or null when the source's chapters are used.</summary>
    public static string? WriteChaptersFile(QueueJob job, string? dataDirectory)
    {
        if (job.Media is null || !job.Edit.KeepChapters || job.Edit.Chapters is null || job.Edit.IsMultiSegment) return null;
        var dir = Path.Combine(dataDirectory ?? Path.GetTempPath(), "temp", "chapters");
        try
        {
            return Encoding.Chapters.Write(Path.Combine(dir, job.Id.ToString("N") + ".txt"), job.Edit.Chapters, job.Media.Duration.TotalSeconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Picture subtitles chosen as text (track output "ocr", or the preset's "convert picture subtitles") are read
    /// with OCR first: each becomes an SRT file that replaces the track, with its language, title and flags.
    /// </summary>
    private static async Task<CompileContext> OcrSubtitlesAsync(QueueJob job, CompileContext cc, string container, string workDir, RunnerContext ctx, CancellationToken ct)
    {
        var media = new Dictionary<string, MediaInfo>(cc.Media) { [cc.Source.Path] = cc.Source };
        var tracks = (cc.Edit.Tracks ?? TrackPlanner.Default(cc.Source, cc.Settings)).ToList();
        var wanted = tracks.Select((t, i) => (t, i))
            .Where(x => x.t.Include && x.t.Kind == "subtitle" && TrackPlanner.Lookup(x.t, media) is SubtitleStream st
                        && Ocr.SubtitleOcr.Wanted(x.t, cc.Settings, st, container) && Ocr.SubtitleOcr.CanRead(st.CodecName))
            .ToList();
        if (wanted.Count == 0) return cc;
        var options = ctx.Settings.Ocr ?? new Ocr.OcrOptions();
        var tesseract = Ocr.SubtitleOcr.LocateTesseract(ctx.Store.DataDirectory);
        var prober = new MediaProber(ctx.Tools.Ffprobe);
        var done = new Dictionary<string, (string Srt, int Count)>();
        foreach (var (t, i) in wanted)
        {
            // A copy of a track already read (the same subtitle in two formats) reuses its text.
            if (done.TryGetValue(t.SourceKey, out var prev))
            {
                if (prev.Count == 0) { tracks[i] = t with { Include = false }; continue; }
                tracks[i] = t with { File = prev.Srt, Stream = media[prev.Srt].Subtitles.FirstOrDefault()?.Index ?? 0, Codec = "subrip", Output = null };
                continue;
            }
            job.BeginStage(L.T("Subtitle OCR ({0})", t.Language ?? "und"));
            ctx.Changed(job);
            var srt = Path.Combine(workDir, $"ocr-{i}.srt");
            var progress = new Progress<double>(pc => { job.StagePercent = Math.Clamp(pc, 0, 100); ctx.Changed(job); });
            var codec = (TrackPlanner.Lookup(t, media) as SubtitleStream)?.CodecName;
            var r = await Ocr.SubtitleOcr.RecognizeAsync(ctx.Tools.Ffmpeg, tesseract ?? "", ctx.Store.DataDirectory, t.File, t.Stream, t.Language, srt, workDir,
                progress, line => job.AppendLog(line), ct, codec, options with { Language = null });
            if (r.Subtitles == 0)
            {
                // Nothing to probe either: FFprobe refuses an empty file, and the whole job would stop for it.
                job.AppendLog(L.T("OCR: no text found in track #{0}: it is left out.", t.Stream));
                done[t.SourceKey] = (srt, 0);
                tracks[i] = t with { Include = false };
                continue;
            }
            var m = await prober.ProbeAsync(srt, ct, requireVideo: false);
            media[srt] = m;
            done[t.SourceKey] = (srt, r.Subtitles);
            tracks[i] = t with { File = srt, Stream = m.Subtitles.FirstOrDefault()?.Index ?? 0, Codec = "subrip", Output = null };
        }
        job.Progress = null;
        media.Remove(cc.Source.Path);
        return cc with { Edit = cc.Edit with { Tracks = tracks }, Media = media };
    }

    public static CompileContext BuildContext(QueueJob job, RunnerContext ctx) => BuildContext(job, ctx.Settings, ctx.Tools, ctx.Store.DataDirectory);

    public static CompileContext BuildContext(QueueJob job, AppSettings settings, FfmpegTools? tools, string? dataDirectory = null)
    {
        var media = new Dictionary<string, MediaInfo>(job.ExternalMedia) { [job.SourcePath] = job.Media! };
        var caps = settings.Capabilities;
        var edit = job.Edit.Tracks is null && FrameserverMedia(job) is { } fs
            ? job.Edit with { Tracks = TrackPlanner.Default(job.Media!, job.Settings, frameserver: fs) }
            // A plan made in the editor before the script existed (or without it): the script's video takes its place.
            : job.Edit.Tracks is { } own
            ? job.Edit with { Tracks = [.. EditorModel.ScriptTracks(job, job.Settings, own, automatic: false)] }
            : job.Edit;
        // The video was encoded by the server: this computer's GPU, encoders and upscalers have no part in it.
        bool received = job.Received is not null;
        return new CompileContext
        {
            Source = job.Media!,
            Media = media,
            Settings = received ? job.Settings with { Upscale = new(), Encoder = job.Settings.Encoder with { Program = EncoderProgram.FFmpeg } } : job.Settings,
            Edit = edit,
            InPieces = job.ReturnPieces || received,
            SizeKbps = ChunkedEncoder.SizeFix(job)?.Kbps,
            Options = new BuildOptions
            {
                OutputDirectory = settings.OutputDirectory,
                NameTemplate = settings.OutputNameTemplate,
                VaapiDevice = settings.VaapiDevice ?? caps?.VaapiDevice,
                HardwareDecoding = settings.HardwareDecoding,
                ExtraArguments = SplitArgs(settings.ExtraArguments),
                AppVersion = AppInfo.Version,
                Capabilities = received ? null : caps,
                AudioEncoders = AudioEncodersFor(caps, tools),
                RigayaEncoders = received ? [] : RigayaFor(tools),
                CpuLevel = CpuFeatures.X86Level,
            },
            Hdr = new HdrEnvironment(caps?.HasZscale ?? true, caps?.HasLibplacebo ?? false, tools?.DoviTool is not null, tools?.Hdr10PlusTool is not null)
            {
                HasMkvmerge = tools?.Mkvmerge is not null,
            },
            Upscale = dataDirectory is null ? null : UpscaleEnvironmentFor(job.Settings, settings, tools, dataDirectory),
            ChaptersFile = WriteChaptersFile(job, dataDirectory),
        };
    }

    /// <summary>Installed NVEncC / QSVEncC / VCEEncC by backend.</summary>
    public static Dictionary<EncoderBackend, string> RigayaFor(FfmpegTools? tools)
    {
        var d = new Dictionary<EncoderBackend, string>();
        if (tools?.NvencC is { } n) d[EncoderBackend.Nvenc] = n;
        if (tools?.QsvencC is { } q) d[EncoderBackend.Qsv] = q;
        if (tools?.VceencC is { } v) d[EncoderBackend.Amf] = v;
        return d;
    }

    /// <summary>Shader file, Python, sidecar script and model of the job's upscaling method (null when not used).</summary>
    public static UpscaleEnvironment? UpscaleEnvironmentFor(JobSettings s, AppSettings settings, FfmpegTools? tools, string dataDirectory)
    {
        if (s.Upscale.Method == UpscaleMethod.Standard) return null;
        var env = new UpscaleEnvironment
        {
            Ffmpeg = tools?.Ffmpeg ?? "ffmpeg", Ai = settings.Ai,
            ShaderFile = Ai.Upscalers.ShaderFile(s.Upscale, dataDirectory),
        };
        if (s.Upscale.Method != UpscaleMethod.Neural) return env;
        var (path, scale, known) = Ai.UpscaleModels.Resolve(s.Upscale.Model, dataDirectory);
        return env with
        {
            Python = Ai.UpscaleSidecar.Python(settings.Ai, dataDirectory), Script = Ai.UpscaleSidecar.Script(),
            ModelPath = path, ModelScale = scale, ModelKnown = known is not null,
        };
    }

    /// <summary>Audio encoders of the FFmpeg build in <paramref name="tools"/> (+ the external fdkaac program).</summary>
    public static AudioEncoderSet AudioEncodersFor(FfmpegCapabilities? caps, FfmpegTools? tools)
    {
        var build = caps?.Builds.FirstOrDefault(b => b.Path == tools?.Ffmpeg) ?? caps?.Main;
        bool fdk = tools?.Fdkaac is not null;
        bool qaac = tools?.Qaac is not null;
        return build is { Encoders.Count: > 0 } ? new AudioEncoderSet(build.Encoders, fdk) { ExternalQaac = qaac }
            : AudioEncoderSet.Default with { ExternalFdkaac = fdk, ExternalQaac = qaac };
    }

    /// <summary>
    /// Picks the FFmpeg build for a job: the one whose encoder passed the test (custom builds first);
    /// with several candidates, the one with the best AAC encoder (libfdk_aac) wins.
    /// </summary>
    internal static RunnerContext WithBestBuild(RunnerContext ctx, JobSettings s, QueueJob job)
    {
        if (ctx.Settings.Capabilities is not { IsCurrent: true } caps || caps.Builds.Count < 2) return ctx;
        s = EncoderFallback.Apply(s, caps).Settings;   // the encoder the job really runs with
        var p = s.ProfileDefinition;
        IEnumerable<FfmpegBuild> candidates = caps.Builds;
        if (p.EncodesVideo)
        {
            var paths = caps.Encoders.Where(e => e.Codec == s.EffectiveCodec && e.Backend == s.EffectiveBackend
                                                 && (s.EffectiveTenBit ? e.Works10Bit : e.Works8Bit))
                .Select(e => e.Ffmpeg ?? caps.Main?.Path).ToHashSet();
            candidates = candidates.Where(b => paths.Contains(b.Path));
        }
        var best = candidates
            .OrderByDescending(b => (b.Has("libfdk_aac") ? 2 : 0) + (b.IsCustom ? 1 : 0))
            .FirstOrDefault();
        if (best is null || best.Path == ctx.Tools.Ffmpeg) return ctx;
        job.AppendLog($"FFmpeg build: {best.Path} ({best.Version})");
        var probe = Path.Combine(Path.GetDirectoryName(best.Path)!, FfmpegLocator.ExeName("ffprobe"));
        return ctx with { Tools = ctx.Tools with { Ffmpeg = best.Path, Ffprobe = File.Exists(probe) ? probe : ctx.Tools.Ffprobe } };
    }

    /// <summary>
    /// AAC tracks assigned to the standalone fdkaac encoder: ffmpeg decodes (with the audio filters and the
    /// channel count) to a WAV pipe, fdkaac writes an .m4a that the final command copies.
    /// </summary>
    internal static async Task<Dictionary<string, string>> PreEncodeExternalAudioAsync(QueueJob job, CompileContext cc, CompiledJob check,
        string workDir, RunnerContext ctx, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        if (ctx.Tools.Fdkaac is null && ctx.Tools.Qaac is null) return result;
        var media = new Dictionary<string, MediaInfo>(job.ExternalMedia) { [job.SourcePath] = job.Media! };
        int n = 0;
        foreach (var t in check.Tracks.Where(t => t.Include && t.Kind == "audio"))
        {
            if (TrackPlanner.Lookup(t, media) is not AudioStream ast) continue;
            var plan = AudioPlanner.PlanTrack(t, ast, cc.Settings, check.Container, cc.Options.AudioEncoders);
            if (!plan.IsExternal) continue;
            bool useQaac = plan.Encoder == AudioEncoderSet.Qaac && ctx.Tools.Qaac is not null;
            var tool = useQaac ? ctx.Tools.Qaac! : ctx.Tools.Fdkaac ?? throw new InvalidOperationException("fdkaac not found.");
            var toolName = useQaac ? "qaac" : "fdkaac";
            job.BeginStage(L.T("Encoding audio ({0})", toolName));
            ctx.Changed(job);
            string input = t.File;
            int index = ast.Index;
            if (Frameserver.IsVapourSynth(t.File) && cc.ScriptAudio.GetValueOrDefault(t.SourceKey) is { } w64) { input = w64; index = 0; }
            var output = Path.Combine(workDir, $"{toolName}{n++}.m4a");
            var ff = new List<string> { "-hide_banner", "-nostdin", "-v", "error" };
            ff.AddRange(MediaProber.RobustInputArgs(input));
            ff.AddRange([.. KnA.Core.Media.Discs.DiscSource.InputArgs(input), "-map", $"0:{index}", "-vn", "-ac", plan.Channels.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            if (FilterBuilder.Audio(AudioPlanner.FiltersFor(t, cc.Settings), "fdkaac", plan.Channels) is { } af) ff.AddRange(["-af", af]);
            ff.AddRange(["-c:a", "pcm_s16le", "-f", "wav", "-"]);
            var args = useQaac ? AudioPlanner.QaacArgs(plan, output, ToolArguments.Combine(cc.Settings.Arguments.Qaac, t.Arguments)) : AudioPlanner.FdkaacArgs(plan, output, ToolArguments.Combine(cc.Settings.Arguments.Fdkaac, t.Arguments));
            job.AppendLog($"{toolName}: {Path.GetFileName(input)} #{index} → AAC{(plan.HeAac ? " HE" : "")} {plan.Kbps}k {plan.Channels}ch");
            job.AppendLog("  " + new EncodePlan(ff, "-").CommandLine(ctx.Tools.Ffmpeg) + " | " + new EncodePlan(args, output).CommandLine(tool));
            try { await PipeAsync(ctx, ff, tool, args, ct); }
            catch (InvalidOperationException ex) when (useQaac && ctx.Tools.Fdkaac is { } fallback)
            {
                // qaac failed (CoreAudioToolbox missing or broken): fdkaac (libfdk_aac) takes over.
                job.AppendLog("Warning: qaac failed (" + ex.Message + "), fdkaac is used instead.");
                await PipeAsync(ctx, ff, fallback, AudioPlanner.FdkaacArgs(plan, output, ToolArguments.Combine(cc.Settings.Arguments.Fdkaac, t.Arguments)), ct);
            }
            catch (InvalidOperationException ex) when (plan.HeAac && ex.Message.Contains("unsupported profile", StringComparison.OrdinalIgnoreCase))
            {
                // Some fdk-aac builds (e.g. distribution packages) leave HE-AAC out: fall back to AAC-LC.
                var lc = plan with { HeAac = false, Kbps = Math.Max(96, (plan.Kbps ?? 64) * 2) };
                job.AppendLog("Warning: this fdkaac has no HE-AAC, AAC-LC is used.");
                job.Issues = [.. job.Issues, Containers.Warning("This fdkaac has no HE-AAC: AAC-LC was used.")];
                await PipeAsync(ctx, ff, tool, AudioPlanner.FdkaacArgs(lc, output, ToolArguments.Combine(cc.Settings.Arguments.Fdkaac, t.Arguments)), ct);
            }
            if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new InvalidOperationException(toolName + " produced no output.");
            result[t.Key] = output;   // every copy of a source track has its own encode
        }
        return result;
    }

    /// <summary>
    /// Writes the job's VapourSynth/AviSynth script and remembers its path: the job's own frameserver settings, or the
    /// standard VapourSynth script (<see cref="StandardFrameserver"/>) when VapourSynth reads the video of encodes.
    /// </summary>
    internal static void EnsureFrameserverScript(QueueJob job, SettingsStore store, AppSettings? settings = null) =>
        EnsureFrameserverScript(job, store, settings, VapourSynthRuntime.Available);

    /// <param name="plugins">The plugins VapourSynth loads here (null = no VapourSynth, or not known yet).</param>
    internal static void EnsureFrameserverScript(QueueJob job, SettingsStore store, AppSettings? settings, IReadOnlySet<string>? plugins)
    {
        var fs = job.Settings.Frameserver;
        job.ScriptNote = null;
        job.ReaderIssue = null;
        if (fs.Kind == FrameserverKind.None && settings?.VapourSynthForEncodes == true && plugins is not null)
        {
            var blocker = StandardFrameserver.Blocker(job.Settings, job.Media, job.SourcePath, job.Edit);
            // VapourSynth is here but its reader is not (e.g. a plugin built for a newer macOS): never switched in silence
            bool missing = blocker is null && !plugins.Contains(StandardFrameserver.Settings.Source!);
            if (missing) job.ReaderIssue = Containers.Warning("FFmpeg reads the video instead of VapourSynth: {0}.", L.T("VapourSynth's L-SMASH plugin does not load on this computer"));
            else job.ScriptNote = blocker is null
                ? L.T("VapourSynth reads the video (standard frameserver, like StaxRip); KnA's filters follow in FFmpeg.")
                : L.T("FFmpeg reads the video instead of VapourSynth: {0}.", blocker);
            if (blocker is null && !missing) fs = StandardFrameserver.Settings;
        }
        if (fs.Kind == FrameserverKind.None || string.IsNullOrWhiteSpace(fs.EffectiveScript) || Frameserver.KindOf(job.SourcePath) != FrameserverKind.None
            || !job.Settings.ProfileDefinition.UsesVideoFilters)
        {
            job.FrameserverScript = null;
            return;
        }
        // VapourSynth's / AviSynth's source filters open a file on disk: a source streamed from the client can't feed
        // the job's own script — said plainly, never encoded without the filters the person chose.
        if (KnA.Core.Remote.StreamRelay.IsStreamed(job.SourcePath))
            throw new InvalidOperationException(L.T("This job uses a VapourSynth/AviSynth script, whose readers need the source on the server's disk, but the server has no room for it and reads it from the client computer: encode it on the client computer, or free space on the server and send it again."));
        job.FrameserverScript = Frameserver.WriteScript(Path.Combine(store.DataDirectory, "scripts"), job.Id, fs, job.SourcePath);
    }

    internal static MediaInfo? FrameserverMedia(QueueJob job) =>
        job.FrameserverScript is { } p ? job.ExternalMedia.GetValueOrDefault(p) : null;

    internal static async Task ProbeExternalsAsync(QueueJob job, MediaProber prober, CancellationToken ct)
    {
        if (job.FrameserverScript is { } script)
        {
            job.ExternalMedia.Remove(script); // the script text may have changed
            // The script KnA wrote by itself is only another way to read the file: when it can't, or reads another length (a rate
            // it took wrong would speed the film up), FFmpeg reads it. A script of the person's own is never left out.
            bool own = job.Settings.Frameserver.Kind != FrameserverKind.None;
            string? why = null;
            try
            {
                var read = await prober.ProbeAsync(script, ct, requireVideo: true);
                if (!own && OtherLength(job.Media, read) is { } other) why = other;
                else job.ExternalMedia[script] = read;
            }
            catch (InvalidOperationException ex) when (!own) { why = ex.Message.Split('\n')[^1].Trim(); }
            if (why is not null)
            {
                job.FrameserverScript = null;
                job.ScriptNote = L.T("FFmpeg reads the video instead of VapourSynth: {0}.", why);
            }
        }
        foreach (var file in job.Edit.ExternalFiles.Concat(job.Edit.Tracks?.Where(t => !TrackPlanner.IsStandaloneFile(t)).Select(t => t.File) ?? []).Distinct())
        {
            if (file == job.SourcePath || TrackPlanner.IsFontFile(file) || job.ExternalMedia.ContainsKey(file)) continue;
            if (!File.Exists(file)) throw new FileNotFoundException(L.T("External file not found: {0}", file), file);
            job.ExternalMedia[file] = await prober.ProbeAsync(file, ct, requireVideo: false);
        }
    }

    /// <summary>How the script's length differs from the file's, or null when they agree (the sound may end a little later).</summary>
    internal static string? OtherLength(MediaInfo? file, MediaInfo script)
    {
        if (file?.Duration.TotalSeconds is not > 0 || script.PrimaryVideo is not { FrameCount: > 0, FrameRate: > 0 } v) return null;
        double want = file.Duration.TotalSeconds, got = v.FrameCount / v.FrameRate;
        return Math.Abs(want - got) <= Math.Max(0.5, want / 100) ? null
            : L.T("it reads {0} s of {1} s", got.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), want.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Fails early when the destination is not writable or clearly too full.</summary>
    internal static void CheckDestination(string folder, MediaInfo media, long? room = null)
    {
        Directory.CreateDirectory(folder);
        var probe = Path.Combine(folder, $".kna-write-test-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(L.T("Cannot write to {0}: {1}", folder, ex.Message));
        }
        long need = room ?? Math.Max(256L << 20, Math.Min(media.SizeBytes / 4, 4L << 30));
        if (WorkFolders.FreeSpace(folder) is >= 0 and var free && free < need)
            throw new InvalidOperationException(L.T("Not enough free space in {0} ({1} MB left).", folder, free >> 20));
    }

    private static async Task<string> RunDemuxAsync(QueueJob job, RunnerContext ctx, CancellationToken ct)
    {
        var plan = DemuxBuilder.Build(job.Media!, job.Settings, job.Edit, new BuildOptions { OutputDirectory = ctx.Settings.OutputDirectory },
            chaptersFile: WriteChaptersFile(job, ctx.Store.DataDirectory));
        job.Issues = plan.Issues;
        if (plan.Issues.FirstOrDefault(i => i.IsError) is { } err) throw new InvalidOperationException(err.Message);
        CheckDestination(Path.GetDirectoryName(plan.Folder)!, job.Media!);
        Directory.CreateDirectory(plan.Folder);
        job.OutputPath = plan.Folder;
        job.CommandLine = plan.Plan.CommandLine(ctx.Tools.Ffmpeg);
        job.AppendLog("Command: " + job.CommandLine);
        foreach (var o in plan.Outputs) job.AppendLog($"  {DemuxBuilder.Describe(o)} → {o.FileName}");
        job.BeginStage(L.T("Extracting streams"));
        ctx.Changed(job);
        var args = plan.Plan.Arguments.ToList();
        int pos = args.LastIndexOf("-i");
        args.InsertRange(pos + 2, CommandBuilder.ProgressArgs);
        var kept = job.Edit.KeptParts(job.Media!.Duration.TotalSeconds);
        var duration = kept.Count > 0 ? TimeSpan.FromSeconds(kept.Sum(x => x.End - x.Start)) : job.Media!.Duration;
        // Attachments are dumped in the working directory → the destination folder.
        int exit = await RunFfmpegWithProgressAsync(job, args, plan.Folder, duration, ctx, ct);
        if (exit != 0) throw new InvalidOperationException(LastError(job.Log) ?? L.T("FFmpeg exited with code {0}.", exit));
        job.AppendLog($"{Directory.GetFiles(plan.Folder).Length} files written to {plan.Folder}");
        return plan.Folder;
    }

    private static async Task<int> RunFfmpegWithProgressAsync(QueueJob job, IReadOnlyList<string> args, string workDir,
        TimeSpan duration, RunnerContext ctx, CancellationToken ct, PipeSource? pipe = null)
    {
        var parser = new ProgressParser(duration);
        var lastNotify = DateTime.MinValue;
        var lastProgress = DateTime.UtcNow;
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var dog = Task.Run(async () =>
        {
            while (!watchdog.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(15), watchdog.Token); } catch (OperationCanceledException) { return; }
                if (ctx.Processes.IsPaused) lastProgress = DateTime.UtcNow;
                else if (DateTime.UtcNow - lastProgress > TimeSpan.FromMinutes(Math.Max(1, ctx.Settings.StallTimeoutMinutes)))
                {
                    job.AppendLog($"ERROR: no progress for {ctx.Settings.StallTimeoutMinutes} minutes, FFmpeg looks stuck.");
                    ctx.Processes.KillAll();
                    return;
                }
            }
        });
        try
        {
            return await RunStreamingAsync(ctx.Tools.Ffmpeg, args, workDir, ctx.Processes, ctx.Settings.Priority, pipe, ctx.Tools.VsPipe,
                onStdout: line =>
                {
                    if (parser.Feed(line) is not { } p) return;
                    lastProgress = DateTime.UtcNow;
                    job.Progress = p;
                    if ((DateTime.UtcNow - lastNotify).TotalMilliseconds > 250 || p.Finished)
                    {
                        lastNotify = DateTime.UtcNow;
                        ctx.Changed(job);
                    }
                },
                onStderr: line => { lastProgress = DateTime.UtcNow; job.AppendLog(line); }, ct);
        }
        finally
        {
            await watchdog.CancelAsync();
            await dog;
        }
    }

    /// <summary>
    /// Burned subtitles are extracted with their delay already applied (-itsoffset) and fonts are collected
    /// from every file of the plan (MKV attachments + standalone font files).
    /// </summary>
    internal static async Task<PreparedSubtitles?> PrepareSubtitlesAsync(QueueJob job, TrackPlan burn, IReadOnlyList<TrackPlan> tracks,
        string workDir, RunnerContext ctx, CancellationToken ct)
    {
        var media = new Dictionary<string, MediaInfo>(job.ExternalMedia) { [job.SourcePath] = job.Media! };
        var stream = TrackPlanner.Lookup(burn, media) as SubtitleStream;
        job.AppendLog($"Hardsub: {Path.GetFileName(burn.File)} #{burn.Stream} ({stream?.CodecName ?? burn.Codec}), delay {burn.DelayMs:0} ms");
        if (stream?.IsBitmap == true) return new PreparedSubtitles(null, null, stream.Index, burn.File, burn.DelaySeconds);

        string? fontsDir = await CollectFontsAsync(job, media, tracks, workDir, ctx, ct);

        const string subFile = "sub.ass";
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
        args.AddRange(MediaProber.RobustInputArgs(burn.File));
        if (Math.Abs(burn.DelayMs) >= 0.5) args.AddRange(["-itsoffset", CommandBuilder.Sec(burn.DelaySeconds)]);
        args.AddRange([.. KnA.Core.Media.Discs.DiscSource.InputArgs(burn.File), "-map", $"0:{burn.Stream}", "-c:s", stream?.IsAss == true ? "copy" : "ass", subFile]);
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffmpeg, args, workingDirectory: workDir, timeout: TimeSpan.FromMinutes(5), ct: ct);
        if (r.ExitCode != 0 || !File.Exists(Path.Combine(workDir, subFile)))
            throw new InvalidOperationException(L.T("Could not extract the subtitle track: {0}", LastError(r.StdErr) ?? r.StdErr.Trim()));
        return new PreparedSubtitles(subFile, fontsDir, null);
    }

    internal static async Task<string?> CollectFontsAsync(QueueJob job, IReadOnlyDictionary<string, MediaInfo> media, IReadOnlyList<TrackPlan> tracks,
        string workDir, RunnerContext ctx, CancellationToken ct)
    {
        var fonts = Path.Combine(workDir, "fonts");
        foreach (var (path, m) in media)
        {
            if (!m.Attachments.Any(a => a.IsFont)) continue;
            Directory.CreateDirectory(fonts);
            await ProcessRunner.RunAsync(ctx.Tools.Ffmpeg,
                ["-hide_banner", "-nostdin", "-y", "-dump_attachment:t", "", .. KnA.Core.Media.Discs.DiscSource.InputArgs(path), "-t", "0", "-f", "null", "-"],
                workingDirectory: fonts, timeout: TimeSpan.FromMinutes(2), ct: ct);
        }
        foreach (var f in tracks.Where(t => t.Kind == "attachment" && t.Stream < 0 && File.Exists(t.File)).Select(t => t.File)
                     .Concat(job.Edit.ExternalFiles.Where(TrackPlanner.IsFontFile).Where(File.Exists)).Distinct())
        {
            Directory.CreateDirectory(fonts);
            File.Copy(f, Path.Combine(fonts, Path.GetFileName(f)), overwrite: true);
        }
        if (!Directory.Exists(fonts)) return null;
        job.AppendLog($"Fonts: {Directory.GetFiles(fonts).Length} available for libass.");
        return "fonts";
    }

    /// <summary>ffmpeg (HEVC Annex B to stdout) | tool (stdin), both under pause/stop control.</summary>
    internal static Task PipeVideoAsync(RunnerContext ctx, string source, int videoIndex, string tool, IReadOnlyList<string> toolArgs, CancellationToken ct)
    {
        var ffArgs = new List<string> { "-hide_banner", "-nostdin", "-v", "error" };
        ffArgs.AddRange(MediaProber.RobustInputArgs(source));
        ffArgs.AddRange([.. KnA.Core.Media.Discs.DiscSource.InputArgs(source), "-map", $"0:{videoIndex}", "-c:v", "copy", "-bsf:v", "hevc_mp4toannexb", "-f", "hevc", "-"]);
        return PipeAsync(ctx, ffArgs, tool, toolArgs, ct);
    }

    /// <summary>ffmpeg (stdout) | tool (stdin), both under pause/stop control.</summary>
    internal static async Task PipeAsync(RunnerContext ctx, List<string> ffArgs, string tool, IReadOnlyList<string> toolArgs, CancellationToken ct)
    {
        var toolPsi = ProcessRunner.CreateStartInfo(tool, toolArgs);
        toolPsi.RedirectStandardInput = true;
        using var ff = new Process { StartInfo = ProcessRunner.CreateStartInfo(ctx.Tools.Ffmpeg, ffArgs) };
        using var tp = new Process { StartInfo = toolPsi };
        var err = new System.Text.StringBuilder();
        tp.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (err) err.AppendLine(e.Data); };
        ff.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (err) err.AppendLine(e.Data); };
        tp.Start();
        ff.Start();
        ctx.Processes.Add(ff);
        ctx.Processes.Add(tp);
        try
        {
            tp.BeginErrorReadLine();
            tp.BeginOutputReadLine();
            ff.BeginErrorReadLine();
            using var reg = ct.Register(() => { ProcessControl.KillTree(ff); ProcessControl.KillTree(tp); });
            try { await ff.StandardOutput.BaseStream.CopyToAsync(tp.StandardInput.BaseStream, 1 << 20, CancellationToken.None); }
            catch (IOException)
            {
                // The tool stopped reading (it failed or finished early): nobody drains FFmpeg's stdout any more.
                ProcessControl.KillTree(ff);
            }
            try { tp.StandardInput.Close(); } catch (IOException) { /* the tool already exited: its exit code tells why */ }
            await ff.WaitForExitAsync(CancellationToken.None);
            await tp.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (tp.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(tool)}: {err.ToString().Trim()}");
        }
        finally
        {
            ctx.Processes.Remove(ff);
            ctx.Processes.Remove(tp);
        }
    }

    internal static Task<int> RunStreamingAsync(string exe, IEnumerable<string> args, string? workDir,
        ProcessGroup group, Action<string>? onStdout, Action<string>? onStderr, CancellationToken ct) =>
        RunStreamingAsync(exe, args, workDir, group, ProcessPriority.Normal, null, null, onStdout, onStderr, ct);

    internal static Task<int> RunStreamingAsync(string exe, IEnumerable<string> args, string? workDir,
        ProcessGroup group, ProcessPriority priority, Action<string>? onStdout, Action<string>? onStderr, CancellationToken ct) =>
        RunStreamingAsync(exe, args, workDir, group, priority, null, null, onStdout, onStderr, ct);

    /// <summary>Runs FFmpeg; with <paramref name="pipe"/>, vspipe feeds FFmpeg's stdin (both paused/stopped together).</summary>
    internal static async Task<int> RunStreamingAsync(string exe, IEnumerable<string> args, string? workDir,
        ProcessGroup group, ProcessPriority priority, PipeSource? pipe, string? vspipe,
        Action<string>? onStdout, Action<string>? onStderr, CancellationToken ct)
    {
        var psi = ProcessRunner.CreateStartInfo(exe, args, workDir);
        // Never inherit our stdin: without a pipe FFmpeg gets an immediate EOF instead of waiting forever.
        psi.RedirectStandardInput = true;
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) onStdout?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) onStderr?.Invoke(e.Data); };
        Process? vs = null;
        if (pipe is not null)
        {
            if (pipe.Command is { Count: > 0 } cmd)
            {
                vs = new Process { StartInfo = ProcessRunner.CreateStartInfo(cmd[0], cmd.Skip(1), workDir) };
                vs.ErrorDataReceived += (_, e) => { if (e.Data is not null) onStderr?.Invoke(e.Data.StartsWith("[kna-ai]", StringComparison.Ordinal) ? e.Data : "[kna-ai] " + e.Data); };
            }
            else
            {
                if (vspipe is null) throw new InvalidOperationException(L.T("vspipe was not found: install VapourSynth (or set KNA_VSPIPE)."));
                vs = new Process { StartInfo = ProcessRunner.CreateStartInfo(vspipe, Frameserver.VsPipeVideoArgs(pipe.Script, pipe.StartFrame, pipe.EndFrame), workDir) };
                vs.ErrorDataReceived += (_, e) => { if (e.Data is not null && !e.Data.StartsWith("Output ", StringComparison.Ordinal)) onStderr?.Invoke("[vspipe] " + e.Data); };
            }
            vs.Start();
            SetPriority(vs, priority);
            group.Add(vs);
            vs.BeginErrorReadLine();
        }
        p.Start();
        SetPriority(p, priority);
        group.Add(p);
        if (vs is null) p.StandardInput.Close();
        try
        {
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var reg = ct.Register(() => { ProcessControl.KillTree(p); if (vs is not null) ProcessControl.KillTree(vs); });
            Task copy = Task.CompletedTask;
            if (vs is not null)
                copy = Task.Run(async () =>
                {
                    try { await vs.StandardOutput.BaseStream.CopyToAsync(p.StandardInput.BaseStream, 1 << 20); }
                    catch (IOException) { /* ffmpeg stopped reading (e.g. -frames reached) */ }
                    finally { try { p.StandardInput.Close(); } catch (IOException) { } }
                });
            await p.WaitForExitAsync(CancellationToken.None);
            p.WaitForExit(); // flush async readers
            if (vs is not null)
            {
                if (!vs.HasExited) ProcessControl.KillTree(vs); // ffmpeg finished early (range end / frames limit)
                await copy;
            }
            ct.ThrowIfCancellationRequested();
            return p.ExitCode;
        }
        finally
        {
            group.Remove(p);
            if (vs is not null) { group.Remove(vs); vs.Dispose(); }
        }
    }

    /// <summary>Renders the audio outputs of VapourSynth scripts used by the plan to W64 files.</summary>
    internal static async Task<Dictionary<string, string>> RenderScriptAudioAsync(IReadOnlyList<TrackPlan> tracks, string workDir,
        RunnerContext ctx, QueueJob job, CancellationToken ct)
    {
        var map = new Dictionary<string, string>();
        foreach (var t in tracks.Where(t => t.Include && t.Kind == "audio" && Frameserver.IsVapourSynth(t.File)))
        {
            // Copies of the same script output read the same rendered file (each is then encoded on its own).
            if (map.ContainsKey(t.SourceKey)) continue;
            if (ctx.Tools.VsPipe is null) throw new InvalidOperationException(L.T("vspipe was not found: install VapourSynth (or set KNA_VSPIPE)."));
            Directory.CreateDirectory(workDir);
            var file = Path.Combine(workDir, $"script-audio-{t.Stream}.w64");
            job.BeginStage(L.T("Rendering script audio"));
            ctx.Changed(job);
            var r = await ProcessRunner.RunAsync(ctx.Tools.VsPipe, ["-o", t.Stream.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c", "w64", t.File, file],
                workingDirectory: workDir, timeout: TimeSpan.FromHours(6), ct: ct);
            if (r.ExitCode != 0) throw new InvalidOperationException(L.T("The VapourSynth script failed: {0}", r.StdErr.Trim()));
            map[t.SourceKey] = file;
            job.AppendLog($"Script audio (output {t.Stream}) rendered.");
        }
        return map;
    }

    /// <summary>Lower priority keeps the computer responsive while encoding.</summary>
    internal static void SetPriority(Process p, ProcessPriority priority)
    {
        if (priority == ProcessPriority.Normal) return;
        try { p.PriorityClass = priority == ProcessPriority.Idle ? ProcessPriorityClass.Idle : ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { }
    }

    private static void Complete(QueueJob job, JobStatus status, string? message, RunnerContext ctx, Exception? error = null)
    {
        job.Causes = KnownCauses.Of(status, message, job.Log, error, [job.SourcePath, job.OutputPath, .. job.Edit.ExternalFiles]);
        job.Status = status;
        job.Message = message;
        job.Stage = job.StagePrefix = null;
        job.FinishedAt = DateTimeOffset.Now;
        job.AppendLog($"Result: {status}{(message is null ? "" : " - " + message)}");
        ctx.Changed(job);
    }

    internal static string? LastError(string log)
    {
        var last = LastErrorLine(log.Split('\n'));
        // A script that fails leaves FFmpeg an empty pipe ("Error opening input…"): the reason is what vspipe said.
        return last is not null && last.Contains("Error opening input", StringComparison.Ordinal)
            ? LastErrorLine(log.Split('\n').Where(l => l.StartsWith("[vspipe]", StringComparison.Ordinal))) ?? last : last;
    }

    private static string? LastErrorLine(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim())
            .LastOrDefault(l => l.Length > 0 && !ProgressParser.IsProgressLine(l) && !l.StartsWith("Result:", StringComparison.Ordinal)
                                && !l.StartsWith("Warning:", StringComparison.Ordinal)
                                && (l.Contains("rror", StringComparison.Ordinal) || l.Contains("nvalid", StringComparison.Ordinal)
                                    || l.Contains("ailed", StringComparison.Ordinal) || l.Contains("not ", StringComparison.Ordinal)
                                    || l.Contains("stuck", StringComparison.Ordinal)));

    internal static List<string> SplitArgs(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var cur = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (cur.Length > 0) { result.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0) result.Add(cur.ToString());
        return result;
    }

    /// <summary>Removes partial output (file or a folder KnA created for this job).</summary>
    private static void Cleanup(string? file, string? createdFolder)
    {
        try { if (file is not null && File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        TryDeleteDirectory(createdFolder);
    }

    private static void TryDeleteDirectory(string? dir)
    {
        try { if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal static void WriteLogFile(QueueJob job, SettingsStore store)
    {
        try
        {
            var name = $"{DateTime.Now:yyyyMMdd-HHmmss} {KnA.Core.Media.Discs.DiscSource.DisplayName(job.SourcePath)}.log";
            name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            File.WriteAllText(Path.Combine(store.LogsDirectory, name), job.Log);
            store.RotateLogs(store.KeepLogs);
        }
        catch (IOException) { }
    }
}

public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "3.0.0";
}
