using System.Collections.Concurrent;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Media.Discs;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

public enum WatchAfterSuccess { Keep, MoveToDoneFolder, Delete }

/// <summary>A folder whose new files are queued automatically with a preset.</summary>
public sealed record WatchFolder
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string Path { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>Preset applied to the new files (resolved when they are queued); null = <see cref="Settings"/> or the defaults.</summary>
    public string? Preset { get; init; }
    public JobSettings? Settings { get; init; }
    /// <summary>Where the results go; null = global output folder / next to the source.</summary>
    public string? OutputFolder { get; init; }
    public bool Recursive { get; init; } = true;
    /// <summary>Start the queue when files are added.</summary>
    public bool AutoStart { get; init; } = true;
    /// <summary>Queue the files already there when the folder is added (otherwise only new ones).</summary>
    public bool ImportExisting { get; init; }
    public WatchAfterSuccess AfterSuccess { get; init; } = WatchAfterSuccess.Keep;
    /// <summary>Seconds between two scans.</summary>
    public int IntervalSeconds { get; init; } = 30;
    /// <summary>A file must keep the same size and date for this long (still being copied otherwise).</summary>
    public int SettleSeconds { get; init; } = 20;
}

public sealed record WatchStatus(string Id, DateTimeOffset? LastScan, int Queued, int Waiting, string? Error);

