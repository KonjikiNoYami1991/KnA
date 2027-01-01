using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Arr;

/// <summary>What the service needs from the program around it (the desktop app or the server).</summary>
public sealed record ArrEnvironment(HttpClient Http, Func<IReadOnlyList<ArrInstance>> Instances, Func<ArrInstance, string?> ApiKey,
    Func<IReadOnlyList<string>> Roots, Func<string, bool> Allowed, Func<string, bool> Writable);

/// <summary>One line of a dry run: the item, what would happen to it.</summary>
public sealed record ArrPreview(string Title, long Size, string? Rule, bool Convert, string Why);

public sealed record ArrDryRun(int Total, IReadOnlyList<ArrPreview> Items, IReadOnlyList<(string Rule, int Count, long Size)> Rules);

/// <summary>What "Test" found: the version, how many of the library's files (of those looked at) KnA sees.</summary>
public sealed record ArrCheck(string Version, int Files, int Looked, int Seen, string? Missing);

/// <summary>
/// Follows Radarr, Sonarr and Lidarr (point 8): reads what they imported, decides by the user's rules, queues the
/// conversion, puts the result in place of the original and tells the *arr. Everything happens on one loop, so that no
/// two steps ever touch the same file; every step is written down first, so that a restart goes on from there.
/// The *arr's file is replaced only by a complete, checked and smaller one, and is put back when anything fails.
/// The download client's files are never touched: the import's file is replaced by a rename, which leaves another hard link as it is.
/// </summary>
public sealed class ArrService : IDisposable
{
    public static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GiveUp = TimeSpan.FromDays(7);
    /// <summary>Lidarr imports an album track by track and then writes its tags: KnA looks at it once that is over.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(40);
    private const string WorkPrefix = ".kna-arr-";

    private readonly QueueService _queue;
    private readonly ArrEnvironment _env;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly SemaphoreSlim _one = new(1);
    private readonly HashSet<string> _poked = [];
    private readonly HashSet<string> _looked = [];
    private Task? _loop;

    public ArrStateStore Store { get; }
    public event Action? Changed;

    public ArrService(QueueService queue, ArrEnvironment env, bool start = true)
    {
        _queue = queue;
        _env = env;
        Store = new ArrStateStore(queue.Store.DataDirectory);
        _queue.JobChanged += OnJobChanged;
        if (start) _loop = Task.Run(LoopAsync);
    }

    public ArrClient Client(ArrInstance i) =>
        new(_env.Http, i.Kind, i.Url, _env.ApiKey(i) is { Length: > 0 } key ? key : throw new ArrException(L.T("No API key is saved for {0}: enter it again.", i.Display)));

