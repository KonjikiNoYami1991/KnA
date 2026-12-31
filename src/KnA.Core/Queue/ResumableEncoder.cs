using System.Globalization;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;

namespace KnA.Core.Queue;

/// <summary>
/// Single-pass encode that survives a stop, a crash or a restart, at no extra cost while it runs:
///  • one FFmpeg encodes the whole video (same command as a segment of <see cref="ChunkedEncoder"/>: exact seek,
///    -copyts, trim=) but writes it as pieces of <see cref="PieceSeconds"/> (segment muxer, an IDR forced at every cut);
///  • the segment muxer lists every finished piece in a CSV: after a stop only the unfinished piece is lost and the
///    next run starts exactly at the end of the last finished one (frame-exact thanks to trim=);
///  • at the end the pieces are joined without re-encoding and muxed with audio, subtitles and chapters.
/// Used automatically for video encodes when the encoder supports it; never for dynamic HDR metadata
/// (Dolby Vision RPU / HDR10+ files are per-frame and would lose their alignment).
/// </summary>
public static class ResumableEncoder
{
    /// <summary>Length of a piece (seconds); settable for tests.</summary>
    public static double PieceSeconds { get; set; } = 60;

    private sealed record Piece(string File, double Seconds);
    private sealed record State(string Key, double Start, double End, List<Piece> Pieces);

    public static bool CanUse(QueueJob job, CompiledJob final, Settings.AppSettings settings) =>
        (settings.ResumableEncoding || job.ReturnPieces)
        && job.Settings.ProfileDefinition.EncodesVideo
        // Disc titles are read through playlists (no reliable seeking) and need a known duration.
        && !KnA.Core.Media.Discs.DiscSource.IsTitlePath(job.SourcePath)
        && job.Media is { Duration.TotalSeconds: > 2 }
        && !job.Settings.Chunks.Enabled
        && !job.Edit.IsMultiSegment
        && final.Rigaya is null   // NVEncC / QSVEncC / VCEEncC: RigayaRunner continues them by itself
        && !final.Hdr.EncoderReadsSideFiles
        && final.Tracks.FirstOrDefault(t => t.Include && t.Kind == "video") is { CopyVideo: false }
        && CommandBuilder.ResumableEncoder(CommandBuilder.ResolvedEncoder(final.Plan.Arguments));

    /// <summary>The folder of a job's pieces (data folder, kept until the job succeeds or the job changes).</summary>
    public static string Folder(QueueJob job, Settings.SettingsStore store) =>
        Path.Combine(WorkFolders.Chunks(job, store), "r-" + ChunkedEncoder.Key(job)[..16]);

