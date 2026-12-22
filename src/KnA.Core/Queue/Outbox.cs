using System.Text.Json;
using KnA.Core.Localization;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

/// <summary>A result waiting for its desktop app (shown in the web UI and in the desktop app's Settings).</summary>
public sealed record OutboxItem(Guid Id, string Name, string? Output, long Bytes, DateTimeOffset? Finished, DateTimeOffset? Until,
    bool Uploaded, Guid? Owner, string? OwnerName);

/// <summary>
/// A result the server deleted before its desktop app came for it: told to that app at its next connection.
/// <see cref="Reason"/> is the English text with <c>{0}</c> = <see cref="Limit"/>, translated by whoever shows it.
/// </summary>
public sealed record OutboxExpired(Guid Id, string Name, Guid? Owner, string Reason, DateTimeOffset At, int Limit = 0)
{
    public const string TooOld = "it waited on the server more than {0} days";
    public const string OverQuota = "the account's outbox was over its {0} GB";

    /// <summary>The reason in this program's language.</summary>
    public string Text() => L.T(Reason, Limit);
}

/// <summary>An account's outbox: the policy, what waits, and what was deleted unclaimed.</summary>
public sealed record OutboxView(int Days, int QuotaGb, long UsedBytes, IReadOnlyList<OutboxItem> Items, IReadOnlyList<OutboxExpired> Expired)
{
    /// <summary>The policy in one sentence, for Settings.</summary>
    public string Describe() =>
        (Days > 0 ? L.T("Results wait on the server up to {0} days for this computer", Days) : L.T("Results wait on the server until this computer takes them"))
        + (QuotaGb > 0 ? L.T(", up to {0} GB per account (the oldest go first)", QuotaGb) : "") + ". "
        + L.T("Waiting now: {0} ({1}).", Items.Count, $"{UsedBytes / (double)(1L << 30):0.#} GB");
}

/// <summary>
/// The results of the desktop apps in client mode (<see cref="QueueJob.ForClient"/>): once finished they wait on the
/// server until their app takes them home (<c>/api/jobs/{id}/collected</c>). Kept for
/// <see cref="AppSettings.OutboxDays"/> and up to <see cref="AppSettings.OutboxQuotaGb"/> per account: beyond those the
/// oldest are deleted, and the app is told so at its next connection instead of the result vanishing silently.
/// Only what the server holds for a client is ever deleted (the uploaded source and its result); a result written in
/// the server's own folders (a shared NAS folder read in place) stays there, only the job is forgotten.
/// </summary>
public sealed class Outbox : IDisposable
{
    private readonly QueueService _queue;
    private readonly Func<string, bool> _writable;
    private readonly string _uploadsRoot;
    private readonly string _expiredPath;
    private readonly Action<string> _log;
    private readonly object _lock = new();
    // One sweep at a time: the periodic one and the one after a new result may start together.
    private readonly object _sweeping = new();
    private readonly List<OutboxExpired> _expired;
    private readonly Timer _timer;

    /// <summary>Kept so the desktop app hears of it even after weeks switched off.</summary>
    private static readonly TimeSpan RememberExpired = TimeSpan.FromDays(90);

    /// <summary>Jobs removed by the sweep (the server tells the web UI and the desktop apps).</summary>
    public event Action<IReadOnlyList<Guid>>? Removed;

