using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Queue;

namespace KnA.Core.Music;

/// <summary>
/// Runs a music job: every track probed, planned and converted (several at the same time, one per core), each with
/// its own progress; lossless outputs decoded again and compared with the source; outputs written under a temporary
/// name and renamed only when complete, so a stopped album resumes from the first unfinished track.
/// </summary>
public static class MusicRunner
{
    /// <summary>Outputs being written start with this (hidden, and never taken as sources).</summary>
    public const string TempPrefix = ".kna-";

    private static readonly string[] CoverNames = ["cover", "folder", "front", "album", "albumart", "albumartsmall"];
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    public static async Task RunAsync(QueueJob job, RunnerContext ctx, CancellationToken ct)
    {
        var music = job.Music!;
        var workDir = Path.Combine(ctx.Store.TempDirectory, "music-" + job.Id.ToString("N"));
        job.ResetForRun();
        job.Status = JobStatus.Running;
        job.StartedAt = DateTimeOffset.Now;
        ctx.Changed(job);
        var s = music.Settings;
        string? writeBackProblem = null;
        ISubsonicFolder? writeBack = null;
        try
        {
            job.AppendLog($"KnA {AppInfo.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            job.AppendLog($"Album: {music.Root} ({music.Tracks.Count} tracks) → {s.Label}");
            var env = new MusicEnvironment(JobRunner.AudioEncodersFor(ctx.Settings.Capabilities, ctx.Tools), await HasSoxrAsync(ctx.Tools.Ffmpeg, ct));
            if (!env.Soxr) job.AppendLog("This FFmpeg has no SoX resampler (libsoxr): FFmpeg's own is used.");
            if (MusicFormats.Encoder(s.Format) is { } needed && !env.Encoders.Has(needed))
                throw new InvalidOperationException(L.T("This FFmpeg has no {0} encoder ({1}): choose another format or another FFmpeg build in Settings.", MusicFormats.Name(s.Format), needed));

            // ------------------------------------------------------------ download (songs of a Subsonic library)
            var notFetched = music.Subsonic is { } sub ? await FetchAsync(job, music, sub, ctx, ct) : [];
            // written back: the library's folder (mounted, or over SFTP / SMB) must be writable, tested now as before each job
            if (music.Subsonic is { Delivery: not SubsonicDelivery.Download } wb)
            {
                writeBack = ctx.SubsonicFolder?.Invoke(job, wb.AccountId) ?? (wb.WriteFolder is { Length: > 0 } local ? new LocalSubsonicFolder(local) : null);
                var why = writeBack is null ? L.T("No music folder is set for this library.") : await writeBack.TestAsync(ct);
                if (why is not null)
                {
                    if (wb.Delivery == SubsonicDelivery.WriteBack) throw new InvalidOperationException(L.T("Cannot write back into the library: {0}", why));
                    job.AppendLog("Warning: not written back, downloaded only: " + why);
                    writeBackProblem = L.T("Not written back into the library, downloaded only: {0}", why);
                    if (writeBack is not null) await writeBack.DisposeAsync();
                    writeBack = null;
                }
                else job.AppendLog("Written back into: " + writeBack!.Display);
            }

            // ------------------------------------------------------------ analyse
            job.BeginStage(L.T("Analysing tracks"), 0);
            ctx.Changed(job);
            var sources = new ConcurrentDictionary<MusicTrack, MusicSource>();
            // CUE sheets that match no file: said on their track, nothing is cut
            foreach (var t in music.Tracks.Where(t => t.Cue?.Problem is not null)) { t.Status = MusicTrackStatus.Error; t.Message = t.Cue!.Problem; }
            // SACD tracks: known from the image's table of contents, extracted by sacd_extract one by one when converted
            ReadSacds(job, music, workDir, sources, ctx);
            var live = music.Tracks.Where(t => t.Cue?.Problem is null && t.Sacd is null && !notFetched.Contains(t)).ToList();
            var probes = new ConcurrentDictionary<string, MusicSource>(StringComparer.Ordinal);
            var unreadable = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            var paths = live.Select(t => t.Source).Distinct().ToList();
            int probed = 0;
            await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (path, c) =>
            {
                try { probes[path] = await MusicProbe.ProbeAsync(ctx.Tools.Ffprobe, path, c); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Text.Json.JsonException) { unreadable[path] = FirstLine(ex.Message); }
                job.StagePercent = Interlocked.Increment(ref probed) * 100.0 / Math.Max(1, paths.Count);
                ctx.Changed(job);
            });
            if (s.Foobar2000Dsp is { Length: > 0 })   // the user's foobar2000 DSP on every track: all decoded there
                foreach (var path in paths) unreadable.TryAdd(path, "");
            if (!unreadable.IsEmpty) await DecodeWithFoobar2000Async(job, unreadable, probes, workDir, s.Foobar2000Dsp, ctx, ct);
            var misfit = await CheckCuesAsync(job, live, probes, ctx, ct);
            foreach (var t in live)
            {
                if (misfit.Contains(t)) continue;   // the sheet does not fit its file: said by CheckCuesAsync
                if (probes.TryGetValue(t.Source, out var src))
                {
                    if (t.Cue is { } cue) src = src.ForCue(cue);
                    sources[t] = src;
                    t.Summary = src.Summary;
                    t.DurationSeconds = src.Duration.TotalSeconds;
                }
                else if (!t.IsFinished)
                {
                    t.Status = MusicTrackStatus.Error;
                    t.Message = L.T("Not readable: {0}", unreadable.GetValueOrDefault(t.Source) ?? t.Source);
                }
            }

            // ------------------------------------------------------------ plan
            var outputRoot = music.OutputRoot ??= MusicPlanner.OutputRoot(music, ctx.Settings.OutputDirectory);
            job.OutputPath = outputRoot;
            job.AppendLog("Output: " + outputRoot);
            CheckWritable(outputRoot, music.Tracks.Where(t => !t.IsFinished).Sum(t => sources.TryGetValue(t, out var ts) && t.Sacd is not null ? DsdBytes(ts) : SizeOf(t.Source)));
            bool multiDisc = sources.Values.Select(v => MusicPlanner.Number(v.Tag("disc", "discnumber")).Number).Distinct().Count() > 1
                             || music.Tracks.Any(t => MusicLibrary.IsDiscFolder(Path.GetFileName(Path.GetDirectoryName(t.Relative) ?? "")));
            var plans = new Dictionary<MusicTrack, MusicTrackPlan>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notes = new List<string>();
            var warnings = new List<string>();
            foreach (var t in music.Tracks)
            {
                if (!sources.TryGetValue(t, out var src)) continue;
                t.Origin = src.Origin;
                var output = Unique(MusicPlanner.OutputPath(t, src, s, outputRoot, multiDisc), used);
                if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(t.Source), StringComparison.OrdinalIgnoreCase))
                {
                    t.Status = MusicTrackStatus.Error;
                    t.Message = L.T("The output would replace the source: choose another folder or name template.");
                    continue;
                }
                plans[t] = MusicPlanner.Plan(src, s, output, env, FolderCover(Path.GetDirectoryName(t.Source)!));
            }
            // ------------------------------------------------------------ loudness: volume tags, normalisation
            var levels = await LevelsAsync(job, sources, plans, s, notes, ctx, ct);
            foreach (var (t, level) in levels)
                plans[t] = MusicPlanner.Plan(sources[t], s, plans[t].Output, env, FolderCover(Path.GetDirectoryName(t.Source)!), level);
            foreach (var plan in plans.Values)
            {
                foreach (var n in plan.Notes) if (!notes.Contains(n)) notes.Add(n);
            }
            warnings.AddRange(MusicAdvice.For(music).Select(a => a.Line));   // the plans' own, by album: as said before Start
            foreach (var n in notes) job.AppendLog(n);
            foreach (var w in warnings) job.AppendLog("Warning: " + w);
            job.Issues = [.. warnings.Select(w => new ValidationIssue(false, w))];