    /// <summary>Seconds already encoded by an earlier, interrupted run (0 = none).</summary>
    public static double ResumablePart(QueueJob job, Settings.SettingsStore store)
    {
        var path = Path.Combine(Folder(job, store), "state.json");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<State>(File.ReadAllText(path)) is { } st && st.Key == ChunkedEncoder.Key(job))
                return st.Pieces.Sum(p => p.Seconds);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return 0;
    }

    public static async Task<int> RunAsync(QueueJob job, RunnerContext ctx, CompileContext baseCtx, CompiledJob final, string workDir, CancellationToken ct)
    {
        var media = job.Media!;
        var videoTrack = final.Tracks.First(t => t.Include && t.Kind == "video");
        double delay = videoTrack.DelaySeconds;
        var videoMedia = job.ExternalMedia.GetValueOrDefault(videoTrack.File) ?? media;
        double videoDuration = videoMedia.Duration.TotalSeconds;
        double late = ChunkedEncoder.Late(final, videoMedia.Video.FirstOrDefault(v => v.Index == videoTrack.Stream));
        double start = Math.Max(job.Edit.TrimStart ?? 0, Math.Max(0, delay + late));
        double end = Math.Min(job.Edit.TrimEnd is > 0 and var te ? te : double.MaxValue, videoDuration + delay);

        var key = ChunkedEncoder.Key(job);
        var dir = Folder(job, ctx.Store);
        Directory.CreateDirectory(dir);
        var statePath = Path.Combine(dir, "state.json");
        State state;
        try
        {
            state = File.Exists(statePath) && JsonSerializer.Deserialize<State>(File.ReadAllText(statePath)) is { } st && st.Key == key
                ? st with { Pieces = st.Pieces.TakeWhile(p => File.Exists(p.File)).ToList() }
                : Fresh();
        }
        catch (JsonException) { state = Fresh(); }
        State Fresh()
        {
            foreach (var f in Directory.GetFiles(dir)) TryDelete(f);
            return new State(key, start, end, []);
        }

        // The finished pieces go back to the client while the encode runs: their list is kept there, also of those the
        // client already took away.
        var back = job.ReturnPieces ? ResultPieces.For(job, ctx.Store) : null;
        if (back is not null)
        {
            back.Begin(key, start, sequential: true);
            state = new State(key, start, end, back.Pieces.Select(p => new Piece(p.Name, p.Seconds)).ToList());
        }

        double done = state.Pieces.Sum(p => p.Seconds);
        double resumeAt = state.Start + done;
        if (done > 0)
            job.AppendLog($"Resuming: {state.Pieces.Count} piece(s), {done:0.###} s already encoded, continuing at {resumeAt:0.###} s.");
        Save(statePath, state);

        // Audio, subtitles and chapters are made meanwhile (they read the source once more, but alongside the
        // slower video encode instead of after it), and kept across resumes. With pieces the client makes them.
        var restTask = back is not null ? Task.FromResult((0, false)) : ChunkedEncoder.BuildRestAsync(job, ctx, baseCtx, dir, workDir, ct);
        if (state.End - resumeAt > 0.05)
        {
            int run = Directory.GetFiles(dir, "pieces-*.csv").Length + 1;
            var list = Path.Combine(dir, $"pieces-{run:000}.csv");
            var compiled = CommandBuilder.Compile(baseCtx with
            {
                Chunk = new ChunkRequest(resumeAt, state.End)
                {
                    SegmentSeconds = PieceSeconds, SegmentStartNumber = state.Pieces.Count, SegmentList = list,
                },
                ForcedOutputPath = Path.Combine(dir, "piece_%05d.mkv"),
            });
            if (compiled.HasErrors) throw new InvalidOperationException(compiled.Issues.First(x => x.IsError).Message);
            job.AppendLog("Command (resumable): " + compiled.Plan.CommandLine(ctx.Tools.Ffmpeg));
            job.BeginStage(done > 0 ? L.T("Encoding (resumed at {0})", TimeSpan.FromSeconds(done).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)) : L.T("Encoding"));
            ctx.Changed(job);

            // Progress over the whole video, not only this run.
            double total = state.End - state.Start;
            var parser = new ProgressParser(compiled.OutputDuration);
            var errors = new System.Text.StringBuilder();
            int exit = -1;
            var runStart = DateTimeOffset.Now;
            int first = state.Pieces.Count;
            using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watcher = back is null ? Task.CompletedTask : Task.Run(async () =>
            {
                while (!watching.IsCancellationRequested)
                {
                    try { await Task.Delay(1000, watching.Token); } catch (OperationCanceledException) { return; }
                    try { await HandOverAsync(last: false); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (job) job.AppendLog("Piece not handed over yet: " + ex.Message); }
                }
            });
            // Pieces the encoder has finished with join those waiting for the client: a piece is certainly complete once
            // the next one is being written, the last one when the encoder ended well (last).
            async Task HandOverAsync(bool last)
            {
                foreach (var p in ReadList(list, dir))
                {
                    int n = state.Pieces.Count;
                    if (!last && !File.Exists(Path.Combine(dir, $"piece_{n + 1:00000}.mkv"))) break;
                    double seconds = n == first ? await ExactSecondsAsync(ctx.Tools.Ffprobe, p.File) ?? p.Seconds : p.Seconds;
                    await back!.AddAsync(n, p.File, seconds, CancellationToken.None);
                    state = state with { Pieces = [.. state.Pieces, p with { Seconds = seconds }] };
                    Save(statePath, state);
                }
            }
            string? stalled = null;
            try
            {
                exit = await JobRunner.RunStreamingAsync(ctx.Tools.Ffmpeg, compiled.Plan.Arguments, workDir, ctx.Processes, ctx.Settings.Priority,
                    compiled.Pipe, ctx.Tools.VsPipe,
                    line =>
                    {
                        if (parser.Feed(line) is not { } pr) return;
                        job.Progress = pr with { Position = pr.Position + TimeSpan.FromSeconds(done), Duration = TimeSpan.FromSeconds(total) };
                        ctx.Changed(job);
                    },
                    line => { lock (errors) { if (errors.Length < 40000) errors.AppendLine(line); } }, ct);
            }
            finally
            {
                // The client went away: FFmpeg may have taken it for the end of the file, whatever its exit code says.
                stalled = KnA.Core.Remote.StreamRelay.StalledSince(job.SourcePath, runStart);
                if (stalled is not null) exit = exit == 0 ? -1 : exit;
                await watching.CancelAsync();
                await watcher;
                // Stopped, crashed or finished: keep every piece the segment muxer reported as complete. After an
                // interruption the next run starts where they end, so their length must be exact: the list's times
                // are shifted by the encoder's B-frame delay, the packets are not. Only the first piece's length has the
                // shift in it: the others are differences of the same clock (measured one by one, their rounding to the
                // millisecond would add up to a lost frame over a film).
                if (back is not null) await HandOverAsync(last: exit == 0);
                else
                {
                    var finished = ReadList(list, dir);
                    // The piece being written when the source stopped coming ends early: encoded again.
                    if (stalled is not null) finished = finished.Where((_, i) => File.Exists(Path.Combine(dir, $"piece_{first + i + 1:00000}.mkv"))).ToList();
                    if (exit != 0 && finished.Count > 0 && await ExactSecondsAsync(ctx.Tools.Ffprobe, finished[0].File) is { } exact)
                        finished[0] = finished[0] with { Seconds = exact };
                    Save(statePath, state = state with { Pieces = [.. state.Pieces, .. finished] });
                }
            }
            if (stalled is not null) throw new InvalidOperationException(stalled);
            if (exit != 0)
            {
                job.AppendLog(errors.ToString());
                try { await restTask; } catch (Exception) { /* the encode error is the one to report */ }
                return exit;
            }
        }

        var pieces = state.Pieces.Select(p => p.File).ToList();
        if (pieces.Count == 0) throw new InvalidOperationException(L.T("FFmpeg finished but the output file is empty."));
        if (back is not null)
        {
            back.Finish();
            try { Directory.Delete(dir, true); } catch (IOException) { }
            return 0;
        }
        int code = await ChunkedEncoder.AssembleAsync(job, ctx, baseCtx, final, dir, pieces, state.Start, workDir, ct, restTask);
        if (code == 0)
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        return code;
    }

    /// <summary>Complete pieces of one run, from the segment muxer's CSV ("file,start,end").</summary>
    private static List<Piece> ReadList(string list, string dir)
    {
        var result = new List<Piece>();
        if (!File.Exists(list)) return result;
        foreach (var line in File.ReadAllLines(list))
        {
            var c = line.Split(',');
            if (c.Length < 3) continue;
            if (!double.TryParse(c[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                || !double.TryParse(c[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) || b <= a) continue;
            var name = string.Join(',', c[..^2]).Trim('"');
            var file = Path.IsPathRooted(name) ? name : Path.Combine(dir, name);
            if (File.Exists(file)) result.Add(new Piece(file, b - a));
        }
        return result;
    }

    /// <summary>Time span covered by a piece's video frames: last pts + its duration − first pts.</summary>
    private static async Task<double?> ExactSecondsAsync(string ffprobe, string file)
    {
        try
        {
            var r = await ProcessRunner.RunAsync(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,duration_time",
                "-of", "csv=p=0", file], timeout: TimeSpan.FromSeconds(60));
            var rows = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim().TrimEnd(',').Split(','))
                .Select(c => (Pts: Num(c.ElementAtOrDefault(0)), Dur: Num(c.ElementAtOrDefault(1))))
                .Where(x => x.Pts is not null).ToList();
            if (rows.Count == 0) return null;
            var sorted = rows.Select(x => x.Pts!.Value).Order().ToList();
            double frame = rows.Select(x => x.Dur).FirstOrDefault(d => d is > 0)
                           ?? (sorted.Count > 1 ? sorted.Zip(sorted.Skip(1), (a, b) => b - a).Where(d => d > 0).DefaultIfEmpty(0).Min() : 0);
            return sorted[^1] + frame - sorted[0];
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }

        static double? Num(string? v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static void Save(string path, State st)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(st));
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