/// <summary>
/// Polls the watch folders (polling works on NAS shares and Docker bind mounts, where change notifications
/// often never arrive). A file is queued once its size and date have been stable for the settle time; the files
/// already seen are remembered in watch-state.json so a restart doesn't queue them again. What is still to be done with
/// a source travels with its jobs in the saved queue (<see cref="QueueJob.Watched"/>): KnA may be closed or cut off at
/// any moment, the next start goes on from there.
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    private readonly QueueService _queue;
    private readonly Timer _timer;
    private readonly object _lock = new();
    private readonly Dictionary<string, (long Size, DateTime Time, DateTime FirstSeen)> _pending = [];
    /// <summary>Sources that could not be moved or deleted (in use, a file of that name there): tried again at the next start.</summary>
    private readonly ConcurrentDictionary<WatchedSource, bool> _refused = new();
    private readonly object _settling = new();
    /// <summary>Files of the previous run may still be waiting: the queue goes on by itself, unless the person had stopped it.</summary>
    private volatile bool _restored = true;
    private readonly Dictionary<string, WatchStatus> _status = [];
    private readonly Dictionary<string, DateTimeOffset> _nextScan = [];
    private HashSet<string> _seen;
    private int _busy;

    public event Action<WatchStatus>? StatusChanged;
    public event Action<IReadOnlyList<QueueJob>>? JobsQueued;

    private string StatePath => System.IO.Path.Combine(_queue.Store.DataDirectory, "watch-state.json");

    public WatchFolderService(QueueService queue)
    {
        _queue = queue;
        _seen = LoadSeen();
        // Their share was not there at this start and the queue let them go: new files again when it is back.
        var lost = queue.Unreachable.OfType<WatchedSource>().ToList();
        foreach (var w in lost) _seen.Remove(Key(w));
        if (lost.Count > 0) SaveSeen();
        _queue.JobChanged += OnJobChanged;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public IReadOnlyList<WatchFolder> Folders => _queue.Settings.WatchFolders;

    public IReadOnlyList<WatchStatus> Status
    {
        get { lock (_lock) return Folders.Select(f => _status.GetValueOrDefault(f.Id) ?? new WatchStatus(f.Id, null, 0, 0, null)).ToList(); }
    }

    /// <summary>Replaces the list (saved in the settings). New folders without "import existing" start from what is there now.</summary>
    public void Save(IReadOnlyList<WatchFolder> folders)
    {
        var old = Folders.Select(f => f.Id).ToHashSet();
        foreach (var f in folders.Where(f => !old.Contains(f.Id) && !f.ImportExisting && Directory.Exists(f.Path)))
            foreach (var file in Candidates(f)) MarkSeen(file);
        _queue.Settings.WatchFolders = [.. folders];
        _queue.SaveSettings();
        lock (_lock) foreach (var f in folders) _nextScan.Remove(f.Id);
        SaveSeen();
    }

    /// <summary>Scans one folder now (ignoring the interval).</summary>
    public void ScanNow(string id)
    {
        lock (_lock) _nextScan.Remove(id);
        Tick();
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            foreach (var f in Folders.Where(f => f.Enabled && f.Path.Length > 0))
            {
                lock (_lock)
                {
                    if (_nextScan.TryGetValue(f.Id, out var when) && when > DateTimeOffset.Now) continue;
                    _nextScan[f.Id] = DateTimeOffset.Now.AddSeconds(Math.Clamp(f.IntervalSeconds, 5, 86400));
                }
                Scan(f);
            }
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private void Scan(WatchFolder f)
    {
        string? error = null;
        int waiting = 0;
        bool found = false;
        var ready = new List<WatchedSource>();
        try
        {
            if (!Directory.Exists(f.Path)) throw new DirectoryNotFoundException(L.T("Folder not found: {0}", f.Path));
            var now = DateTime.UtcNow;
            var queued = _queue.Jobs.Select(j => j.Watched).OfType<WatchedSource>().Select(Key).ToHashSet();
            foreach (var file in Candidates(f))
            {
                var (size, time) = Snapshot(file);
                var source = new WatchedSource(f.Id, file, size, time.Ticks);
                lock (_lock)
                {
                    if (_seen.Contains(Key(source))) continue;
                    // KnA was cut off after queueing it and before remembering it.
                    if (queued.Contains(Key(source))) { found = _seen.Add(Key(source)); continue; }
                    if (!_pending.TryGetValue(file, out var p) || p.Size != size || p.Time != time)
                    {
                        _pending[file] = (size, time, now);
                        waiting++;
                        continue;
                    }
                    if ((now - p.FirstSeen).TotalSeconds < Math.Max(0, f.SettleSeconds) || !CanOpen(file))
                    {
                        waiting++;
                        continue;
                    }
                    _pending.Remove(file);
                }
                ready.Add(source);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }

        var added = new List<QueueJob>();
        if (ready.Count > 0)
        {
            var settings = ResolveSettings(f);
            var edit = f.OutputFolder is { Length: > 0 } of ? new JobEdit { OutputFolder = of } : null;
            foreach (var source in ready)
            {
                lock (_lock) _seen.Add(Key(source));
                added.AddRange(_queue.AddPaths([source.Path], settings, null, edit, watched: source));
            }
            // In this order: cut off in between, the file is in the queue and is recognized there; never seen and not queued.
            _queue.SaveQueue();
            found = true;
        }
        if (found) SaveSeen();
        if (added.Count > 0) JobsQueued?.Invoke(added);
        if (_queue.IsRunning) _restored = false;
        else if (f.AutoStart)
            try
            {
                if (added.Count > 0) { _queue.Start(); _restored = false; }
                // Left waiting by the previous run; what the person stopped stays stopped.
                else if (_restored && !_queue.IsHeld && _queue.Jobs.Any(j => j.Status == JobStatus.Ready && j.Watched?.FolderId == f.Id))
                {
                    _queue.Start(_ => false);
                    _restored = false;
                }
            }
            catch (InvalidOperationException ex) { error = ex.Message; }
        // Finished, but KnA was closed before the source was dealt with, or another job was reading it.
        foreach (var w in _queue.Jobs.Select(j => j.Watched).OfType<WatchedSource>().Where(w => w.FolderId == f.Id).Distinct()) Settle(w);

        WatchStatus status;
        lock (_lock)
        {
            var prev = _status.GetValueOrDefault(f.Id);
            status = new WatchStatus(f.Id, DateTimeOffset.Now, (prev?.Queued ?? 0) + added.Count, waiting, error);
            _status[f.Id] = status;
        }
        StatusChanged?.Invoke(status);
    }

    /// <summary>The folder's preset (by name, at queue time) → its own settings → the defaults.</summary>
    public JobSettings ResolveSettings(WatchFolder f)
    {
        if (f.Preset is { Length: > 0 } name && _queue.Presets.All.FirstOrDefault(p => p.Name == name) is { } preset)
            return preset.Settings with { PresetName = preset.Name };
        return f.Settings ?? _queue.Settings.Defaults;
    }

    /// <summary>Video files (outputs of KnA excluded), .iso images and disc folders.</summary>
    private IEnumerable<string> Candidates(WatchFolder f)
    {
        var exts = _queue.Settings.FolderExtensions.Select(e => e.ToLowerInvariant()).ToHashSet();
        var opt = new EnumerationOptions { RecurseSubdirectories = f.Recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var doneDir = System.IO.Path.Combine(f.Path, DoneFolderName);
        // The results may be kept in the watched folder itself: then only the files KnA wrote are left out, not the folder.
        var results = f.OutputFolder is { Length: > 0 } of && !Within(of, f.Path) ? of : null;
        var own = _queue.Jobs.Where(j => IsOwnResult(f, j)).Select(j => j.OutputPath!).ToList();
        foreach (var file in Directory.EnumerateFiles(f.Path, "*", opt))
        {
            var name = System.IO.Path.GetFileName(file);
            if (name.StartsWith('.') || name.Contains(".kna-upload", StringComparison.Ordinal)) continue;
            if (Within(doneDir, file) || DiscSource.IsInsideDiscStructure(file)) continue;
            if (results is not null && Within(results, file) || own.Any(o => Within(o, file))) continue;
            if (!exts.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant()) || QueueService.IsOwnOutput(file)) continue;
            if (Music.SacdImage.IsSacd(file)) continue;   // a SACD image is music, not a video for the folder's preset
            yield return file;
        }
        foreach (var d in DiscSource.FindDiscs(f.Path, f.Recursive ? 8 : 1).Where(d => !d.IsIso))
            yield return d.Root;
    }

    public const string DoneFolderName = "_done";

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or inside it ("out takes" is not inside "out").</summary>
    private static bool Within(string folder, string path)
    {
        var rel = System.IO.Path.GetRelativePath(folder, path);
        return rel != ".." && !rel.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) && !System.IO.Path.IsPathRooted(rel);
    }

    /// <summary>
    /// The job's result lands in the folder its source came from: taken as a new file it would be converted again, and its
    /// result after it, without end. A name of the user's own does not say that KnA wrote it, the job does.
    /// </summary>
    private static bool IsOwnResult(WatchFolder f, QueueJob j) =>
        j.OutputPath is { Length: > 0 } o && f.Path.Length > 0 && Within(f.Path, o) && Within(f.Path, SourceOf(j));

    private static string SourceOf(QueueJob j) => DiscSource.ParseTitlePath(j.SourcePath)?.Disc.Root ?? j.SourcePath;

    /// <summary>A finished result is remembered: its job may leave the list, or KnA be started again.</summary>
    private void RememberResult(QueueJob job)
    {
        if (!Folders.Any(f => IsOwnResult(f, job))) return;
        try
        {
            if (Directory.Exists(job.OutputPath))
                foreach (var file in Directory.EnumerateFiles(job.OutputPath, "*", SearchOption.AllDirectories)) MarkSeen(file);
            else if (File.Exists(job.OutputPath)) MarkSeen(job.OutputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        SaveSeen();
    }

    private static (long, DateTime) Snapshot(string path)
    {
        if (Directory.Exists(path))
        {
            var files = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            return (files.Sum(x => x.Length), files.Count == 0 ? DateTime.MinValue : files.Max(x => x.LastWriteTimeUtc));
        }
        var fi = new FileInfo(path);
        return (fi.Length, fi.LastWriteTimeUtc);
    }

    /// <summary>On Windows a file still being copied cannot be opened for reading by others.</summary>
    private static bool CanOpen(string path)
    {
        if (Directory.Exists(path)) return true;
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool Finished(QueueJob j) => j.Status is JobStatus.Done or JobStatus.Warning;

    private void OnJobChanged(QueueJob job)
    {
        if (!Finished(job))
        {
            if (job.Watched is { } again) _refused.TryRemove(again, out _);   // converted anew: tried anew
            return;
        }
        RememberResult(job);
        if (job.Watched is { } w) Settle(w);
    }

    /// <summary>
    /// Moves or deletes a source, as its folder says, once every job made from it (titles of a disc, parts of a film) has
    /// finished, nothing else in the queue needs it and the results have been checked. When in doubt the original stays,
    /// and the job says why.
    /// </summary>
    private void Settle(WatchedSource w)
    {
        lock (_settling)
        {
            var all = _queue.Jobs;
            var jobs = all.Where(j => j.Watched == w).ToList();
            if (jobs.Count == 0 || !jobs.All(Finished) || _refused.ContainsKey(w)) return;
            if (Folders.FirstOrDefault(x => x.Id == w.FolderId) is not { } f || f.AfterSuccess == WatchAfterSuccess.Keep)
            {
                Forget(jobs);
                return;
            }
            var path = System.IO.Path.GetFullPath(w.Path);
            if (all.Any(j => j.Watched != w && !Finished(j) && SourceOf(j) == path)) return;   // added by hand too: looked at again at the next scan
            string? note = null, refused = null;
            try
            {
                if (!File.Exists(w.Path) && !Directory.Exists(w.Path))
                {
                    if (Reachable(f)) Forget(jobs);   // gone already; on a share that is away it is looked for again
                    return;
                }
                if (Doubt(w, jobs) is { } doubt) refused = doubt;
                else
                {
                    _queue.SaveQueue();   // "finished" is on disk before the source goes
                    note = PutAway(f, w.Path);
                }
                Forget(jobs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _refused[w] = true;
                refused = ex.Message;
            }
            foreach (var j in jobs)
            {
                j.AppendLog("Watch folder: " + (note ?? "source left where it is: " + refused));
                if (refused is not null && L.T("The original stays in the watch folder: {0}", refused) is var text && j.Message?.Contains(text, StringComparison.Ordinal) != true)
                    j.Message = j.Message is { Length: > 0 } m ? m + " " + text : text;
                _queue.Changed(j);
            }
        }
    }

    private static void Forget(List<QueueJob> jobs) { foreach (var j in jobs) j.Watched = null; }

    private static string PutAway(WatchFolder f, string source)
    {
        if (f.AfterSuccess == WatchAfterSuccess.Delete)
        {
            if (Directory.Exists(source)) Directory.Delete(source, true); else File.Delete(source);
            return "source deleted.";
        }
        var target = System.IO.Path.Combine(f.Path, DoneFolderName, System.IO.Path.GetRelativePath(f.Path, source));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        if (Directory.Exists(source)) Directory.Move(source, target); else File.Move(source, target, overwrite: false);
        return "source moved to " + target;
    }

    /// <summary>Why the original must stay, or null: it is no longer the file that was converted, or a result is missing, empty, too short or without something of it.</summary>
    private string? Doubt(WatchedSource w, List<QueueJob> jobs)
    {
        var (size, time) = Snapshot(w.Path);
        if (size != w.Size || time.Ticks != w.Ticks) return L.T("it changed after it was converted");
        foreach (var j in jobs)
        {
            if (j.LostSomething) return L.T("something of it was lost in the conversion");
            if (j.OutputPath is not { Length: > 0 } made || Within(w.Path, made) || !HasContent(made)) return L.T("its result is missing or empty");
            var p = j.Settings.ProfileDefinition;
            if (p.IsImages || p.IsDemux || p.IsKeyframes) continue;
            // An unreadable stretch of a failing disk or share can end an encode early without an error.
            if (_queue.Tools is not { } tools) return L.T("its result could not be checked");
            try
            {
                var prober = MediaProber.For(tools);
                double Seconds(string file) => Task.Run(() => prober.ProbeAsync(file)).GetAwaiter().GetResult().Duration.TotalSeconds;
                double whole = j.Media?.Duration.TotalSeconds ?? Seconds(j.SourcePath);
                var parts = j.Edit.KeptParts(whole);
                double wanted = parts.Count > 0 ? parts.Sum(x => x.End - x.Start) : whole;
                if (Seconds(made) < wanted - Math.Max(3, wanted * 0.01)) return L.T("its result is shorter than the original");
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                return L.T("its result could not be checked");
            }
        }
        return null;
    }

    private static bool HasContent(string path) =>
        Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Any(x => x.Length > 0) : File.Exists(path) && new FileInfo(path).Length > 0;

    /// <summary>A share that is not mounted leaves no folder, or an empty one.</summary>
    private static bool Reachable(WatchFolder f)
    {
        try { return Directory.Exists(f.Path) && Directory.EnumerateFileSystemEntries(f.Path).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Key(WatchedSource w) => $"{w.Path}|{w.Size}|{w.Ticks}";

    private static string Key(string path)
    {
        var (size, time) = Snapshot(path);
        return $"{path}|{size}|{time.Ticks}";
    }

    private void MarkSeen(string file)
    {
        try { lock (_lock) _seen.Add(Key(file)); } catch (IOException) { }
    }

    private HashSet<string> LoadSeen()
    {
        try
        {
            if (File.Exists(StatePath)) return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(StatePath)) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        return [];
    }

    /// <summary>The path of a "path|size|date" key (a name may hold the separator too).</summary>
    private static string PathOf(string key) =>
        key.LastIndexOf('|') is > 0 and var b && key.LastIndexOf('|', b - 1) is > 0 and var a ? key[..a] : key;

    private void SaveSeen()
    {
        try
        {
            lock (_lock)
            {
                // Forget files that no longer exist so the state does not grow forever; not those of a share that is away
                // now, which would all be converted again when it is back.
                var away = Folders.Where(f => f.Path.Length > 0 && !Reachable(f)).ToList();
                _seen = _seen.Where(k => PathOf(k) is var p && (File.Exists(p) || Directory.Exists(p) || away.Any(f => Within(f.Path, p)))).ToHashSet();
                // replaced only when complete: a file cut short by a crash would queue the whole folder again
                File.WriteAllText(StatePath + ".tmp", JsonSerializer.Serialize(_seen));
                File.Move(StatePath + ".tmp", StatePath, true);
            }
        }
        catch (IOException) { }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _queue.JobChanged -= OnJobChanged;
    }
}