            // ------------------------------------------------------------ convert
            Directory.CreateDirectory(workDir);
            CopyFolderArt(music, plans);
            double total = Math.Max(1, music.Tracks.Sum(t => Math.Max(1, t.DurationSeconds)));
            void Update()
            {
                job.StagePercent = Math.Clamp(music.Tracks.Sum(t => Math.Max(1, t.DurationSeconds) * (t.IsFinished || t.Status == MusicTrackStatus.Error ? 100 : t.Percent)) / total, 0, 100);
                job.Stage = L.T("Converting: {0} of {1} tracks", music.Finished, music.Tracks.Count);
                ctx.Changed(job);
            }
            job.BeginStage(L.T("Converting: {0} of {1} tracks", music.Finished, music.Tracks.Count), 0);
            Update();
            int parallel = s.Parallel > 0 ? s.Parallel : Math.Max(1, Environment.ProcessorCount);
            await Parallel.ForEachAsync(plans, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (kv, c) =>
            {
                var (t, plan) = (kv.Key, kv.Value);
                if (t.IsFinished && t.Output is { } done && File.Exists(done)) return;
                if (t.Cue?.Problem is not null) return;
                try
                {
                    await ConvertTrackAsync(job, t, sources[t], plan, s, workDir, ctx, Update, c);
                }
                catch (OperationCanceledException) { t.Status = MusicTrackStatus.Waiting; t.Percent = 0; throw; }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    t.Status = MusicTrackStatus.Error;
                    t.Message = FirstLine(ex.Message);
                    job.AppendLog($"ERROR {t.Relative}: {ex.Message}");
                }
                Update();
            });

            // ------------------------------------------------------------ tags from MusicBrainz (when sure)
            if (s.AutoTag && await AutoTagAsync(job, music, ctx, ct) is { } tagNote)
            {
                warnings.Add(tagNote);
                job.Issues = [.. job.Issues ?? [], new ValidationIssue(false, tagNote)];
            }

            // ------------------------------------------------------------ written back into a Subsonic library
            if (writeBack is not null) await WriteBackAsync(job, music, writeBack, s.Overwrite, ctx, ct);
            if (writeBackProblem is not null) warnings.Add(writeBackProblem);

            // ------------------------------------------------------------ result
            int failed = music.Failed, skipped = music.Tracks.Count(t => t.Status == MusicTrackStatus.Skipped);
            int warned = music.Tracks.Count(t => t.Status == MusicTrackStatus.Warning);
            int ok = music.Tracks.Count(t => t.Status is MusicTrackStatus.Done or MusicTrackStatus.Warning);
            var message = L.T("{0} of {1} tracks converted", ok, music.Tracks.Count)
                          + (skipped > 0 ? " · " + L.T("{0} already there", skipped) : "")
                          + (failed > 0 ? " · " + L.T("{0} failed", failed) : "");
            // the result: the album's own folder (with a name template, the deepest folder holding all its tracks)
            if (CommonFolder(music.Tracks.Select(t => t.Output).OfType<string>().ToList()) is { } common
                && (string.IsNullOrWhiteSpace(s.NameTemplate) ? null : common) is { } narrowed) job.OutputPath = narrowed;
            if (music.Subsonic?.Playlist is { } playlist && music.Subsonic.Delivery != SubsonicDelivery.WriteBack) WritePlaylist(job, music, playlist, sources, outputRoot);
            // the originals were only needed for this conversion (results not written back stay, and are shown)
            var stagingDir = Path.GetDirectoryName(music.Root) + Path.DirectorySeparatorChar;
            var stranded = music.Tracks.Where(t => t.Output?.StartsWith(stagingDir, StringComparison.Ordinal) == true).Select(t => t.Output!).ToList();
            if (music.Subsonic is not null && stranded.Count > 0) job.OutputPath = CommonFolder(stranded) ?? job.OutputPath;
            else if (failed == 0) ForgetDownloads(music, ctx.Store);
            var status = failed == music.Tracks.Count ? JobStatus.Error
                : failed > 0 || warned > 0 || skipped > 0 || warnings.Count > 0 ? JobStatus.Warning : JobStatus.Done;
            Complete(job, status, message, ctx);
        }
        catch (OperationCanceledException)
        {
            foreach (var t in music.Tracks.Where(t => t.Status == MusicTrackStatus.Running)) { t.Status = MusicTrackStatus.Waiting; t.Percent = 0; }
            Complete(job, JobStatus.Stopped, L.T("Stopped by user."), ctx);
        }
        catch (Exception ex)
        {
            job.AppendLog("ERROR: " + ex);
            Complete(job, JobStatus.Error, ex.Message, ctx, ex, own: true);
        }
        finally
        {
            if (writeBack is not null) await writeBack.DisposeAsync();
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            JobRunner.WriteLogFile(job, ctx.Store);
        }
    }

    /// <summary>
    /// Downloads the original of each song not converted yet (<c>download</c>: the file as it is on the server, never
    /// a transcode). Returns the songs that could not be downloaded, each with its reason; the library offline or its
    /// password refused stops the job with the reason said plainly.
    /// </summary>
    /// <summary>How foo_kna is reached (tests put a fake one here).</summary>
    public static Func<string?, CancellationToken, Task<(Foobar2000Companion? Companion, string? Why)>> Foobar2000Link { get; set; } = Foobar2000Companion.ConnectAsync;

    /// <summary>Extensions FFmpeg has no decoder for and foobar2000's components do (said on the track when nothing reads them).</summary>
    private static readonly string[] Foobar2000Only = [".ofr", ".ofs"];

    /// <summary>
    /// Files FFmpeg could not read, decoded by the user's foobar2000 through foo_kna (point 7, slice 7.F2a) into a WAV
    /// in the work folder; their tags come from foobar2000. Without it, the reason is said on the track.
    /// </summary>
    private static async Task DecodeWithFoobar2000Async(QueueJob job, ConcurrentDictionary<string, string> unreadable, ConcurrentDictionary<string, MusicSource> probes,
        string workDir, string? dsp, RunnerContext ctx, CancellationToken ct)
    {
        dsp = dsp is { Length: > 0 } ? dsp.Trim() : null;
        var dspName = dsp?.StartsWith(Foobar2000Companion.ChainPrefix, StringComparison.Ordinal) == true ? L.T("imported chain") : dsp;
        var (link, why) = await Foobar2000Link(ctx.Settings.Foobar2000Path, ct);
        if (link is null)
        {
            job.AppendLog("foobar2000: " + why);
            if (dsp is not null)   // asked for: every track says why, none is converted without it
            {
                foreach (var path in unreadable.Keys) unreadable[path] = L.T("The foobar2000 DSP \"{0}\" was asked for, but foobar2000 cannot be used: {1}", dspName ?? "", why ?? "");
                probes.Clear();
                return;
            }
            foreach (var path in unreadable.Keys.Where(p => Foobar2000Only.Contains(Path.GetExtension(p).ToLowerInvariant())))
                unreadable[path] = L.T("FFmpeg cannot read this format; foobar2000 with KnA's foo_kna component can. {0}", why ?? "");
            return;
        }
        Directory.CreateDirectory(workDir);
        foreach (var path in unreadable.Keys.Order(StringComparer.Ordinal).ToList())
        {
            var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..12];
            var wav = Path.Combine(workDir, "fb2k-" + key + ".wav");
            try
            {
                var info = await link.DecodeAsync(path, 0, wav, null, ct, dsp);
                var probe = await MusicProbe.ProbeAsync(ctx.Tools.Ffprobe, wav, ct);
                probes[path] = probe with
                {
                    Tags = info.Tags, OwnTags = true,
                    Codec = info.Lossless ? probe.Codec : (info.Codec ?? "lossy").ToLowerInvariant(), Kbps = 0,   // the WAV's says nothing
                    // after a DSP: float samples, the source's depth still says what the output should keep
                    Bits = info.Bits > 0 && !info.Float ? info.Bits : probe.Bits,
                    SampleFormat = info.Dsp is null ? probe.SampleFormat : "flt",
                };
                unreadable.TryRemove(path, out _);
                job.AppendLog($"foobar2000 decoded {Path.GetFileName(path)}: {info.Codec ?? "?"}, {info.Rate} Hz, {info.Channels} ch"
                              + (info.Bits > 0 ? $", {info.Bits} bit" : "") + (info.Lossless ? "" : " (lossy)")
                              + (info.Dsp is { } ran ? $", foobar2000 DSP \"{ran}\"" : ""));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or System.Text.Json.JsonException or TimeoutException)
            {
                unreadable[path] = L.T("foobar2000 could not decode it either: {0}", FirstLine(ex.Message));
                probes.TryRemove(path, out _);   // with a DSP asked for, FFmpeg's reading must not stand in silently
                job.AppendLog($"foobar2000 {Path.GetFileName(path)}: {ex.Message}");
            }
        }
    }

    private static async Task<HashSet<MusicTrack>> FetchAsync(QueueJob job, MusicJob music, MusicSubsonicSource sub, RunnerContext ctx, CancellationToken ct)
    {
        var failed = new HashSet<MusicTrack>();
        var pending = music.Tracks.Where(t => t.Remote is not null && !t.IsFinished && !Downloaded(t)).ToList();
        if (pending.Count == 0) return failed;
        job.BeginStage(L.T("Downloading from {0}", sub.Library), 0);
        ctx.Changed(job);
        var client = ctx.Subsonic?.Invoke(job, sub.AccountId)
                     ?? throw new InvalidOperationException(L.T("The Subsonic library “{0}” is no longer in KnA, or its password is not saved: add it again in Settings → Subsonic libraries.", sub.Library));
        try { await client.PingAsync(ct); }
        catch (SubsonicException ex) { throw new InvalidOperationException(L.T("Subsonic library “{0}”: {1}", sub.Library, ex.Message)); }
        job.AppendLog($"Subsonic: {sub.Library} ({client.BaseUri}), {pending.Count} original file(s) to download");
        Directory.CreateDirectory(music.Root);
        if (sub.CoverArt is { } cover && FolderCover(music.Root) is null && await client.CoverArtAsync(cover, ct) is { } art)
            try { await File.WriteAllBytesAsync(Path.Combine(music.Root, art.MediaType.Contains("png", StringComparison.OrdinalIgnoreCase) ? "cover.png" : "cover.jpg"), art.Bytes, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        long total = Math.Max(1, pending.Sum(t => Math.Max(1, t.Remote!.Size)));
        var progress = new System.Collections.Concurrent.ConcurrentDictionary<MusicTrack, double>();
        void Report()
        {
            job.StagePercent = Math.Clamp(pending.Sum(t => Math.Max(1, t.Remote!.Size) * progress.GetValueOrDefault(t)) * 100 / total, 0, 100);
            ctx.Changed(job);
        }
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (t, c) =>
        {
            try
            {
                await client.DownloadAsync(t.Remote!.SongId, t.Source, p => { progress[t] = p; Report(); }, c);
                progress[t] = 1;
                if (t.Remote.Size > 0 && new FileInfo(t.Source).Length != t.Remote.Size)
                    job.AppendLog($"{t.Relative}: {new FileInfo(t.Source).Length} bytes downloaded, the server said {t.Remote.Size}.");
            }
            catch (Exception ex) when (ex is SubsonicException or IOException or UnauthorizedAccessException)
            {
                lock (failed) failed.Add(t);
                t.Status = MusicTrackStatus.Error;
                t.Message = L.T("Not downloaded: {0}", FirstLine(ex.Message));
                job.AppendLog($"ERROR {t.Relative}: download: {ex.Message}");
            }
            Report();
        });
        return failed;
    }

    /// <summary>
    /// Each converted track copied next to its original in the library's folder (the API's path mapped to it), then the
    /// server asked to rescan. A track that cannot be written back keeps its result and says why.
    /// </summary>
    /// <summary>Where automatic tags are looked up (tests point it elsewhere).</summary>
    public static MusicBrainzClient Mb { get; set; } = new(new HttpClient { Timeout = TimeSpan.FromSeconds(20) },
        Environment.GetEnvironmentVariable("KNA_MUSICBRAINZ_URL") is { Length: > 0 } u ? u : null);
    public static CoverArtClient CoverArchive { get; set; } = new(new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
        Environment.GetEnvironmentVariable("KNA_COVERART_URL") is { Length: > 0 } c ? c : null);

    /// <summary>
    /// The converted album looked up on MusicBrainz (and AcoustID when set up); written only when the match is sure,
    /// with the cover where there is none and undo kept (the owner's list). Never fails the job: what stopped it is said.
    /// </summary>
    private static async Task<string?> AutoTagAsync(QueueJob job, MusicJob music, RunnerContext ctx, CancellationToken ct)
    {
        var outputs = music.Tracks.Where(t => t.Status is MusicTrackStatus.Done or MusicTrackStatus.Warning && t.Output is { } o && File.Exists(o) && AutoTagger.IsTaggable(o))
            .Select(t => t.Output!).ToList();
        if (outputs.Count == 0) return null;
        try
        {
            var problems = new List<string>();
            var foobar = new FoobarTags(ctx.Settings.Foobar2000Path, ctx.Settings.Foobar2000Tags);
            var tracks = await AutoTagger.ReadAsync(outputs, problems, foobar, ct);
            var candidates = await AutoTagger.LookupAsync(Mb, tracks, ct: ct, fingerprints: ctx.Fingerprints?.Invoke(job), problems: problems);
            if (candidates.FirstOrDefault() is not { Certain: true } best)
            {
                var top = candidates.FirstOrDefault();
                job.AppendLog("Tags: no sure match on MusicBrainz" + (top is null ? "" : $" (best: {top.Release.Artist} - {top.Release.Title}, {top.Score:0.00}: {string.Join("; ", top.Notes)})"));
                return L.T("Tags not changed: no sure match on MusicBrainz (use Fix the tags to choose)");
            }
            var plan = AutoTagger.Plan(best);
            byte[]? cover = null;
            if (best.Release.HasFront)
                try { cover = await CoverArchive.FrontAsync(best.Release.Id, ct); }
                catch (MusicBrainzException ex) { problems.Add(ex.Message); }
            var undoDir = job.Owner is { } owner ? Path.Combine(ctx.Store.DataDirectory, "users", owner.ToString("N")) : ctx.Store.DataDirectory;
            problems.AddRange(await AutoTagger.WriteAsync(plan, new TagUndoStore(undoDir), $"{best.Release.Artist} - {best.Release.Title}", ct, cover, foobar));
            if (foobar.Note is { } note) problems.Add(note);
            job.AppendLog($"Tags: {best.Release.Artist} - {best.Release.Title} (musicbrainz.org/release/{best.Release.Id}, score {best.Score:0.00})"
                + (problems.Count > 0 ? " · " + string.Join("; ", problems) : ""));
            return problems.Count > 0 ? L.T("Tags written with problems: {0}", string.Join("; ", problems)) : null;
        }
        catch (Exception ex) when (ex is MusicBrainzException or AcoustIdException)
        {
            job.AppendLog("Tags: " + ex.Message);
            return L.T("Tags not changed: {0}", ex.Message);
        }
    }

    private static async Task WriteBackAsync(QueueJob job, MusicJob music, ISubsonicFolder folder, bool overwrite, RunnerContext ctx, CancellationToken ct)
    {
        var sub = music.Subsonic!;
        var done = music.Tracks.Where(t => t.Status is MusicTrackStatus.Done or MusicTrackStatus.Warning && t.Output is { } o && File.Exists(o) && t.Remote is not null).ToList();
        if (done.Count == 0) return;
        job.BeginStage(L.T("Writing back into {0}", sub.Library), 0);
        ctx.Changed(job);
        SubsonicClient? client = null;
        try { client = ctx.Subsonic?.Invoke(job, sub.AccountId); }
        catch (InvalidOperationException ex) { job.AppendLog("Subsonic: " + ex.Message); }
        // not while the server is reading its library (up to 10 minutes; servers without getScanStatus are not waited for)
        if (client is not null)
            for (int i = 0; i < 120; i++)
            {
                try { if (!await client.ScanningAsync(ct)) break; }
                catch (SubsonicException) { break; }
                if (i == 0) job.AppendLog("The library is being scanned: waiting before writing.");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        int? skip = null;
        var written = new List<string>();
        int n = 0;
        var originals = new Dictionary<MusicTrack, IReadOnlyList<string>>();
        string? trouble = null;   // the folder itself failed (connection lost…): said instead of "the original is not there"
        try
        {
            foreach (var t in done)
            {
                (var original, skip) = await SubsonicWriteBack.LocateAsync(folder, t.Remote!.Path, t.Remote.Size, skip, ct);
                if (original is not null) originals[t] = original;
            }
            var wanted = done.Where(t => !originals.ContainsKey(t)).ToDictionary(t => t, t => new SubsonicWriteBack.Wanted(t.Source, t.Remote!.Path));
            if (wanted.Count > 0)
            {
                job.AppendLog($"The library's path does not lead to {wanted.Count} originals (e.g. {wanted.Values.First().ApiPath ?? "none given"}): looking for them by content in {folder.Display}.");
                var found = await SubsonicWriteBack.SearchAsync(folder, wanted.Values, ct);
                foreach (var (t, w) in wanted)
                    if (found.TryGetValue(w, out var parts)) originals[t] = parts;
                job.AppendLog($"Originals found by content: {wanted.Count(w => originals.ContainsKey(w.Key))} of {wanted.Count}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { trouble = ex.Message; }
        foreach (var t in done)
        {
            try
            {
                if (originals.GetValueOrDefault(t) is not { } original) throw new IOException(trouble ?? L.T("Not written back: the original is not in {0} (the API says {1}).", folder.Display, t.Remote!.Path ?? "?"));
                var parts = await SubsonicWriteBack.WriteAsync(folder, t.Output!, original, overwrite, ct);
                var dest = folder.PathOf(parts);
                written.Add(dest);
                job.AppendLog($"{t.Relative}: written back to {dest}");
                if (sub.Delivery == SubsonicDelivery.WriteBack)
                {
                    try { File.Delete(t.Output!); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    t.Output = dest;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                t.Status = MusicTrackStatus.Warning;
                t.Message = FirstLine(ex.Message);
                job.AppendLog($"Warning {t.Relative}: {ex.Message}");
            }
            job.StagePercent = ++n * 100.0 / done.Count;
            ctx.Changed(job);
        }
        if (sub.Delivery == SubsonicDelivery.WriteBack && written.Count > 0)
            job.OutputPath = folder is LocalSubsonicFolder ? CommonFolder(written) ?? job.OutputPath : folder.Display;
        if (written.Count == 0 || client is null) return;
        try
        {
            await client.StartScanAsync(ct);
            job.AppendLog("Subsonic: library rescan started.");
        }
        catch (SubsonicException ex) { job.AppendLog("Subsonic: rescan not started (" + ex.Message + "): the server's own watcher will see the files."); }
    }

    /// <summary>The song's original is already here (from an earlier run that stopped).</summary>
    private static bool Downloaded(MusicTrack t)
    {
        try { return File.Exists(t.Source) && (t.Remote!.Size <= 0 || new FileInfo(t.Source).Length == t.Remote.Size); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A converted playlist: "Name.m3u8" in its folder, the outputs in the playlist's order.</summary>
    private static void WritePlaylist(QueueJob job, MusicJob music, string playlist, IReadOnlyDictionary<MusicTrack, MusicSource> sources, string outputRoot)
    {
        var entries = music.Tracks.Where(t => t.Output is { } o && File.Exists(o)).Select(t =>
        {
            var src = sources.GetValueOrDefault(t);
            var title = src is null ? null : (src.Tag("artist") is { } a ? a + " - " : "") + (src.Tag("title") ?? Path.GetFileNameWithoutExtension(t.Output!));
            return (t.Output!, t.DurationSeconds, title);
        }).ToList();
        if (entries.Count == 0) return;
        var folder = CommonFolder(entries.Select(e => e.Item1).ToList()) ?? outputRoot;
        if (!folder.StartsWith(outputRoot, StringComparison.OrdinalIgnoreCase)) folder = outputRoot;
        var name = MusicPlanner.SafeComponent(playlist);
        var file = Path.Combine(folder, (name.Length > 0 ? name : "playlist") + ".m3u8");
        try
        {
            File.WriteAllText(file, SubsonicImport.M3u8(folder, entries), new System.Text.UTF8Encoding(false));
            job.AppendLog("Playlist: " + file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { job.AppendLog("Warning: playlist not written: " + ex.Message); }
    }

    /// <summary>The originals downloaded for a Subsonic job (KnA's own folder, never the user's files).</summary>
    public static void ForgetDownloads(MusicJob music, Settings.SettingsStore store)
    {
        if (music.Subsonic is null) return;
        var staging = Path.GetDirectoryName(music.Root);
        var root = Path.GetFullPath(SubsonicImport.StagingRoot(store.DataDirectory)) + Path.DirectorySeparatorChar;
        if (staging is null || !Path.GetFullPath(staging).StartsWith(root, StringComparison.Ordinal)) return;
        try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task ConvertTrackAsync(QueueJob job, MusicTrack t, MusicSource src, MusicTrackPlan plan, MusicSettings s,
        string workDir, RunnerContext ctx, Action update, CancellationToken ct)
    {
        var output = plan.Output;
        if (File.Exists(output) && !s.Overwrite && !string.Equals(output, t.PreviousOutput, StringComparison.OrdinalIgnoreCase))
        {
            t.Status = MusicTrackStatus.Skipped;
            t.Output = output;
            t.Message = L.T("Already there: not replaced.");
            job.AppendLog($"{t.Relative}: {output} already exists, skipped.");
            return;
        }
        t.Status = MusicTrackStatus.Running;
        t.Percent = 0;
        t.Message = null;
        update();
        // a SACD track: first taken out of the image (DST decoded) as a DSF, which is then converted like any other
        double start = 0;
        if (t.Sacd is not null)
        {
            t.Message = L.T("Reading the SACD…");
            update();
            await ExtractSacdAsync(job, t, src, ctx, p => { t.Percent = p * 0.3; update(); }, ct);
            start = plan.CopyFile ? 90 : 30;
            t.Percent = start;
            t.Message = null;
            update();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var temp = Path.Combine(Path.GetDirectoryName(output)!, TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(output));
        var tag = Guid.NewGuid().ToString("N")[..8];
        try
        {
            if (plan.CopyFile)
            {
                // DSD kept as it is: the file itself (a SACD track's extracted DSF is moved, KnA's own temporary file)
                job.AppendLog($"{t.Relative}: {src.Path} → {output} (copied as it is)");
                if (t.Sacd is not null) File.Move(src.Path, temp);
                else await CopyFileAsync(src.Path, temp, p => { t.Percent = Math.Min(99, p); update(); }, ct);
                File.Move(temp, output, overwrite: true);
                t.Output = output;
                t.Percent = 100;
                t.Status = MusicTrackStatus.Done;
                t.Message = t.Cue?.Note;
                return;
            }
            var args = plan.Args.ToList();
            if (plan.OggPicture)
            {
                var meta = Path.Combine(workDir, $"picture-{tag}.txt");
                var picture = await PictureBytesAsync(src, Path.GetDirectoryName(t.Source)!, s, workDir, tag, ctx, ct);
                if (picture is null) { args = WithoutPicture(args); }
                else
                {
                    await File.WriteAllTextAsync(meta, ";FFMETADATA1\nMETADATA_BLOCK_PICTURE=" + Convert.ToBase64String(PictureBlock(picture.Value.Bytes, picture.Value.Mime)) + "\n", ct);
                    args = args.Select(a => a == MusicPlanner.PictureFilePlaceholder ? meta : a).ToList();
                }
            }
            if (plan.ExternalEncoder is { } tool && plan.PreArgs is { } pre)
            {
                var aac = Path.Combine(workDir, $"aac-{tag}.m4a");
                var exe = tool == AudioEncoderSet.Qaac ? ctx.Tools.Qaac : ctx.Tools.Fdkaac;
                if (exe is null) throw new InvalidOperationException(L.T("{0} was not found.", tool));
                var toolArgs = tool == AudioEncoderSet.Qaac ? AudioPlanner.QaacArgs(plan.ExternalPlan!, aac) : AudioPlanner.FdkaacArgs(plan.ExternalPlan!, aac);
                job.AppendLog($"{t.Relative}: " + new EncodePlan([.. pre], "-").CommandLine(ctx.Tools.Ffmpeg) + " | " + new EncodePlan(toolArgs, aac).CommandLine(exe));
                await JobRunner.PipeAsync(ctx, [.. pre], exe, toolArgs, ct);
                t.Percent = 80;
                update();
                args = args.Select(a => a == MusicPlanner.ExternalAudioPlaceholder ? aac : a).ToList();
            }
            args.AddRange(["-progress", "pipe:1", "-nostats", "-f", plan.Muxer, temp]);
            job.AppendLog($"{t.Relative}: " + new EncodePlan(args, temp).CommandLine(ctx.Tools.Ffmpeg));
            var parser = new ProgressParser(src.Duration);
            var errors = new StringBuilder();
            var last = DateTime.MinValue;
            int exit = await JobRunner.RunStreamingAsync(ctx.Tools.Ffmpeg, args, workDir, ctx.Processes, ctx.Settings.Priority,
                line =>
                {
                    if (parser.Feed(line) is not { } p) return;
                    double pct = plan.ExternalEncoder is null ? Math.Min(99, p.Percent) : 80 + p.Percent / 5;
                    t.Percent = start + pct * (100 - start) / 100;
                    if ((DateTime.UtcNow - last).TotalMilliseconds > 300) { last = DateTime.UtcNow; update(); }
                },
                line => { lock (errors) if (errors.Length < 4000) errors.AppendLine(line); }, ct);
            if (exit != 0 || !File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new InvalidOperationException(errors.Length > 0 ? errors.ToString().Trim() : $"FFmpeg exit {exit}.");
            if (plan.Mp4Tags is { Count: > 0 } mp4Tags && !Mp4Freeform.Write(temp, mp4Tags))
                job.AppendLog($"Warning {t.Relative}: the volume tags could not be written into the M4A.");
            string? warning = null;
            if (errors.ToString().Trim() is { Length: > 0 } decodeErrors)
            {
                // FFmpeg finished but complained while decoding: the source is damaged here and there.
                warning = L.T("The source has decoding errors: listen to this track. ({0})", FirstLine(decodeErrors));
                job.AppendLog($"Warning {t.Relative}: {decodeErrors}");
            }
            if (s.Verify && plan.VerifyAs is { } pcm)
            {
                t.Message = L.T("Checking the samples…");
                update();
                var a = await PcmHashAsync(ctx.Tools.Ffmpeg, src.Path, src.AudioIndex, pcm, ct, src.Segment?.Filter);
                var b = await PcmHashAsync(ctx.Tools.Ffmpeg, temp, null, pcm, ct);
                if (a is null || b is null || a != b)
                    throw new InvalidOperationException(L.T("The output's samples differ from the source's: not kept."));
                job.AppendLog($"{t.Relative}: samples identical to the source ({b}).");
            }
            File.Move(temp, output, overwrite: true);
            t.Output = output;
            t.Percent = 100;
            t.Status = warning is null ? MusicTrackStatus.Done : MusicTrackStatus.Warning;
            t.Message = warning ?? t.Cue?.Note;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            // the extracted DSF of a SACD track is KnA's own: gone once the track is converted (or failed)
            if (t.Sacd is not null)
                try { if (File.Exists(src.Path)) File.Delete(src.Path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // ---------------------------------------------------------------- SACD

    /// <summary>
    /// The SACD tracks of the album: each image's table of contents read (area, channels, DST, times, text), each track
    /// given a source that is the DSF sacd_extract will write into the work folder. Images that cannot be read, tracks
    /// no longer on the disc and a missing sacd_extract are said on their tracks.
    /// </summary>
    private static void ReadSacds(QueueJob job, MusicJob music, string workDir, ConcurrentDictionary<MusicTrack, MusicSource> sources, RunnerContext ctx)
    {
        foreach (var t in music.Tracks.Where(t => t.Sacd?.Problem is not null)) { t.Status = MusicTrackStatus.Error; t.Message = t.Sacd!.Problem; }
        var groups = music.Tracks.Where(t => t.Sacd is { Problem: null }).GroupBy(t => t.Source).ToList();
        if (groups.Count == 0) return;
        bool pending = groups.Any(g => g.Any(t => !t.IsFinished));
        if (pending && ctx.Tools.SacdExtract is null)
        {
            foreach (var t in groups.SelectMany(g => g).Where(t => !t.IsFinished))
            {
                t.Status = MusicTrackStatus.Error;
                t.Message = L.T("sacd_extract was not found: SACD images cannot be read. It comes with KnA; if it was moved, choose it in Settings → Advanced → Companion programs.");
            }
            return;
        }
        if (pending) job.AppendLog("sacd_extract: " + ctx.Tools.SacdExtract);
        foreach (var g in groups)
        {
            SacdImage disc;
            try { disc = SacdImage.Read(g.Key); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                foreach (var t in g) { t.Status = MusicTrackStatus.Error; t.Message = ex.Message; }
                continue;
            }
            var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(g.Key)))[..10];
            job.AppendLog($"SACD {Path.GetFileName(g.Key)}: \"{disc.AlbumTitle ?? disc.DiscTitle}\" · "
                          + string.Join(", ", disc.Areas.Select(a => $"{a.Kind} {a.Channels}ch {(a.Dst ? "DST" : "DSD")} {a.Tracks.Count} tracks")));
            foreach (var n in disc.Notes) job.AppendLog("SACD: " + n);
            foreach (var t in g)
            {
                var area = disc.Area(t.Sacd!.Area);
                if (area?.Tracks.FirstOrDefault(x => x.Number == t.Sacd.Number) is not { } track)
                {
                    if (t.IsFinished) continue;
                    t.Status = MusicTrackStatus.Error;
                    t.Message = L.T("The SACD has no track {0} in its {1} area.", t.Sacd.Number, t.Sacd.Area == SacdArea.Stereo ? L.T("stereo") : L.T("multichannel"));
                    continue;
                }
                var src = SacdSource(Path.Combine(workDir, "sacd-" + key, $"{(area.Kind == SacdArea.Stereo ? "2ch" : "mch")}-{track.Number:000}.dsf"), disc, area, track);
                sources[t] = src;
                t.Summary = $"SACD {(area.Dst ? "DST" : "DSD")}64 {area.Channels}ch";
                t.DurationSeconds = track.Duration.TotalSeconds;
            }
        }
    }

    /// <summary>What ffprobe would say of the DSF sacd_extract writes: DSD64 (FFmpeg decodes it at 352.8 kHz), the disc's text as tags.</summary>
    internal static MusicSource SacdSource(string dsf, SacdImage disc, SacdAreaInfo area, SacdTrack track) => new()
    {
        Path = dsf, Container = "dsf", Codec = "dsd_lsbf_planar", SampleRate = area.SampleRate / 8, Channels = area.Channels,
        ChannelLayout = area.Channels == 2 ? "stereo" : null, Bits = 32, SampleFormat = "fltp", Duration = track.Duration,
        Tags = disc.Tags(area, track), OwnTags = true,
    };

    /// <summary>The size of a DSD source once extracted: 1 bit per sample and channel.</summary>
    private static long DsdBytes(MusicSource src) => (long)(src.Duration.TotalSeconds * src.SampleRate * src.Channels);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SacdLocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Takes the track out of its SACD image with sacd_extract (-2 / -m area, -s DSF, -c DST decoded to DSD, -t track,
    /// as its help lists them; its default leaves out the pauses between tracks), into <see cref="MusicSource.Path"/>.
    /// It runs in a folder of its own: sacd_extract reads a "sacd_extract.cfg" from the folder it is started in.
    /// </summary>
    private static async Task ExtractSacdAsync(QueueJob job, MusicTrack t, MusicSource src, RunnerContext ctx, Action<double>? progress, CancellationToken ct)
    {
        var gate = SacdLocks.GetOrAdd(src.Path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(src.Path)) return;
            var exe = ctx.Tools.SacdExtract
                      ?? throw new InvalidOperationException(L.T("sacd_extract was not found: SACD images cannot be read. It comes with KnA; if it was moved, choose it in Settings → Advanced → Companion programs."));
            var dir = src.Path + ".x";
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            var outDir = Path.Combine(dir, "out");
            Directory.CreateDirectory(outDir);   // sacd_extract does not create the output folder itself
            var number = t.Sacd!.Number.ToString(CultureInfo.InvariantCulture);
            string[] args = [t.Sacd.Area == SacdArea.Multichannel ? "-m" : "-2", "-s", "-c", "-t", number, "-i", t.Source, "-y", outDir];
            job.AppendLog($"{t.Relative}: " + new EncodePlan(args, outDir).CommandLine(exe));
            var said = new StringBuilder();
            void Line(string line)
            {
                lock (said) { if (said.Length < 4000) said.AppendLine(line); }
                var m = System.Text.RegularExpressions.Regex.Match(line, @"Completed:\s*(\d+)%");
                if (m.Success && progress is not null) progress(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
            int exit = await JobRunner.RunStreamingAsync(exe, args, dir, ctx.Processes, ctx.Settings.Priority, Line, Line, ct);
            var file = Directory.Exists(outDir) ? Directory.EnumerateFiles(outDir, "*.dsf", SearchOption.AllDirectories).FirstOrDefault() : null;
            if (exit != 0 || file is null || new FileInfo(file).Length == 0)
            {
                var tail = string.Join(" ", said.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));
                job.AppendLog($"{t.Relative}: sacd_extract exit {exit}\n{said}");
                throw new InvalidOperationException(L.T("sacd_extract could not take track {0} out of the SACD ({1}).", number, tail.Length > 0 ? tail : "exit " + exit));
            }
            File.Move(file, src.Path, overwrite: true);
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        finally { gate.Release(); SacdLocks.TryRemove(src.Path, out _); }
    }

    /// <summary>A file copied with its progress (DSD files are big).</summary>
    private static async Task CopyFileAsync(string from, string to, Action<double> progress, CancellationToken ct)
    {
        await using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
        await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true);
        var buffer = new byte[1 << 20];
        long done = 0, total = Math.Max(1, input.Length);
        int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            progress(done * 100.0 / total);
        }
    }

    // ---------------------------------------------------------------- loudness

    /// <summary>
    /// The volume tags and the normalisation gain of every track. Keep: the source's tags, turned into R128 gains for
    /// Opus (and back). Remove: none. Compute, or normalisation: every track measured as it will be encoded (its cut,
    /// its downmix), the album's loudness gated over all its blocks; normalisation turns the audio up or down to the
    /// target, never past the peak's room (full scale for lossless, −1 dBFS for lossy, whose encoders overshoot).
    /// </summary>
    private static async Task<Dictionary<MusicTrack, MusicLevel>> LevelsAsync(QueueJob job, ConcurrentDictionary<MusicTrack, MusicSource> sources,
        Dictionary<MusicTrack, MusicTrackPlan> plans, MusicSettings s, List<string> notes, RunnerContext ctx, CancellationToken ct)
    {
        var result = new Dictionary<MusicTrack, MusicLevel>();
        bool copy = s.Format == MusicFormat.Copy;
        bool normalize = s.Normalize != MusicNormalize.Off && !copy;
        if (s.Normalize != MusicNormalize.Off && copy) notes.Add(L.T("Copy keeps the audio as it is: it is not normalised."));
        MusicFormat TagFormat(MusicSource src) => s.Format == MusicFormat.Opus || (copy && src.Codec == "opus") ? MusicFormat.Opus : s.Format;
        if (s.ReplayGain != MusicGain.Compute && !normalize)
        {
            foreach (var t in plans.Keys)
            {
                var tags = s.ReplayGain == MusicGain.Remove ? MusicLoudness.Removed() : MusicLoudness.Carried(sources[t].Tags, TagFormat(sources[t]));
                if (tags is not null) result[t] = new MusicLevel(0, tags);
            }
            return result;
        }
        if (s.Format == MusicFormat.Wav) notes.Add(L.T("WAV holds no volume tags: choose FLAC, WavPack or AIFF to keep ReplayGain."));

        job.BeginStage(L.T("Measuring loudness"), 0);
        ctx.Changed(job);
        var measured = new ConcurrentDictionary<MusicTrack, MusicLoudness>();
        int done = 0;
        int parallel = s.Parallel > 0 ? s.Parallel : Math.Max(1, Environment.ProcessorCount);
        await Parallel.ForEachAsync(plans, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (kv, c) =>
        {
            try
            {
                if (kv.Key.Sacd is not null) await ExtractSacdAsync(job, kv.Key, sources[kv.Key], ctx, null, c);
                measured[kv.Key] = await MusicLoudness.MeasureAsync(ctx.Tools.Ffmpeg, sources[kv.Key], kv.Value.Channels, c);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { job.AppendLog($"Warning {kv.Key.Relative}: loudness not measured ({FirstLine(ex.Message)})."); }
            job.StagePercent = Interlocked.Increment(ref done) * 100.0 / Math.Max(1, plans.Count);
            ctx.Changed(job);
        });

        // an album: the tracks with the same album (and album artist) tag, or of the same folder without one
        string Key(MusicTrack t) => sources[t].Tag("album") is { } album
            ? (sources[t].Tag("album_artist", "albumartist", "album artist") ?? "") + "\u0002" + album
            : "\u0001" + Path.GetDirectoryName(t.Source);
        var albums = measured.GroupBy(kv => Key(kv.Key)).ToDictionary(g => g.Key, g => MusicLoudness.Album(g.Select(x => x.Value)));
        foreach (var (key, album) in albums)
            job.AppendLog($"Album {(key.StartsWith('\u0001') ? key[1..] : key.Replace('\u0002', '/'))}: {Lufs(album.Integrated)}, peak {album.Peak.ToString("0.000000", CultureInfo.InvariantCulture)}");
        double ceiling = MusicFormats.Of(s.Format).Lossless ? 1.0 : Math.Pow(10, -1 / 20.0);
        foreach (var (t, m) in measured)
        {
            var album = albums[Key(t)];
            double applied = 0;
            if (normalize)
            {
                var basis = s.Normalize == MusicNormalize.Album ? album : m;
                if (!double.IsNegativeInfinity(basis.Integrated))
                {
                    applied = s.TargetLufs - basis.Integrated;
                    if (basis.Peak > 0) applied = Math.Min(applied, 20 * Math.Log10(ceiling / basis.Peak));
                    applied = Math.Round(applied, 2);
                }
            }
            var tags = s.ReplayGain == MusicGain.Remove ? MusicLoudness.Removed() : MusicLoudness.Tags(m, album, TagFormat(sources[t]), applied);
            result[t] = new MusicLevel(applied, tags);
            job.AppendLog($"{t.Relative}: {Lufs(m.Integrated)}, peak {m.Peak.ToString("0.000000", CultureInfo.InvariantCulture)}"
                          + (applied != 0 ? $", normalised by {applied.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)} dB" : ""));
        }
        if (normalize)
            notes.Add(L.T("Normalised to {0} LUFS, {1}: the audio is turned up or down, never past the room its peaks leave.",
                s.TargetLufs.ToString("0.#", CultureInfo.InvariantCulture), s.Normalize == MusicNormalize.Album ? L.T("album by album") : L.T("track by track")));
        return result;
    }

    private static string Lufs(double v) => double.IsNegativeInfinity(v) ? "silence" : v.ToString("0.00", CultureInfo.InvariantCulture) + " LUFS";

    // ---------------------------------------------------------------- CUE sheets

    /// <summary>
    /// Every image a CUE sheet cuts must be longer than the sheet's last track start. When it is not (the sheet was
    /// matched to the wrong file by name), the folder's other audio files are measured and the one that fits is taken;
    /// when none does, the sheet's tracks are marked and the image is left untouched, rather than cut in wrong places.
    /// </summary>
    private static async Task<HashSet<MusicTrack>> CheckCuesAsync(QueueJob job, List<MusicTrack> live, ConcurrentDictionary<string, MusicSource> probes,
        RunnerContext ctx, CancellationToken ct)
    {
        var misfit = new HashSet<MusicTrack>();
        var bySheet = live.Where(t => t.Cue is { Problem: null }).GroupBy(t => t.Cue!.Sheet).ToList();
        foreach (var sheet in bySheet)
        {
            var sheetTracks = sheet.ToList();
            bool singleFile = sheetTracks.Select(t => t.Cue!.FileName).Distinct().Count() == 1;
            foreach (var group in sheetTracks.GroupBy(t => t.Source).ToList())
            {
                var cue = group.First().Cue!;
                if (!probes.TryGetValue(group.Key, out var p) || p.SampleRate <= 0) continue;   // unreadable: said per track
                if (Covers(p, cue)) continue;
                string? replacement = null;
                if (!cue.Embedded)
                {
                    var used = live.Where(t => !group.Contains(t)).Select(t => t.Source).ToHashSet(StringComparer.Ordinal);
                    var candidates = CueAlbum.AudioIn(Path.GetDirectoryName(cue.Sheet)!).Where(f => f != group.Key && !used.Contains(f)).ToList();
                    foreach (var f in candidates.Where(f => !probes.ContainsKey(f)))
                    {
                        try { probes[f] = await MusicProbe.ProbeAsync(ctx.Tools.Ffprobe, f, ct); }
                        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Text.Json.JsonException) { }
                    }
                    (int, long)? Length(string f) => probes.TryGetValue(f, out var q) && q.SampleRate > 0 ? (q.SampleRate, (long)(q.Duration.TotalSeconds * q.SampleRate)) : null;
                    var taken = new HashSet<string>(used, StringComparer.Ordinal) { group.Key };
                    var (path, _, _) = CueAlbum.Resolve(cue.Sheet, cue.FileName ?? Path.GetFileName(group.Key), cue.LastStart, cue.PositionsPerSecond,
                        candidates, taken, singleFile, Length);
                    if (path is not null && probes.TryGetValue(path, out var q2) && Covers(q2, cue)) replacement = path;
                }
                if (replacement is not null)
                {
                    var note = L.T("The CUE sheet does not fit {0} (too short): using {1}.", Path.GetFileName(group.Key), Path.GetFileName(replacement));
                    job.AppendLog(note);
                    foreach (var t in group) { t.Source = replacement; t.Cue!.Note = note; }
                    continue;
                }
                var problem = CueAlbum.NoMatch(Path.GetFileName(group.Key), p.Duration,
                    TimeSpan.FromSeconds(cue.PositionsPerSecond == 0 ? (double)cue.LastStart / p.SampleRate : (double)cue.LastStart / cue.PositionsPerSecond));
                job.AppendLog("ERROR " + Path.GetFileName(cue.Sheet) + ": " + problem);
                foreach (var t in sheetTracks) { t.Status = MusicTrackStatus.Error; t.Message = problem; misfit.Add(t); }
                break;
            }
        }
        return misfit;
    }

    /// <summary>The file is longer than the last track start the sheet puts in it.</summary>
    private static bool Covers(MusicSource p, MusicCue cue) => cue.Samples(cue.LastStart, p.SampleRate) < (long)Math.Round(p.Duration.TotalSeconds * p.SampleRate);

    // ---------------------------------------------------------------- cover art

    /// <summary>The folder's own cover picture (cover.jpg, folder.jpg, front.png…), or the album's for a CD1 / Disc 2 folder; null when none.</summary>
    public static string? FolderCover(string folder) =>
        CoverIn(folder) ?? (MusicLibrary.IsDiscFolder(Path.GetFileName(folder)) && Path.GetDirectoryName(folder) is { } album ? CoverIn(album) : null);

    private static string? CoverIn(string folder)
    {
        try
        {
            var files = Directory.EnumerateFiles(folder).Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
            foreach (var name in CoverNames)
                if (files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit;
            return files.Count == 1 ? files[0] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The pictures of the source folders are copied next to the outputs (players and servers read them there too).</summary>
    private static void CopyFolderArt(MusicJob music, Dictionary<MusicTrack, MusicTrackPlan> plans)
    {
        if (music.Settings.Cover == MusicCover.None) return;
        var folders = plans.GroupBy(p => Path.GetDirectoryName(p.Key.Source)!).Select(g => (Source: g.Key, Target: Path.GetDirectoryName(g.First().Value.Output)!)).ToList();
        // the album folder's pictures above CD1 / CD2: next to the disc folders of the output too
        if (string.IsNullOrWhiteSpace(music.Settings.NameTemplate) && music.OutputRoot is { } outRoot && folders.All(f => f.Source != music.Root))
            folders.Add((music.Root, outRoot));
        else if (folders.Count > 0 && folders.All(f => MusicLibrary.IsDiscFolder(Path.GetFileName(f.Source))) && Path.GetDirectoryName(folders[0].Source) is { } albumDir)
            folders.Add((albumDir, Path.GetDirectoryName(folders[0].Target)!));
        foreach (var (source, target) in folders.Distinct())
        {
            try
            {
                foreach (var img in Directory.EnumerateFiles(source).Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
                {
                    var dest = Path.Combine(target, Path.GetFileName(img));
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(target);
                    File.Copy(img, dest);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the tracks matter more */ }
        }
    }

    private static async Task<(byte[] Bytes, string Mime)?> PictureBytesAsync(MusicSource src, string folder, MusicSettings s, string workDir, string tag,
        RunnerContext ctx, CancellationToken ct)
    {
        var picture = await OriginalPictureAsync(src, folder, s, workDir, tag, ctx, ct);
        if (picture is null || s.CoverMaxSize <= 0) return picture;
        // A size limit: the picture scaled down as the attached pictures of the other formats are.
        var input = Path.Combine(workDir, $"cover-{tag}-in");
        var resized = Path.Combine(workDir, $"cover-{tag}-small.jpg");
        await File.WriteAllBytesAsync(input, picture.Value.Bytes, ct);
        var r = await ProcessRunner.RunAsync(ctx.Tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", input,
            "-frames:v", "1", "-filter:v", MusicPlanner.CoverFilter(s.CoverMaxSize), "-c:v", "mjpeg", "-q:v", "2", "-f", "image2", resized],
            timeout: TimeSpan.FromMinutes(1), ct: ct);
        return r.ExitCode == 0 && File.Exists(resized) ? (await File.ReadAllBytesAsync(resized, ct), "image/jpeg") : picture;
    }

    private static async Task<(byte[] Bytes, string Mime)?> OriginalPictureAsync(MusicSource src, string folder, MusicSettings s, string workDir, string tag,
        RunnerContext ctx, CancellationToken ct)
    {
        if (src.PictureIndex is { } pi)
        {
            var ext = src.PictureCodec == "png" ? ".png" : ".jpg";
            var file = Path.Combine(workDir, $"cover-{tag}{ext}");
            var r = await ProcessRunner.RunAsync(ctx.Tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", src.Path,
                "-map", "0:" + pi.ToString(CultureInfo.InvariantCulture), "-c", "copy", "-frames:v", "1", "-f", "image2", file], timeout: TimeSpan.FromMinutes(1), ct: ct);
            if (r.ExitCode == 0 && File.Exists(file)) return (await File.ReadAllBytesAsync(file, ct), ext == ".png" ? "image/png" : "image/jpeg");
        }
        if (s.Cover == MusicCover.Auto && FolderCover(folder) is { } cover)
        {
            var e = Path.GetExtension(cover).ToLowerInvariant();
            return (await File.ReadAllBytesAsync(cover, ct), e == ".png" ? "image/png" : e == ".webp" ? "image/webp" : "image/jpeg");
        }
        return null;
    }

    private static List<string> WithoutPicture(List<string> args)
    {
        var l = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "-f" && i + 3 < args.Count && args[i + 1] == "ffmetadata" && args[i + 2] == "-i" && args[i + 3] == MusicPlanner.PictureFilePlaceholder) { i += 3; continue; }
            if (args[i] == "-map_metadata:s:a:0" && i + 1 < args.Count && args[i + 1].EndsWith(":g", StringComparison.Ordinal)) { l.Add(args[i]); l.Add("-1"); i++; continue; }
            l.Add(args[i]);
        }
        return l;
    }

    /// <summary>
    /// A FLAC PICTURE block (type 3, front cover), as Ogg Vorbis / Opus carry it base64-encoded in a
    /// METADATA_BLOCK_PICTURE comment (Xiph's Vorbis comment field recommendations, FLAC format §METADATA_BLOCK_PICTURE).
    /// Width, height, depth and colours may be 0 ("unknown").
    /// </summary>
    public static byte[] PictureBlock(byte[] image, string mime)
    {
        var m = System.Text.Encoding.ASCII.GetBytes(mime);
        using var ms = new MemoryStream(32 + m.Length + image.Length);
        Span<byte> u = stackalloc byte[4];
        void U32(uint v, Span<byte> buf) { BinaryPrimitives.WriteUInt32BigEndian(buf, v); ms.Write(buf); }
        U32(3, u);                          // picture type: front cover
        U32((uint)m.Length, u); ms.Write(m);
        U32(0, u);                          // description
        U32(0, u); U32(0, u); U32(0, u); U32(0, u);   // width, height, depth, colours: unknown
        U32((uint)image.Length, u); ms.Write(image);
        return ms.ToArray();
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>MD5 of the decoded samples (the same PCM layout for both files, so containers and codecs don't matter).</summary>
    public static async Task<string?> PcmHashAsync(string ffmpeg, string file, int? stream, string pcm, CancellationToken ct, string? filter = null)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", file,
            "-map", stream is { } i ? "0:" + i.ToString(CultureInfo.InvariantCulture) : "0:a:0", .. filter is null ? Array.Empty<string>() : ["-af", filter],
            "-c:a", "pcm_" + pcm, "-f", "md5", "-"],
            timeout: TimeSpan.FromHours(1), ct: ct);
        var line = r.StdOut.Trim();
        return r.ExitCode == 0 && line.StartsWith("MD5=", StringComparison.Ordinal) ? line[4..] : null;
    }

    private static readonly ConcurrentDictionary<string, bool> SoxrCache = new(StringComparer.Ordinal);

    /// <summary>Whether the FFmpeg build was configured with libsoxr (<c>ffmpeg -buildconf</c>).</summary>
    public static async Task<bool> HasSoxrAsync(string ffmpeg, CancellationToken ct)
    {
        if (SoxrCache.TryGetValue(ffmpeg, out var known)) return known;
        var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-buildconf"], timeout: TimeSpan.FromSeconds(20), ct: ct);
        var has = (r.StdOut + r.StdErr).Contains("--enable-libsoxr", StringComparison.Ordinal);
        SoxrCache[ffmpeg] = has;
        return has;
    }

    /// <summary>The output folder can be written and has room (about the sources' size: lossless outputs are as big).</summary>
    private static void CheckWritable(string folder, long sourceBytes)
    {
        var probe = Path.Combine(folder, TempPrefix + "write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(L.T("Cannot write to {0}: {1}", folder, ex.Message));
        }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            if (drive.IsReady && drive.AvailableFreeSpace < sourceBytes + (64L << 20))
                throw new InvalidOperationException(L.T("Not enough free space in {0} ({1} MB left).", folder, drive.AvailableFreeSpace >> 20));
        }
        catch (ArgumentException) { /* network paths without drive info */ }
    }

    /// <summary>The deepest folder that holds every file, or null.</summary>
    public static string? CommonFolder(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return null;
        var common = Path.GetDirectoryName(files[0]);
        foreach (var f in files.Skip(1))
            while (common is not null && !f.StartsWith(common.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                common = Path.GetDirectoryName(common);
        return common;
    }

    private static long SizeOf(string file)
    {
        try { return new FileInfo(file).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static string Unique(string path, HashSet<string> used)
    {
        var candidate = path;
        for (int i = 2; !used.Add(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(path)}");
        return candidate;
    }

    private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? text;

    private static void Complete(QueueJob job, JobStatus status, string message, RunnerContext ctx, Exception? error = null, bool own = false)
    {
        // The album's own message only counts its tracks, each with its reason (KnownCauses.Explain).
        job.Causes = own ? KnownCauses.Of(status, message, job.Log, error, job.SourcePath, job.OutputPath) : [];
        job.Status = status;
        job.Message = message;
        job.Stage = null;
        job.StagePercent = null;
        job.FinishedAt = DateTimeOffset.Now;
        job.AppendLog($"Result: {status} - {message}");
        ctx.Changed(job);
    }
}