    /// <summary>A webhook call, or "Check now": the instance is looked at at once (and once more shortly after: its history may lag behind its webhook).</summary>
    public void Poke(string instanceId)
    {
        lock (_poked) _poked.Add(instanceId);
        _wake.Release();
        _ = Task.Delay(TimeSpan.FromSeconds(20), _stop.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            lock (_poked) _poked.Add(instanceId);
            _wake.Release();
        }, TaskScheduler.Default);
    }

    /// <summary>"Check now": looks at the instance and answers when it is done.</summary>
    public async Task CheckNowAsync(string instanceId, CancellationToken ct = default)
    {
        lock (_poked) _poked.Add(instanceId);
        await TurnAsync(ct);
    }

    /// <summary>The instance is gone: its memory goes, conversions still running are dropped (the originals stay).</summary>
    public async Task ForgetAsync(string instanceId)
    {
        await _one.WaitAsync();
        try
        {
            foreach (var p in Store.Read(d => d.Pending.Where(p => p.InstanceId == instanceId).ToList()))
                if (p.Stage is ArrStage.Converting or ArrStage.Held) Cancel(p, "");
            Store.Change(d => { d.Pending.RemoveAll(p => p.InstanceId == instanceId); d.Instances.Remove(instanceId); });
        }
        finally { _one.Release(); }
    }

    private void OnJobChanged(QueueJob job)
    {
        if (job.Status is JobStatus.Done or JobStatus.Warning or JobStatus.Error && Store.Read(d => d.Pending.Any(p => p.JobId == job.Id && p.Stage == ArrStage.Converting)))
            try { _wake.Release(); } catch (ObjectDisposedException) { }
    }

    private async Task LoopAsync()
    {
        try
        {
            Recover();
            await Task.Delay(TimeSpan.FromSeconds(10), _stop.Token);
            while (true)
            {
                await TurnAsync(_stop.Token);
                await _wake.WaitAsync(TimeSpan.FromMinutes(1), _stop.Token);
                while (_wake.Wait(0)) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _queue.Store.WriteCrashLog(ex, "arr"); }
    }

    /// <summary>One turn: jobs that ended, then each instance whose time has come.</summary>
    internal async Task TurnAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            HashSet<string> poked;
            lock (_poked) { poked = [.. _poked]; _poked.Clear(); }
            await FinishAsync(ct);
            foreach (var i in _env.Instances())
            {
                var (last, due) = Store.Read(d => d.Instances.GetValueOrDefault(i.Id) is { } s ? (s.LastCheck, s.Waiting.Any(w => w.Next <= DateTimeOffset.Now)) : (null, false));
                if (!poked.Contains(i.Id) && !due && last is { } l && DateTimeOffset.Now - l < PollEvery) continue;
                await LookAsync(i, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _queue.Store.WriteCrashLog(ex, "arr"); }
        finally { _one.Release(); }
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- imports

    private async Task LookAsync(ArrInstance i, CancellationToken ct)
    {
        if (!i.Enabled || !i.Rules.Any(r => r.Enabled))
        {
            // no rule on: nothing is followed, and what is imported meanwhile is not taken up later by surprise
            if (Store.Read(d => d.Instances.GetValueOrDefault(i.Id)?.LastSeen) is not null) Store.Of(i.Id, s => { s.LastSeen = null; s.Waiting.Clear(); });
            return;
        }
        try
        {
            var client = Client(i);
            var since = Store.Read(d => d.Instances.GetValueOrDefault(i.Id)?.LastSeen);
            var taken = 0;
            if (since is null)
            {
                var from = await client.NewestAsync(ct);
                Store.Of(i.Id, s => { s.LastSeen = from; s.Write(L.T("Following what {0} imports from now on.", i.Display)); });
            }
            else
            {
                foreach (var import in await client.ImportsSinceAsync(since.Value, ct))
                {
                    taken += await TakeAsync(i, client, import, 0, ct) ? 1 : 0;
                    Store.Of(i.Id, s => s.LastSeen = import.Date);
                }
                foreach (var w in Store.Read(d => d.Instances[i.Id].Waiting.Where(w => w.Next <= DateTimeOffset.Now).ToList()))
                {
                    Store.Of(i.Id, s => s.Waiting.Remove(w));
                    taken += await TakeAsync(i, client, w.Import, w.Tries, ct) ? 1 : 0;
                }
            }
            if (i.Kind == ArrKind.Lidarr && i.Rules.Any(r => r is { Enabled: true, CueImage: true }))
                foreach (var stuck in await client.StuckAsync(ct))
                    taken += await TakeImageAsync(i, client, stuck, ct) ? 1 : 0;
            Store.Of(i.Id, s =>
            {
                s.LastCheck = DateTimeOffset.Now;
                s.LastFailed = false;
                s.LastMessage = taken > 0 ? L.T("{0} queued", taken) : L.T("nothing new to convert");
            });
        }
        catch (ArrException ex)
        {
            Store.Of(i.Id, s =>
            {
                if (s.LastMessage != ex.Message) s.Write("✕ " + ex.Message);   // offline for hours: said once
                s.LastCheck = DateTimeOffset.Now;
                s.LastFailed = true;
                s.LastMessage = ex.Message;
            });
        }
    }

    /// <summary>One imported file (Lidarr: its album): true when a job was queued.</summary>
    private async Task<bool> TakeAsync(ArrInstance i, ArrClient client, ArrImport import, int tries, CancellationToken ct)
    {
        if (i.Kind == ArrKind.Lidarr && tries == 0 && DateTimeOffset.Now - import.Date is var age && age < Settle && age > -TimeSpan.FromHours(1))
        {
            Store.Of(i.Id, s => s.Waiting.Add(new(import, DateTimeOffset.Now + Settle, 0)));
            return false;
        }
        ArrItem? item;
        try { item = (await client.ItemAsync(import.ItemId, ct)).FirstOrDefault(x => x.Files.Any(f => f.Path == import.Path)); }
        catch (ArrException ex) when (ex.Status == 404) { return false; }   // deleted meanwhile
        if (item is null) return false;   // renamed or replaced: a later import says so
        item = item with { Upgrade = import.Upgrade };
        if (!_looked.Add(i.Id + item.Key) && tries == 0) return false;   // the other tracks of an album, or poll + webhook
        try { return await ConvertAsync(i, client, item, ct); }
        catch (ArrLaterException ex)
        {
            var first = tries == 0;
            var again = DateTimeOffset.Now + TimeSpan.FromMinutes(Math.Min(720, Math.Pow(2, tries)));
            var give = again - import.Date > GiveUp + TimeSpan.FromHours(12);
            Store.Of(i.Id, s =>
            {
                if (first || give) s.Write("✕ " + item.Title + ": " + ex.Message + (give ? "" : " " + L.T("KnA tries again by itself.")));
                if (!give) s.Waiting.Add(new(import, again, tries + 1));
            });
            return false;
        }
    }

    /// <summary>Something that may pass by itself: a share offline, a folder read-only now.</summary>
    private sealed class ArrLaterException(string message) : Exception(message);

    private static string Key(ArrFile f) => f.Path + ":" + f.Size;

    /// <summary>Finds the item's files here, decides by the rules and queues the job. True when queued.</summary>
    private async Task<bool> ConvertAsync(ArrInstance i, ArrClient client, ArrItem item, CancellationToken ct)
    {
        if (Store.Read(d => d.Instances.GetValueOrDefault(i.Id)?.Handled.ToHashSet() is { } h && item.Files.All(f => h.Contains(Key(f))))) return false;
        var local = item.Files.Select(f => Local(i, f.Path, f.Size)
            ?? throw new ArrLaterException(L.T("KnA does not see {0}: is the folder shared with KnA? (Settings → {1} → Folders)", f.Path, i.Kind))).ToList();
        if (item.Kind != ArrKind.Lidarr && _queue.Tools is { } tools)
        {
            try { item = ArrRules.WithMedia(item, await MediaProber.For(tools).ProbeAsync(local[0], ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { Log(i, "✕ " + item.Title + ": " + ex.Message.Split('\n')[0]); return false; }
        }
        if (ArrRules.Decide(i.Rules, item) is not var (rule, why)) { Log(i, L.T("{0}: no rule applies, left as it is", item.Title)); return false; }
        if (rule.Action == ArrAction.Leave) { Log(i, L.T("{0}: left as it is by “{1}” ({2})", item.Title, rule.Name, why)); return false; }
        if (ArrRules.Problem(rule, i.Kind, t => Resolve(i.Kind, t) is not null) is { } problem) { Log(i, $"✕ {item.Title} · {rule.Name}: {problem}"); return false; }

        var music = item.Kind == ArrKind.Lidarr ? ((MusicSettings)Resolve(i.Kind, rule.Target)!) : null;
        if (music is not null && SkipMusic(item, rule, music) is { } skip) { Log(i, $"{item.Title}: {skip}"); return false; }
        foreach (var l in local.Where(_ => rule.Files != ArrFiles.Elsewhere))
            if (!_env.Writable(l)) throw new ArrLaterException(L.T("KnA may not write in {0}.", Path.GetDirectoryName(l) ?? l));

        Supersede(i, item);
        var id = Guid.NewGuid().ToString("N")[..12];
        var root = CommonFolder(local);
        string? work = null;
        string output;
        if (rule.Files == ArrFiles.Elsewhere)
        {
            output = Path.Combine(rule.OutputFolder!, item.Folder.TrimEnd('/', '\\').Split('/', '\\')[^1]);
            if (!_env.Writable(output)) throw new ArrLaterException(L.T("KnA may not write in {0}.", output));
        }
        else output = work = MakeWork(root, id);

        QueueJob? job;
        if (music is not null)
        {
            // the names stay the *arr's: only the extension changes
            var m = MusicLibrary.Create(root, local, music with { OutputFolder = output, NameTemplate = null, Overwrite = false });
            job = _queue.AddSubsonic([m]).FirstOrDefault();
        }
        else job = _queue.AddPaths([local[0]], (JobSettings)Resolve(i.Kind, rule.Target)!, null, new JobEdit { OutputFolder = output }).FirstOrDefault();
        if (job is null) { Discard(work); Log(i, "✕ " + L.T("{0}: KnA does not convert this kind of file.", item.Title)); return false; }

        var sources = local.Select((l, n) => new ArrSource(l, item.Files[n], item.Files[n].Size, File.GetLastWriteTimeUtc(l))).ToList();
        Queued(i, new ArrPending { Id = id, JobId = job.Id, InstanceId = i.Id, RuleName = rule.Name, Files = rule.Files, Item = item, Sources = sources, Work = work }, rule, why);
        return true;
    }

    private void Queued(ArrInstance i, ArrPending p, ArrRule rule, string why)
    {
        Store.Change(d =>
        {
            d.Pending.Add(p);
            if (!d.Instances.TryGetValue(i.Id, out var s)) d.Instances[i.Id] = s = new();
            foreach (var f in p.Item.Files) s.Done(Key(f));
            s.Write(L.T("{0}: queued by “{1}” ({2})", p.Item.Title, rule.Name, why));
        });
        if (rule.First) _queue.Move(p.JobId, -100_000);
        if (!_queue.IsRunning)
            try { _queue.Start(j => j.Id == p.JobId); } catch (InvalidOperationException ex) { Log(i, "✕ " + ex.Message); }
    }

    /// <summary>An album is not converted for nothing, nor lossy audio without being asked by name.</summary>
    private static string? SkipMusic(ArrItem item, ArrRule rule, MusicSettings target)
    {
        var have = (item.AudioCodec ?? "").ToUpperInvariant();
        var format = MusicFormats.Name(target.Format).ToUpperInvariant();
        if (target.Format == MusicFormat.Copy) return L.T("already in tracks, nothing to convert");
        if (have.Contains(format, StringComparison.Ordinal) && target is { MaxBitDepth: 0, MaxSampleRate: 0 }) return L.T("already {0}", format);
        string[] lossless = ["FLAC", "ALAC", "APE", "WAV", "PCM", "WAVPACK", "AIFF", "DSD", "TAK", "TTA"];
        return have.Length == 0 || lossless.Any(have.Contains) || rule.AudioCodecs.Count > 0 ? null
            : L.T("already lossy ({0}): left as it is (a rule converts it only when it names that codec)", item.AudioCodec!);
    }

    /// <summary>A better release arrived for something KnA is converting: the old job goes.</summary>
    private void Supersede(ArrInstance i, ArrItem item)
    {
        foreach (var p in Store.Read(d => d.Pending.Where(p => p.InstanceId == i.Id && p.Stage == ArrStage.Converting && p.Item.ItemId == item.ItemId).ToList()))
            if (p.Sources.Any(s => item.Files.Any(f => f.Path == s.Remote.Path)) || p.Sources.Any(s => !Unchanged(s))) Cancel(p, L.T("{0}: replaced by a newer import, its conversion is dropped", p.Item.Title));
    }

    private void Cancel(ArrPending p, string message)
    {
        if (_queue.CurrentJob?.Id == p.JobId)
        {
            _queue.StopJobs(j => j.Id == p.JobId);
            for (var n = 0; n < 100 && _queue.CurrentJob?.Id == p.JobId; n++) Thread.Sleep(100);
        }
        _queue.Remove([p.JobId]);
        Drop(p, message);
    }

    private void Drop(ArrPending p, string message)
    {
        if (p.Work is { } w) Discard(w);
        Store.Change(d => { d.Pending.RemoveAll(x => x.Id == p.Id); if (d.Instances.TryGetValue(p.InstanceId, out var s)) s.Write(message); });
    }

    private void Log(ArrInstance i, string line) => Store.Of(i.Id, s => s.Write(line));

    // ---------------------------------------------------------------- Lidarr: an image with a CUE sheet

    /// <summary>
    /// A download Lidarr could not import because it is one image with a CUE sheet: split into tracks in the music
    /// folder, then given to Lidarr track by track. The download itself is only read.
    /// </summary>
    private async Task<bool> TakeImageAsync(ArrInstance i, ArrClient client, ArrStuck stuck, CancellationToken ct)
    {
        var key = "download:" + stuck.DownloadId;
        if (Store.Read(d => d.Instances.GetValueOrDefault(i.Id)?.Handled.Contains(key) == true)) return false;
        void Once(string line) { if (_looked.Add(i.Id + key + line)) Log(i, line); }

        if (Local(i, stuck.OutputPath, -1) is not { } folder)
        {
            Once("✕ " + L.T("{0}: KnA does not see the download ({1}). Share its folder with KnA (reading is enough).", stuck.Title, stuck.OutputPath));
            return false;
        }
        MusicJob? album = null;
        foreach (var (root, files) in MusicLibrary.Albums([folder]))
            if (MusicLibrary.Create(root, files, new MusicSettings()) is var job && job.Tracks.Any(t => t.Cue is not null)) { album = job; break; }
        if (album is null || album.Tracks.Any(t => t.Cue is null)) return false;   // another problem: Lidarr's own page says it

        var item = await client.AlbumAsync(stuck.ArtistId, stuck.AlbumId, ct) with { CueImage = true };
        if (ArrRules.Decide(i.Rules, item) is not var (rule, why) || rule.Action == ArrAction.Leave) return false;
        if (ArrRules.Problem(rule, i.Kind, t => Resolve(i.Kind, t) is not null) is { } problem) { Once($"✕ {item.Title} · {rule.Name}: {problem}"); return false; }
        var release = (await client.ReleasesAsync(stuck.AlbumId, album.Tracks.Count, ct)).Select(r => (Release: r, Off: Distance(r, album))).Where(x => x.Off is not null)
            .OrderByDescending(x => x.Release.Monitored).ThenBy(x => x.Off).Select(x => x.Release).FirstOrDefault();
        if (release is null)
        {
            Once("✕ " + L.T("{0}: the CUE sheet has {1} tracks that no release Lidarr knows of this album matches: left as it is.", item.Title, album.Tracks.Count));
            return false;
        }
        var library = Parent(item.Folder);
        if (Local(i, library, -1) is not { } music || !_env.Writable(music))
        {
            Once("✕ " + L.T("{0}: KnA cannot write in Lidarr's music folder ({1}).", item.Title, library));
            return false;
        }
        var id = Guid.NewGuid().ToString("N")[..12];
        string work;
        try { work = MakeWork(music, id); }
        catch (ArrLaterException ex) { Once("✕ " + item.Title + ": " + ex.Message); return false; }
        var settings = (MusicSettings)Resolve(i.Kind, rule.Target)! with { OutputFolder = work, NameTemplate = null };
        var queued = _queue.AddSubsonic([MusicLibrary.Create(album.Root, [.. album.Tracks.Select(t => t.Cue!.Sheet).Concat(album.Tracks.Select(t => t.Source)).Distinct()], settings)]).First();
        Store.Of(i.Id, s => s.Done(key));
        Queued(i, new ArrPending { Id = id, JobId = queued.Id, InstanceId = i.Id, RuleName = rule.Name, Item = item, Work = work, DownloadId = stuck.DownloadId, Release = release }, rule, why);
        return true;
    }

    /// <summary>
    /// How far the sheet's track lengths (the last of a file has none) are from the release's, in seconds all together; null when it is not
    /// that release: another number of tracks, or one more than 15 seconds off.
    /// </summary>
    internal static double? Distance(ArrRelease release, MusicJob album)
    {
        if (release.Tracks.Count != album.Tracks.Count) return null;
        double all = 0;
        for (var n = 0; n < album.Tracks.Count; n++)
        {
            if (album.Tracks[n].Cue is not { End: { } end } c || release.Tracks[n].Seconds <= 0) continue;
            var off = Math.Abs((end - c.Start) / (double)c.PositionsPerSecond - release.Tracks[n].Seconds);
            if (off > 15) return null;
            all += off;
        }
        return all;
    }

    // ---------------------------------------------------------------- after the conversion

    private async Task FinishAsync(CancellationToken ct)
    {
        foreach (var p in Store.Read(d => d.Pending.ToList()))
        {
            if (p.Stage == ArrStage.Held || p.Next > DateTimeOffset.Now) continue;
            if (p.Stage == ArrStage.Telling) { await TellAsync(p, ct); continue; }
            // converted before, then something was in the way (or KnA was closed): the job may be gone from the queue by now
            if (p.Sources.Count > 0 && p.Sources.All(s => s.Output is not null && File.Exists(s.Output))) { await PlaceAsync(p, ct); continue; }
            if (_queue.Find(p.JobId) is not { } job) { Drop(p, L.T("{0}: taken out of the queue, the original stays", p.Item.Title)); continue; }
            if (job.Status is not (JobStatus.Done or JobStatus.Warning or JobStatus.Error))
            {
                // the *arr deleted or replaced the file KnA is reading: that conversion is no longer wanted
                if (p.Sources.Any(s => !Unchanged(s))) Cancel(p, L.T("{0}: the original changed meanwhile, its conversion is dropped", p.Item.Title));
                continue;
            }
            if (job.Status == JobStatus.Error) { Drop(p, "✕ " + L.T("{0}: the conversion failed, the original stays: {1}", p.Item.Title, job.Message ?? "")); continue; }
            if (!Collect(p, job)) { Drop(p, "✕ " + L.T("{0}: the conversion is not complete, the original stays", p.Item.Title)); continue; }
            if (p.Files == ArrFiles.Elsewhere) { Drop(p, "✓ " + L.T("{0}: converted into {1}", p.Item.Title, Path.GetDirectoryName(p.Sources[0].Output)!)); continue; }
            if (job.Status == JobStatus.Warning)
            {
                p.Stage = ArrStage.Held;
                p.Message = job.Message is { Length: > 0 } w ? w : L.T("converted with warnings: see its log in the queue");
                Save(p, L.T("{0}: converted with a warning ({1}): the original stays until you decide", p.Item.Title, p.Message));
                continue;
            }
            await PlaceAsync(p, ct);
        }
    }

    private static bool Unchanged(ArrSource s)
    {
        // the folder gone with the file is more likely a share offline
        try { return s.Local.Length == 0 || !Directory.Exists(Path.GetDirectoryName(s.Local)) || new FileInfo(s.Local) is { Exists: true } f && f.Length == s.Size && f.LastWriteTimeUtc == s.Written; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }   // unknown now: looked at again
    }

    private void Save(ArrPending p, string? line = null) => Store.Change(d =>
    {
        var at = d.Pending.FindIndex(x => x.Id == p.Id);
        if (at >= 0) d.Pending[at] = p;
        if (line is not null && d.Instances.TryGetValue(p.InstanceId, out var s)) s.Write(line);
    });

    /// <summary>The job's outputs next to their sources; false when one is missing.</summary>
    private static bool Collect(ArrPending p, QueueJob job)
    {
        if (job.Music is not { } m)
        {
            if (job.OutputPath is not { } o || !File.Exists(o)) return false;
            p.Sources = [p.Sources[0] with { Output = o }];
            return true;
        }
        if (m.Tracks.Any(t => t.Output is not { } o || !File.Exists(o))) return false;
        if (p.Release is not { } release)
        {
            var byFile = m.Tracks.GroupBy(t => t.Source).ToDictionary(g => g.Key, g => g.First().Output);
            if (m.Tracks.Count != p.Sources.Count || p.Sources.Any(s => !byFile.ContainsKey(s.Local))) return false;
            p.Sources = [.. p.Sources.Select(s => s with { Output = byFile[s.Local] })];
            return true;
        }
        if (release.Tracks.Count != m.Tracks.Count) return false;
        p.Sources = [.. m.Tracks.Select((t, n) => new ArrSource("", new ArrFile(0, "", 0) { TrackIds = [release.Tracks[n].Id] }, 0, default) { Output = t.Output })];
        return true;
    }

    /// <summary>The user's decision on a conversion that ended with a warning.</summary>
    public async Task<bool> ResolveHeldAsync(string pendingId, bool replace, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            if (Store.Read(d => d.Pending.FirstOrDefault(p => p.Id == pendingId && p.Stage == ArrStage.Held)) is not { } p) return false;
            if (replace) await PlaceAsync(p, ct);
            else Drop(p, L.T("{0}: the converted file was discarded, the original stays", p.Item.Title));
            return true;
        }
        finally { _one.Release(); }
    }

    /// <summary>Checks the converted files once more, then swaps them with the originals.</summary>
    private async Task PlaceAsync(ArrPending p, CancellationToken ct)
    {
        var title = p.Item.Title;
        if (p.Sources.Any(s => s.Output is null || !File.Exists(s.Output))) { Drop(p, "✕ " + L.T("{0}: the conversion is not complete, the original stays", title)); return; }
        if (p.Release is null)
        {
            if (p.Sources.Any(s => !Directory.Exists(Path.GetDirectoryName(s.Local)))) { Later(p, L.T("{0}: its folder cannot be reached now", title)); return; }
            if (p.Sources.Any(s => !Unchanged(s) || !File.Exists(s.Local))) { Drop(p, L.T("{0}: the original changed meanwhile, its conversion is dropped", title)); return; }
            if (p.Item.Kind != ArrKind.Lidarr)
            {
                var (from, to) = (new FileInfo(p.Sources[0].Local).Length, new FileInfo(p.Sources[0].Output!).Length);
                if (p.Files == ArrFiles.Replace && to >= from)
                {
                    Drop(p, L.T("{0}: the converted file is not smaller ({1} against {2}), the original stays", title, SizeEstimate.Format(to), SizeEstimate.Format(from)));
                    return;
                }
                if (_queue.Tools is { } tools)
                    try
                    {
                        var made = await MediaProber.For(tools).ProbeAsync(p.Sources[0].Output!, ct);
                        var minutes = made.Duration.TotalMinutes;
                        if (made.PrimaryVideo is null || p.Item.Minutes > 0 && Math.Abs(minutes - p.Item.Minutes) > Math.Max(0.05, p.Item.Minutes * 0.01))
                        {
                            Drop(p, "✕ " + L.T("{0}: the converted file is not as long as the original, which stays", title));
                            return;
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException) { Drop(p, "✕ " + title + ": " + ex.Message.Split('\n')[0]); return; }
            }
        }
        try
        {
            if (p.Release is not null) Stage(p); else if (p.Files == ArrFiles.KeepBoth) Beside(p); else await SwapAsync(p, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the originals are back in place: tried again later, then left alone
            p.Stage = ArrStage.Converting;
            Later(p, title + ": " + ex.Message);
            return;
        }
        catch (ArrException ex) { p.Stage = ArrStage.Converting; Later(p, title + ": " + ex.Message); return; }
        if (p.Files == ArrFiles.KeepBoth && p.Release is null) { Drop(p, "✓ " + L.T("{0}: converted, next to the original", title)); return; }
        await TellAsync(p, ct);
    }

    private void Later(ArrPending p, string why)
    {
        var first = p.Tries == 0;
        p.Next = DateTimeOffset.Now + TimeSpan.FromMinutes(Math.Min(720, Math.Pow(2, p.Tries++)));
        if (p.Tries > 24) { Drop(p, "✕ " + why); return; }   // about a week
        Save(p, first ? "✕ " + why + " " + L.T("KnA tries again by itself.") : null);
    }

    private static void Beside(ArrPending p)
    {
        for (var n = 0; n < p.Sources.Count; n++)
        {
            var s = p.Sources[n];
            var to = Path.Combine(Path.GetDirectoryName(s.Local)!, Path.GetFileName(s.Output!));
            if (File.Exists(to)) throw new IOException(L.T("{0} is already there.", to));
            File.Move(s.Output!, to);
        }
    }

    /// <summary>The split tracks, still hidden, get a folder Lidarr looks into; Lidarr moves them out of it.</summary>
    private static void Stage(ArrPending p)
    {
        var open = Path.Combine(Path.GetDirectoryName(p.Work!)!, "KnA import " + p.Id);
        if (!Directory.Exists(open)) Directory.Move(p.Work!, open);
        p.Sources = [.. p.Sources.Select(s => s with { Placed = Path.Combine(open, Path.GetRelativePath(p.Work!, s.Output!)) })];
    }

    /// <summary>
    /// Originals into the work folder, converted files into their place, all or none. Both are renames on the same disk:
    /// at every moment one of the two is complete under its name or in the work folder.
    /// </summary>
    private async Task SwapAsync(ArrPending p, CancellationToken ct)
    {
        var i = _env.Instances().FirstOrDefault(x => x.Id == p.InstanceId);
        if (i is not null) p.Monitored = [.. await Client(i).MonitoredAsync(p.Item, ct)];
        p.Sources = [.. p.Sources.Select(s => s with { Placed = Path.Combine(Path.GetDirectoryName(s.Local)!, Path.GetFileNameWithoutExtension(s.Local) + Path.GetExtension(s.Output!)) })];
        foreach (var s in p.Sources)
            if (s.Placed != s.Local && File.Exists(s.Placed)) throw new IOException(L.T("{0} is already there.", s.Placed!));
        p.Stage = ArrStage.Swapping;
        Save(p);
        var done = 0;
        try
        {
            for (; done < p.Sources.Count; done++) SwapOne(p, done);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            for (; done >= 0; done--) UndoOne(p, done);
            throw;
        }
        p.Stage = ArrStage.Telling;
        p.Tries = 0;
        Store.Change(d =>
        {
            var at = d.Pending.FindIndex(x => x.Id == p.Id);
            if (at >= 0) d.Pending[at] = p;
            if (!d.Instances.TryGetValue(p.InstanceId, out var s)) return;
            foreach (var f in p.Sources) s.Done(Remote(p, f) + ":" + new FileInfo(f.Placed!).Length);
        });
        Discard(p.Work);   // the originals too: the new files are all in place
    }

    private static string Backup(ArrPending p, int n) => Path.Combine(p.Work!, $"original-{n}{Path.GetExtension(p.Sources[n].Local)}");

    private static void SwapOne(ArrPending p, int n)
    {
        var s = p.Sources[n];
        if (!OperatingSystem.IsWindows())   // the *arr's own permissions, which other programs rely on
            try { File.SetUnixFileMode(s.Output!, File.GetUnixFileMode(s.Local)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        File.Move(s.Local, Backup(p, n));
        File.Move(s.Output!, s.Placed!);
    }

    private static void UndoOne(ArrPending p, int n)
    {
        if (n >= p.Sources.Count) return;
        var s = p.Sources[n];
        var backup = Backup(p, n);
        if (!File.Exists(backup)) return;
        if (File.Exists(s.Placed) && !File.Exists(s.Output)) File.Move(s.Placed!, s.Output!);
        File.Move(backup, s.Local);
    }

    /// <summary>KnA was killed in the middle of a swap: the originals go back to their place, and it is done again.</summary>
    internal void Recover()
    {
        foreach (var p in Store.Read(d => d.Pending.Where(p => p.Stage == ArrStage.Swapping).ToList()))
        {
            try { for (var n = p.Sources.Count - 1; n >= 0; n--) UndoOne(p, n); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Later(p, p.Item.Title + ": " + ex.Message); continue; }
            p.Stage = ArrStage.Converting;
            p.Sources = [.. p.Sources.Select(s => s with { Written = File.Exists(s.Local) ? File.GetLastWriteTimeUtc(s.Local) : s.Written })];
            Save(p);
        }
    }

    /// <summary>The placed file as the *arr names it: the original's folder there, the new name.</summary>
    private static string Remote(ArrPending p, ArrSource s)
    {
        var r = s.Remote.Path;
        return r[..(r.LastIndexOfAny(['/', '\\']) + 1)] + Path.GetFileName(s.Placed!);
    }

    private static string Parent(string remote) { var t = remote.TrimEnd('/', '\\'); return t[..Math.Max(1, t.LastIndexOfAny(['/', '\\']))]; }

    /// <summary>Makes the *arr read the new files; offline, it is tried again for a week.</summary>
    private async Task TellAsync(ArrPending p, CancellationToken ct)
    {
        var title = p.Item.Title;
        if (_env.Instances().FirstOrDefault(x => x.Id == p.InstanceId) is not { } i) { Store.Change(d => d.Pending.RemoveAll(x => x.Id == p.Id)); return; }
        if (p.Stage != ArrStage.Telling) { p.Stage = ArrStage.Telling; p.Tries = 0; Save(p); }
        try
        {
            var client = Client(i);
            bool known;
            if (p.Release is { } release) known = await GiveTracksAsync(p, i, client, release, ct);
            else if (p.Item.Kind == ArrKind.Lidarr)
            {
                var files = p.Sources.Where(s => s.Remote.TrackIds.Count > 0).ToDictionary(s => Remote(p, s), s => (s.Remote.TrackIds, s.Remote.Known));
                var ids = files.Values.SelectMany(f => f.TrackIds).ToHashSet();
                await client.RescanAsync(p.Item, ct);
                var rel = (await client.ReleasesAsync(p.Item.AlbumId, 0, ct)).FirstOrDefault(r => ids.All(t => r.Tracks.Any(x => x.Id == t)));
                known = rel is not null && await client.ImportTracksAsync(CommonRemote([.. files.Keys]), p.Item.ItemId, p.Item.AlbumId, rel.Id, files, move: false, ct: ct);
            }
            else
            {
                await client.RescanAsync(p.Item, ct);
                known = await client.KeepKnownAsync(p.Item, Remote(p, p.Sources[0]), p.Sources[0].Remote.Known, ct);
                if (p.Monitored is { Count: > 0 } m) await client.MonitorAgainAsync(m, ct);
            }
            if (!known) throw new ArrException(L.T("{0} has not taken the new file yet.", i.Display));
            var saved = p.Release is null ? p.Item.Size - p.Sources.Sum(s => new FileInfo(s.Placed!) is { Exists: true } f ? f.Length : 0) : 0;
            Drop(p, "✓ " + (p.Release is not null ? L.T("{0}: split into {1} tracks and imported by {2}", title, p.Sources.Count, i.Display)
                : L.T("{0}: replaced, {1} knows the new file ({2} saved)", title, i.Display, SizeEstimate.Format(Math.Max(0, saved)))));
        }
        catch (Exception ex) when (ex is ArrException or IOException or UnauthorizedAccessException) { Later(p, title + ": " + ex.Message); }
    }

    private async Task<bool> GiveTracksAsync(ArrPending p, ArrInstance i, ArrClient client, ArrRelease release, CancellationToken ct)
    {
        var open = Path.Combine(Path.GetDirectoryName(p.Work!)!, "KnA import " + p.Id);
        var remote = Parent(p.Item.Folder) + (p.Item.Folder.Contains('\\') ? "\\" : "/") + Path.GetFileName(open);
        var sep = remote.Contains('\\') ? '\\' : '/';
        var files = p.Sources.ToDictionary(s => remote + sep + string.Join(sep, Path.GetRelativePath(open, s.Placed!).Split('/', '\\')), s => (s.Remote.TrackIds, (string?)null));
        if (!await client.ImportTracksAsync(remote, p.Item.ItemId, p.Item.AlbumId, release.Id, files, move: true, p.DownloadId, ct)) return false;
        if (p.Sources.Any(s => File.Exists(s.Placed))) return false;   // Lidarr left some: nothing is deleted
        // its own webhook and history tell of these tracks: they are KnA's, not a new import
        foreach (var a in (await client.ItemAsync(p.Item.ItemId, ct)).Where(a => a.AlbumId == p.Item.AlbumId))
            Store.Of(i.Id, s => { foreach (var f in a.Files) s.Done(Key(f)); });
        Discard(open);
        return true;
    }

    // ---------------------------------------------------------------- folders

    private List<ArrPath> Maps(string instance) => [.. _env.Instances().FirstOrDefault(x => x.Id == instance)?.Paths ?? [], .. Store.Read(d => d.Instances.GetValueOrDefault(instance)?.Learnt.ToList() ?? [])];

    /// <summary>The *arr's file or folder (size -1) on this machine, learning the pair of folders when it is found in a new place.</summary>
    private string? Local(ArrInstance i, string remote, long size)
    {
        var maps = Maps(i.Id);
        var (local, learnt) = ArrPaths.Find(remote, size, maps, _env.Roots(), _env.Allowed);
        if (learnt is not null && !maps.Contains(learnt)) Store.Of(i.Id, s => { s.Learnt.Add(learnt); s.Write(L.T("Folder found by itself: {0} is {1} here", learnt.Remote, learnt.Local)); });
        return local;
    }

    private static string CommonFolder(IReadOnlyList<string> files)
    {
        var dir = Path.GetDirectoryName(files[0])!;
        while (files.Any(f => !f.StartsWith(dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) && Path.GetDirectoryName(dir) is { } up) dir = up;
        return dir;
    }

    private static string CommonRemote(IReadOnlyList<string> files)
    {
        var dir = Parent(files[0]);
        while (dir.Length > 1 && files.Any(f => !f.StartsWith(dir + "/", StringComparison.Ordinal) && !f.StartsWith(dir + "\\", StringComparison.Ordinal))) dir = Parent(dir);
        return dir;
    }

    /// <summary>A hidden folder on the same disk as the originals, so that putting a file in place is a rename.</summary>
    private string MakeWork(string beside, string id)
    {
        var work = Path.Combine(beside, WorkPrefix + id);
        try
        {
            var made = Directory.CreateDirectory(work);
            if (OperatingSystem.IsWindows()) made.Attributes |= FileAttributes.Hidden;
            return work;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ArrLaterException(L.T("KnA may not write in {0}.", beside)); }
    }

    private static void Discard(string? work)
    {
        // only ever a folder KnA made itself
        if (work is null || Path.GetFileName(work) is not { } n || !n.StartsWith(WorkPrefix, StringComparison.Ordinal) && !n.StartsWith("KnA import ", StringComparison.Ordinal)) return;
        try { if (Directory.Exists(work)) Directory.Delete(work, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------------------------------------------------------------- targets

    /// <summary>The settings a rule's target stands for (JobSettings, or MusicSettings for Lidarr); null when it is not in KnA any more.</summary>
    public object? Resolve(ArrKind kind, string? target)
    {
        var name = target?.Split(':', 2) is [_, var n] ? n : "";
        if (kind == ArrKind.Lidarr)
            return target is "copy" ? new MusicSettings { Format = MusicFormat.Copy }
                : target?.StartsWith("music:", StringComparison.Ordinal) == true
                    ? MusicPresets.Destinations(_queue.Settings.MusicPresets).FirstOrDefault(d => d.Id == name)?.Apply(new MusicSettings()) : null;
        JobSettings? s;
        if (string.IsNullOrEmpty(target)) s = _queue.Settings.Defaults;
        else if (target == ArrRules.AnimeTarget) s = PresetStore.AnimeArchive.Settings with { PresetName = PresetStore.AnimeArchive.Name };
        else if (target.StartsWith("preset:", StringComparison.Ordinal)) s = _queue.Presets.Get(name) is { } p ? p.Settings with { PresetName = p.Name } : null;
        else if (target.StartsWith("quick:", StringComparison.Ordinal))
            s = QuickMode.Catalog.Destinations.Any(d => d.Id == name)
                ? QuickMode.Build(new QuickChoice { Destination = name, Split = false }, _queue.Settings.Capabilities, _queue.Settings.Defaults).Settings : null;
        else s = null;
        // a film becomes a film: not images, extracted tracks and the like
        return s is not null && s.Profile is ProfileKind.UniversalMkv or ProfileKind.Streaming or ProfileKind.Professional or ProfileKind.BlurayAac or ProfileKind.BlurayAc3 ? s : null;
    }

    // ---------------------------------------------------------------- on request

    /// <summary>The connection, and whether KnA sees the library's files (a few of them), learning the folders on the way.</summary>
    public async Task<ArrCheck> CheckAsync(ArrInstance i, CancellationToken ct = default)
    {
        var client = Client(i);
        var version = await client.TestAsync(ct);
        var files = (await client.LibraryAsync(ct)).Select(x => x.Files[0]).ToList();
        var some = files.Where((_, n) => n % Math.Max(1, files.Count / 20) == 0).Take(20).ToList();
        var missing = some.Where(f => Local(i, f.Path, f.Size) is null).ToList();
        return new(version, files.Count, some.Count, some.Count - missing.Count, missing.FirstOrDefault()?.Path);
    }

    /// <summary>What the rules (as in <paramref name="i"/>, saved or not) would do with the library now, by the *arr's own data; nothing is changed.</summary>
    public async Task<ArrDryRun> DryRunAsync(ArrInstance i, bool alsoOff, CancellationToken ct = default)
    {
        var library = await Client(i).LibraryAsync(ct);
        var rules = alsoOff ? i.Rules.Select(r => r with { Enabled = true }).ToList() : i.Rules;
        var handled = Store.Read(d => d.Instances.GetValueOrDefault(i.Id)?.Handled.ToHashSet() ?? []);
        var lines = library.Select(item =>
        {
            if (item.Files.All(f => handled.Contains(Key(f)))) return new ArrPreview(item.Title, item.Size, null, false, L.T("already looked after by KnA"));
            if (ArrRules.Decide(rules, item) is not var (rule, why)) return new ArrPreview(item.Title, item.Size, null, false, L.T("no rule applies"));
            var skip = rule.Action == ArrAction.Convert && i.Kind == ArrKind.Lidarr && Resolve(i.Kind, rule.Target) is MusicSettings m ? SkipMusic(item, rule, m) : null;
            return new ArrPreview(item.Title, item.Size, rule.Name, rule.Action == ArrAction.Convert && skip is null, skip ?? why);
        }).ToList();
        return new(library.Count, [.. lines.OrderByDescending(l => l.Convert).ThenByDescending(l => l.Size)],
            [.. lines.Where(l => l.Rule is not null).GroupBy(l => l.Rule!).Select(g => (g.Key, g.Count(), g.Sum(l => l.Size)))]);
    }

    /// <summary>The turned-on rules applied to files already in the library, the largest first, at most <paramref name="max"/>. Returns how many were queued.</summary>
    public async Task<int> ApplyAsync(ArrInstance i, int max, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            var client = Client(i);
            var queued = 0;
            foreach (var item in (await client.LibraryAsync(ct)).OrderByDescending(x => x.Size))
            {
                if (queued >= max) break;
                // by the *arr's data first; a file it has not analysed is analysed here
                var unknown = item.Kind != ArrKind.Lidarr && item.VideoCodec is null;
                if (!unknown && (ArrRules.Decide(i.Rules, item) is not var (rule, _) || rule.Action != ArrAction.Convert)) continue;
                try { if (await ConvertAsync(i, client, item, ct)) queued++; }
                catch (ArrLaterException ex) { Log(i, "✕ " + item.Title + ": " + ex.Message); break; }   // the folder is not there: neither for the others
            }
            return queued;
        }
        finally { _one.Release(); }
    }

    public void Dispose()
    {
        _queue.JobChanged -= OnJobChanged;
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _wake.Dispose();
        _stop.Dispose();
    }
}