    /// <param name="writable">May KnA delete in this folder (the server's writable media roots).</param>
    /// <param name="log">Lines for the server's log.</param>
    public Outbox(QueueService queue, string uploadsFolder, Func<string, bool> writable, Action<string> log, bool sweepByItself = true)
    {
        _queue = queue;
        _writable = writable;
        _log = log;
        _uploadsRoot = Path.GetFullPath(uploadsFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        _expiredPath = Path.Combine(queue.Store.DataDirectory, "outbox-expired.json");
        _expired = Load();
        _timer = new Timer(_ => Sweep(), null, sweepByItself ? TimeSpan.FromMinutes(1) : Timeout.InfiniteTimeSpan, TimeSpan.FromMinutes(30));
    }

    private AppSettings Settings => _queue.Settings;

    /// <summary>What the server holds only for its client: an uploaded source, or a Subsonic album converted for it.</summary>
    public bool IsUploaded(QueueJob j) =>
        Path.GetFullPath(j.Music?.Subsonic?.ClientFolder ?? j.SourcePath).StartsWith(_uploadsRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Finished and waiting for its desktop app.</summary>
    public static bool Waiting(QueueJob j) => j.ForClient && j.Status is JobStatus.Done or JobStatus.Warning && j.OutputPath is not null;

    /// <summary>When the result is deleted if nobody collects it (null: kept until collected).</summary>
    public DateTimeOffset? Deadline(QueueJob j) =>
        Waiting(j) && Settings.OutboxDays > 0 && Finished(j) is { } f ? f + TimeSpan.FromDays(Settings.OutboxDays) : null;

    private static DateTimeOffset? Finished(QueueJob j)
    {
        if (j.FinishedAt is { } f) return f;
        try
        {
            // Older queues did not keep the time: the result's own date stands in for it.
            if (j.OutputPath is { } o && File.Exists(o)) return File.GetLastWriteTimeUtc(o);
            if (j.OutputPath is { } d && Directory.Exists(d)) return Directory.GetLastWriteTimeUtc(d);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Space the result takes on the server for its client (0 when it lives in the server's own folders).</summary>
    private long Bytes(QueueJob j)
    {
        if (j.OutputPath is not { } o) return 0;
        try
        {
            if (File.Exists(o)) return new FileInfo(o).Length;
            if (Directory.Exists(o)) return new DirectoryInfo(o).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return 0;
    }

    /// <summary>The outbox of the jobs <paramref name="visible"/> (an account's own; administrators: everybody's).</summary>
    public OutboxView View(Func<QueueJob, bool> visible, Func<Guid, string?> ownerName)
    {
        var items = _queue.Jobs.Where(j => Waiting(j) && visible(j)).Select(j =>
        {
            bool up = IsUploaded(j);
            return new OutboxItem(j.Id, j.FileName, j.OutputPath, up ? Bytes(j) : 0, Finished(j), Deadline(j), up, j.Owner,
                j.Owner is { } o ? ownerName(o) : null);
        }).OrderBy(i => i.Finished).ToList();
        List<OutboxExpired> expired;
        lock (_lock) expired = [.. _expired.Where(e => visible(new QueueJob { SourcePath = "", Owner = e.Owner }))];
        return new OutboxView(Settings.OutboxDays, Settings.OutboxQuotaGb, items.Sum(i => i.Bytes), items, expired);
    }

    /// <summary>
    /// The job leaves the server: the job is forgotten, and what the server kept only for its client (the uploaded
    /// source, its result, the externals uploaded with it) is deleted. Files of the server's own folders stay.
    /// </summary>
    public void Forget(QueueJob j, Func<string, bool>? writable = null)
    {
        bool uploaded = IsUploaded(j);
        _queue.Remove([j.Id]);
        if (!uploaded) return;
        try
        {
            // The result is this job's alone; the uploaded source and externals may serve another job (a second encode).
            if (j.OutputPath is { } o && (writable ?? _writable)(Path.GetDirectoryName(o) ?? o) && _queue.Jobs.All(x => x.OutputPath != o))
            {
                if (File.Exists(o)) File.Delete(o);
                else if (Directory.Exists(o)) Directory.Delete(o, recursive: true);
            }
            if (j.OutputPath is { } op) PruneEmpty(Path.GetDirectoryName(op.TrimEnd('/', '\\')));
            if (_queue.Jobs.Any(x => x.SourcePath == j.SourcePath)) return;
            if (File.Exists(j.SourcePath)) File.Delete(j.SourcePath);
            // A music album sent by a client: its folder of uploaded tracks (never the uploads folder itself).
            else if (j.IsMusic && Directory.Exists(j.SourcePath) && Inside(j.SourcePath))
            {
                Directory.Delete(j.SourcePath, recursive: true);
                PruneEmpty(Path.GetDirectoryName(j.SourcePath.TrimEnd('/', '\\')));
            }
            // Subtitles, audio and fonts uploaded for it by the client too.
            foreach (var x in j.Edit.ExternalFiles.Where(x => Path.GetFullPath(x).StartsWith(_uploadsRoot, StringComparison.Ordinal)
                                                              && !_queue.Jobs.Any(o => o.Edit.ExternalFiles.Contains(x))))
                if (File.Exists(x)) File.Delete(x);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Outbox, job {j.Id}: {ex.Message}"); }
    }

    /// <summary>Strictly below the uploads folder.</summary>
    private bool Inside(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        return full.Length > _uploadsRoot.TrimEnd(Path.DirectorySeparatorChar).Length
               && full.StartsWith(_uploadsRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Empty folders left below the uploads folder (an album's batch folder) go too.</summary>
    private void PruneEmpty(string? dir)
    {
        while (dir is not null && Inside(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }
    }

    /// <summary>Deletes what waited too long, then, per account over its quota, the oldest results first.</summary>
    public IReadOnlyList<Guid> Sweep(DateTimeOffset? now = null)
    {
        lock (_sweeping) return SweepOnce(now);
    }

    private List<Guid> SweepOnce(DateTimeOffset? now)
    {
        var at = now ?? DateTimeOffset.Now;
        var removed = new List<(QueueJob Job, string Reason, int Limit)>();
        try
        {
            var waiting = _queue.Jobs.Where(j => Waiting(j) && j != _queue.CurrentJob).ToList();
            foreach (var j in waiting)
                if (Deadline(j) is { } d && d <= at)
                    removed.Add((j, OutboxExpired.TooOld, Settings.OutboxDays));
            if (Settings.OutboxQuotaGb > 0)
            {
                long quota = Settings.OutboxQuotaGb * (1L << 30);
                foreach (var owner in waiting.Except(removed.Select(r => r.Job)).Where(IsUploaded).GroupBy(j => j.Owner))
                {
                    var list = owner.Select(j => (Job: j, Bytes: Bytes(j), Finished: Finished(j) ?? at)).OrderBy(x => x.Finished).ToList();
                    long used = list.Sum(x => x.Bytes);
                    // The newest result always stays, even alone over the quota: deleting it would only waste the encode.
                    foreach (var x in list.SkipLast(1))
                    {
                        if (used <= quota) break;
                        removed.Add((x.Job, OutboxExpired.OverQuota, Settings.OutboxQuotaGb));
                        used -= x.Bytes;
                    }
                }
            }
            foreach (var (j, reason, limit) in removed)
            {
                _log($"Outbox: {j.FileName} deleted, not collected by its desktop app ({string.Format(System.Globalization.CultureInfo.InvariantCulture, reason, limit)})");
                Forget(j);
                lock (_lock) _expired.Add(new OutboxExpired(j.Id, j.FileName, j.Owner, reason, at, limit));
            }
            lock (_lock) _expired.RemoveAll(e => at - e.At > RememberExpired);
            if (removed.Count > 0) Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log($"Outbox sweep: {ex.Message}");
        }
        var ids = removed.Select(r => r.Job.Id).ToList();
        if (ids.Count > 0) Removed?.Invoke(ids);
        return ids;
    }

    /// <summary>The desktop app has heard of these deleted results: no need to tell it again.</summary>
    public void Acknowledge(IEnumerable<Guid> ids, Func<OutboxExpired, bool> mayAcknowledge)
    {
        var set = ids.ToHashSet();
        int n;
        lock (_lock) n = _expired.RemoveAll(e => set.Contains(e.Id) && mayAcknowledge(e));
        if (n > 0) Save();
    }

    private List<OutboxExpired> Load()
    {
        try
        {
            if (File.Exists(_expiredPath))
                return JsonSerializer.Deserialize<List<OutboxExpired>>(File.ReadAllText(_expiredPath), SettingsStore.Json) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        return [];
    }

    private void Save()
    {
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_expired, SettingsStore.Json);
            File.WriteAllText(_expiredPath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _timer.Dispose();
}
