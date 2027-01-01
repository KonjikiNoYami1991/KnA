using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Remote;

/// <summary>
/// A KnA server's queue as the desktop app shows it, the same way as this computer's (<see cref="IQueueEngine"/>):
/// the server's jobs mirrored as <see cref="QueueJob"/>s and kept live by its events. Local files are uploaded by
/// themselves (resumable, one at a time, shown in the queue while they go); once uploaded the job belongs to the server,
/// so the laptop may be switched off. Finished results of the files sent from here come back by themselves into the
/// chosen output folder (resumable), then the server forgets them — also at the next connection.
/// </summary>
public sealed class RemoteQueue : IQueueEngine, IAsyncDisposable
{
    /// <summary>What this computer remembers of a job it sent (remote-jobs.json in the data folder).</summary>
    private sealed record Tracked(string Server, string LocalSource, string OutputFolder, string? LocalResult = null, bool InPlace = false,
        string? Stream = null, int Block = StreamRelay.DefaultBlock, bool Pieces = false);
    /// <summary>A local file waiting to be (or being) uploaded; Start: the queue was started, so the server encodes it as soon as it has it.</summary>
    private sealed record Pending(Guid LocalId, string Server, string LocalSource, string OutputFolder, JobSettings Settings, string? UploadId, bool Start = false);
    /// <summary>A music album of this computer waiting to be sent (not kept across restarts: dropped again, the server resumes its uploads).</summary>
    private sealed record AlbumUpload(Guid LocalId, string Root, IReadOnlyList<string> Files, Music.MusicSettings Settings, string OutputFolder,
        IReadOnlyDictionary<string, List<int>>? Picked = null, bool Start = false);
    private sealed record StateFile(Dictionary<Guid, Tracked> Jobs, List<Pending> Uploads);

    private readonly KnaClient _client;
    private readonly string _statePath;
    private readonly string _server;
    private readonly object _lock = new();
    private readonly List<QueueJob> _jobs = [];           // server order, then uploads, then results already home
    private readonly Dictionary<Guid, Tracked> _tracked = [];
    private readonly List<Pending> _pending = [];
    private readonly List<AlbumUpload> _albums = [];     // music albums of this computer waiting to be (or being) sent
    private readonly Dictionary<Guid, Dictionary<string, string>> _albumSent = [];   // album → its files already on the server
    private readonly HashSet<Guid> _downloading = [];
    private readonly HashSet<Guid> _home = [];          // results already back: local, finished jobs
    private readonly CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _uploadGate = new(1), _downloadGate = new(1), _albumGate = new(1);
    private Task? _listener;
    private Guid? _current;
    private readonly Dictionary<string, StreamSender> _senders = [];   // sources the server reads from here
    private IDisposable? _awake;
    private readonly HashSet<Guid> _receiving = [];     // jobs whose video is coming back in pieces
    private readonly SemaphoreSlim _finishGate = new(1);

    public event Action<QueueJob>? JobChanged;
    public event Action<Guid>? JobRemoved;
    public event Action? QueueChanged;
    /// <summary>Something the person should know (a refused operation, a lost connection, a result back home).</summary>
    public event Action<string, bool>? Notice;
    /// <summary>For a system notification (title, text, warning): results home, results the server deleted unclaimed.</summary>
    public event Action<string, string, bool>? Notify;

    public KnaClient Client => _client;
    public ServerInfo? Server { get; private set; }
    public Tools.FfmpegCapabilities? Capabilities { get; private set; }
    public bool Connected { get; private set; }
    /// <summary>The account is one of the server's administrators (it may change the server's settings, e.g. the outbox).</summary>
    public bool IsAdmin { get; private set; }
    /// <summary>The account's outbox on the server as last read (policy and waiting results; Settings → KnA server).</summary>
    public OutboxView? Outbox { get; private set; }
    public bool IsRunning => ServerRunning || StartsWhenSent;
    /// <summary>The server's own queue is running.</summary>
    public bool ServerRunning { get; private set; }
    /// <summary>Start was asked while files were still on their way: the server starts when each has arrived.</summary>
    public bool StartsWhenSent
    {
        get
        {
            lock (_lock)
                return _pending.Any(p => p.Start && p.Server == _server && Going(p.LocalId)) || _albums.Any(a => a.Start && Going(a.LocalId));
        }
    }
    private bool Going(Guid localId) => _jobs.Any(j => j.Id == localId && j.Status != JobStatus.Error);
    public bool IsPaused { get; private set; }
    /// <summary>The server is encoding another account's file.</summary>
    public bool BusyWithOthers { get; private set; }
    public QueueJob? CurrentJob { get { lock (_lock) return _current is { } c ? _jobs.FirstOrDefault(j => j.Id == c) : null; } }
    public IReadOnlyList<QueueJob> Jobs { get { lock (_lock) return [.. _jobs]; } }

    /// <summary>How files of this computer reach the server (Settings → KnA server; Automatic: by the server's room).</summary>
    public TransferMode Transfer { get; set; } = TransferMode.Automatic;

    /// <summary>
    /// Makes the file on this computer from the video a server without room sent back in pieces
    /// (<see cref="QueueService.FinishReceivedAsync"/>); null: this computer can't, and such a file stays here.
    /// </summary>
    public Func<QueueJob, Action<QueueJob>, CancellationToken, Task>? Finish { get; set; }

    /// <summary>Files the server is reading from this computer now (streaming mode): it must stay on and connected.</summary>
    public int Streaming { get { lock (_lock) return _senders.Count; } }

    /// <summary>Files of this computer the server reads in place (a shared NAS folder): not uploaded.</summary>
    public ServerPaths Paths { get; }

    public RemoteQueue(KnaClient client, string dataDirectory, ServerPaths? paths = null)
    {
        _client = client;
        Paths = paths ?? new ServerPaths(client, dataDirectory);
        _server = client.BaseUri.ToString();
        _statePath = Path.Combine(dataDirectory, "remote-jobs.json");
        Load();
    }

    // ------------------------------------------------------------------ connection

    /// <summary>Checks the server and the account, mirrors the queue and starts listening; resumes uploads and downloads.</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        Server = await _client.VersionAsync(ct);
        IsAdmin = (await _client.SignInAsync(ct)).IsAdmin;
        await SyncAsync(ct);
        Connected = true;
        _listener = Task.Run(ListenLoopAsync);
        lock (_lock)
            foreach (var p in _pending.Where(p => p.Server == _server))
                _jobs.Add(Placeholder(p));
        foreach (var j in Jobs) JobChanged?.Invoke(j);
        QueueChanged?.Invoke();
        _ = Task.Run(UploadLoopAsync);
        _ = Task.Run(CollectFinishedAsync);
        ResumeStreams();
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        // Only what was known before asking can be missing from the answer: a file sent meanwhile is newer than it.
        HashSet<Guid> listed, sent;
        lock (_lock) { listed = [.. _jobs.Select(j => j.Id)]; sent = [.. _tracked.Keys]; }
        var st = await _client.StateAsync(ct);
        Capabilities = st.Settings?.Capabilities;
        var seen = st.Jobs.Select(j => j.Id).ToHashSet();
        List<Guid> gone;
        lock (_lock)
        {
            gone = _jobs.Where(IsServerJob).Select(j => j.Id).Where(id => listed.Contains(id) && !seen.Contains(id)).ToList();
            _jobs.RemoveAll(j => gone.Contains(j.Id));
        }
        foreach (var id in gone) JobRemoved?.Invoke(id);
        foreach (var dto in st.Jobs) Apply(dto);
        ApplyQueue(st.Queue, st.Jobs.Select(j => j.Id).ToList());
        // Jobs sent from here that the server no longer has (removed in the web page, or deleted by the outbox after
        // waiting too long): forgotten — the second kind said plainly, never a result that silently doesn't come.
        List<(Guid Id, Tracked T)> lost;
        lock (_lock) lost = _tracked.Where(t => t.Value.Server == _server && sent.Contains(t.Key) && !seen.Contains(t.Key)).Select(t => (t.Key, t.Value)).ToList();
        await RefreshOutboxAsync(ct);
        var told = new List<Guid>();
        foreach (var (id, t) in lost)
        {
            if (Outbox?.Expired.FirstOrDefault(e => e.Id == id) is { } e && t.LocalResult is null)
            {
                var text = L.T("The result of {0} was deleted on the server before it could come back: {1}. Encode it again.", Path.GetFileName(t.LocalSource), e.Text());
                Notice?.Invoke(text, true);
                Notify?.Invoke(L.T("A result was not kept"), text, true);
                told.Add(id);
            }
            lock (_lock) _tracked.Remove(id);
        }
        Save();
        if (told.Count > 0)
        {
            try { await _client.AcknowledgeOutboxAsync(told, ct); }
            catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException) { }
        }
    }

    /// <summary>Reads the account's outbox again (an older server without one: nothing).</summary>
    public async Task<OutboxView?> RefreshOutboxAsync(CancellationToken ct = default)
    {
        try { Outbox = await _client.OutboxAsync(ct); }
        catch (RemoteException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { Outbox = null; }
        catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException or JsonException) { }
        return Outbox;
    }

    private bool IsServerJob(QueueJob j) => !_home.Contains(j.Id) && !_pending.Any(p => p.LocalId == j.Id) && !_albums.Any(a => a.LocalId == j.Id);

    private async Task ListenLoopAsync()
    {
        int failures = 0;
        while (!_life.IsCancellationRequested)
        {
            try
            {
                // The state is read once the events are open: what happened in between is never missed.
                await _client.ListenAsync(OnEvent, _life.Token, onOpen: async () =>
                {
                    await SyncAsync(_life.Token);
                    failures = 0;
                    if (Connected) return;
                    Connected = true;
                    Notice?.Invoke(L.T("Connected again to the KnA server."), false);
                    QueueChanged?.Invoke();
                    _ = Task.Run(UploadLoopAsync);   // files added while the server was away
                    _ = Task.Run(AlbumLoopAsync);
                });
            }
            catch (OperationCanceledException) when (_life.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or OperationCanceledException or JsonException)
            {
                if (Connected && ++failures >= 2)
                {
                    Connected = false;
                    Notice?.Invoke(L.T("The connection to the KnA server was lost: {0} — retrying by itself.", ex.Message), true);
                    QueueChanged?.Invoke();
                }
                if (failures == 0) failures = 1;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Max(1, failures))), _life.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void OnEvent(string type, JsonElement payload)
    {
        switch (type)
        {
            case "job":
                Apply(payload.Deserialize<RemoteJob>(SettingsStore.Json)!);
                break;
            case "removed":
                var id = payload.GetProperty("id").GetGuid();
                bool had;
                lock (_lock) had = _jobs.RemoveAll(j => j.Id == id && IsServerJob(j)) > 0;
                if (had) JobRemoved?.Invoke(id);
                break;
            case "queue":
                ApplyQueue(payload.GetProperty("queue").Deserialize<RemoteQueueState>(SettingsStore.Json)!,
                    payload.GetProperty("order").EnumerateArray().Select(x => x.GetGuid()).ToList());
                break;
        }
    }

    private void Apply(RemoteJob dto)
    {
        QueueJob job;
        lock (_lock)
        {
            if (_home.Contains(dto.Id)) return;   // back here already; the server is forgetting it
            job = _jobs.FirstOrDefault(j => j.Id == dto.Id) ?? new QueueJob { Id = dto.Id, SourcePath = dto.SourcePath };
            if (!_jobs.Contains(job)) _jobs.Insert(_jobs.Count(IsServerJob), job);
        }
        // Stopped on the server (its web page): what is still on its way does not start it again.
        if (dto.Status == JobStatus.Stopped && job.Status is JobStatus.Running or JobStatus.Paused) StartSent(false);
        TrackCopy(dto);
        bool finishing;
        lock (_lock) finishing = _finishing.Contains(dto.Id);
        if (!finishing)   // made here now: the server's side has nothing more to show
        {
            Mirror(job, dto);
            JobChanged?.Invoke(job);
        }
        if (dto.Stream is not null) UpdateAwake();
        if (dto.ReturnPieces)
        {
            Receive(dto.Id);
            return;
        }
        if (dto.Status is JobStatus.Done or JobStatus.Warning && dto.OutputPath is not null && _tracked.ContainsKey(dto.Id))
            _ = Task.Run(() => BringHomeAsync(dto.Id, dto.OutputPath));
    }

    /// <summary>
    /// A streamed file the server cut into several jobs (quick mode's equal parts, cut segments): each part's result
    /// comes back like the first one's.
    /// </summary>
    private void TrackCopy(RemoteJob dto)
    {
        if (dto.Stream is not { } st) return;
        lock (_lock)
        {
            if (_tracked.ContainsKey(dto.Id) || _tracked.Values.FirstOrDefault(t => t.Stream == st.Id && t.Server == _server) is not { } first) return;
            _tracked[dto.Id] = first with { LocalResult = null };
        }
        Save();
    }

    /// <summary>The server's view of a job written into a local mirror.</summary>
    internal static void Mirror(QueueJob job, RemoteJob dto)
    {
        job.Settings = dto.Settings;
        job.Edit = dto.Edit;
        job.Status = dto.Status;
        job.Message = dto.Message;
        job.Causes = [];
        job.ExplainedAs(dto.Explanation);
        job.Stage = dto.Stage;
        job.OutputPath = dto.OutputPath;
        job.ProbeError = dto.ProbeError;
        job.Issues = dto.Issues ?? [];
        if (dto.Music is { } m)
            job.Music = new Music.MusicJob
            {
                Root = m.Root, Settings = m.Settings, OutputRoot = m.OutputRoot,
                Tracks = m.Tracks.Select(t => new Music.MusicTrack
                {
                    Source = m.Root.TrimEnd('/', '\\') + "/" + t.Name, Relative = t.Name, Status = t.Status, Percent = t.Percent,
                    Message = t.Message, Summary = t.Summary, DurationSeconds = t.Duration, Output = t.Output, Origin = t.Origin,
                }).ToList(),
            };
        // Computed first, set once: the same job may be mirrored by an event and a sync at the same time.
        var summary = dto.MediaSummary ?? (dto.ProbeError is null ? L.T("Analysing…") : null);
        if (dto.Stream is { } st && dto.Status is not (JobStatus.Done or JobStatus.Warning))
            summary = StreamText(st) + (summary is { } ms ? " · " + ms : "");
        job.RemoteSummary = summary;
        job.StagePercent = dto.Encoding ? null : dto.StagePercent ?? (dto.Indeterminate ? null : dto.Percent > 0 ? dto.Percent : null);
        job.Progress = dto.Encoding
            ? new EncodeProgress(TimeSpan.FromSeconds(dto.PositionSeconds), TimeSpan.FromSeconds(dto.DurationSeconds), dto.Fps ?? 0, dto.Speed ?? 0, dto.Size ?? 0, 0, false)
            : null;
        if (dto.ElapsedSeconds is { } e)
        {
            var now = DateTimeOffset.Now;
            job.StartedAt = now - TimeSpan.FromSeconds(e);
            job.FinishedAt = dto.Status is JobStatus.Running or JobStatus.Paused ? null : now;
        }
        else job.StartedAt = job.FinishedAt = null;
    }

    /// <summary>What a streamed source is doing, for the queue's line (desktop; the web UI says the same).</summary>
    internal static string StreamText(StreamState st) =>
        st.Waiting ? L.T("⏸ The server is waiting for the computer that streams this file")
        : st.BytesPerSecond > 0 ? L.T("⇅ Streamed from the client computer ({0}/s)", SizeEstimate.Format((long)st.BytesPerSecond))
        : L.T("⇅ Streamed from the client computer");

    private void ApplyQueue(RemoteQueueState q, List<Guid> order)
    {
        ServerRunning = q.Running;
        IsPaused = q.Paused;
        BusyWithOthers = q.OtherAccount;
        lock (_lock)
        {
            _current = q.CurrentJob;
            var server = _jobs.Where(IsServerJob).ToDictionary(j => j.Id);
            var rest = _jobs.Where(j => !IsServerJob(j)).ToList();
            _jobs.Clear();
            _jobs.AddRange(order.Where(server.ContainsKey).Select(id => server[id]));
            _jobs.AddRange(server.Values.Where(j => !order.Contains(j.Id)));
            _jobs.AddRange(rest);
        }
        QueueChanged?.Invoke();
    }

    // ------------------------------------------------------------------ sending files

    /// <summary>
    /// Local files and folders (videos inside them, by <paramref name="extensions"/>) are uploaded one at a time and
    /// queued on the server with <paramref name="settings"/>; their results come back into <paramref name="outputFolder"/>
    /// (null: next to each source).
    /// </summary>
    public int AddLocalPaths(IEnumerable<string> paths, JobSettings settings, IEnumerable<string> extensions, string? outputFolder)
    {
        var exts = extensions.Select(e => e.ToLowerInvariant()).ToHashSet();
        var files = new List<string>();
        foreach (var raw in paths)
        {
            var path = raw.Trim().Trim('"');
            try
            {
                if (Directory.Exists(path))
                    files.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                        .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()) && !QueueService.IsOwnOutput(f)).Order(StringComparer.OrdinalIgnoreCase));
                else if (File.Exists(path) && MediaExtensions.IsVideo(path)) files.Add(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var added = new List<QueueJob>();
        bool start = IsRunning;   // added to a running queue: encoded with it, also if it ends before the file is there
        lock (_lock)
            foreach (var f in files)
            {
                var p = new Pending(Guid.NewGuid(), _server, f, outputFolder ?? Path.GetDirectoryName(f) ?? ".", settings, null, start);
                _pending.Add(p);
                var job = Placeholder(p);
                _jobs.Add(job);
                added.Add(job);
            }
        Save();
        foreach (var j in added) JobChanged?.Invoke(j);
        if (added.Count > 0) { QueueChanged?.Invoke(); _ = Task.Run(UploadLoopAsync); }
        return added.Count;
    }

    private static QueueJob Placeholder(Pending p) => new()
    {
        Id = p.LocalId, SourcePath = p.LocalSource, Settings = p.Settings, Status = JobStatus.Ready,
        Stage = L.T("Waiting to be uploaded to the server"), RemoteSummary = L.T("On this computer: it is sent to the server first."),
    };

    private async Task UploadLoopAsync()
    {
        if (!await _uploadGate.WaitAsync(0)) return;   // one loop at a time
        try
        {
            while (!_life.IsCancellationRequested && Connected)
            {
                if (NextUpload() is not { } p) break;
                await UploadOneAsync(p);
            }
        }
        finally { _uploadGate.Release(); }
        // added after the last look and before the gate opened: its own call found the gate closed
        if (!_life.IsCancellationRequested && Connected && NextUpload() is not null) _ = Task.Run(UploadLoopAsync);
    }

    private Pending? NextUpload() { lock (_lock) return _pending.FirstOrDefault(x => x.Server == _server && Going(x.LocalId)); }

    private async Task UploadOneAsync(Pending p)
    {
        var job = Jobs.FirstOrDefault(j => j.Id == p.LocalId);
        if (job is null) return;
        var size = File.Exists(p.LocalSource) ? new FileInfo(p.LocalSource).Length : 0;
        job.Status = JobStatus.Running;
        job.Stage = L.T("Uploading to the server");
        job.StartedAt = DateTimeOffset.Now;
        JobChanged?.Invoke(job);
        var progress = new Progress<long>(sent =>
        {
            job.StagePercent = size > 0 ? sent * 100.0 / size : null;
            JobChanged?.Invoke(job);
        });
        try
        {
            if (!File.Exists(p.LocalSource)) throw new RemoteException(L.T("Not found: {0}", p.LocalSource));
            // The same file in a folder the server reads too (a NAS share): used where it is, nothing to upload.
            if (p.UploadId is null)
            {
                job.Stage = L.T("Looking for it in the server's folders");
                JobChanged?.Invoke(job);
                if (await Paths.LocateAsync(p.LocalSource, _life.Token) is { } serverPath)
                {
                    var ids = await _client.AddServerPathsAsync([serverPath], p.Settings, _life.Token, forClient: true, request: p.LocalId);
                    Sent(p, job, ids.FirstOrDefault() is var g && g != Guid.Empty ? g : null, inPlace: true);
                    if (ids.Count > 0 && Jobs.All(j => j.Id != ids[0])) await SyncAsync(_life.Token);
                    return;
                }
                job.Stage = L.T("Uploading to the server");
                JobChanged?.Invoke(job);
                // Room for the whole file and its result? Otherwise the server reads it from here while it encodes.
                var plan = TransferPlanner.Choose(size, p.Settings, await _client.SpaceAsync(_life.Token), Transfer, canFinish: Finish is not null);
                if (plan.Mode is null) throw new RemoteException(L.T("{0} can't go to the server: {1}.", Path.GetFileName(p.LocalSource), plan.Why));
                if (plan.Mode == TransferMode.Stream)
                {
                    await StartStreamingAsync(p, job, size, plan);
                    return;
                }
            }
            var id = await _client.UploadAsync(p.LocalSource, p.Settings, uploadId =>
            {
                lock (_lock) { var i = _pending.FindIndex(x => x.LocalId == p.LocalId); if (i >= 0) _pending[i] = p = _pending[i] with { UploadId = uploadId }; }
                Save();
            }, p.UploadId, progress, _life.Token);
            Sent(p, job, id, inPlace: false);
            if (id is null) Notice?.Invoke(L.T("{0} was uploaded but the server did not queue it (not a video it can read?).", Path.GetFileName(p.LocalSource)), true);
            else if (Jobs.All(j => j.Id != id)) await SyncAsync(_life.Token);   // the event may come after
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or UnauthorizedAccessException or JsonException)
        {
            job.Status = JobStatus.Error;
            job.Stage = null;
            job.Message = L.T("Upload failed: {0} — Retry sends it again from where it stopped.", ex.Message);
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>The file is the server's job now: the placeholder goes, the job is remembered for its result.</summary>
    private void Sent(Pending p, QueueJob placeholder, Guid? id, bool inPlace, string? stream = null, int block = StreamRelay.DefaultBlock, bool pieces = false)
    {
        bool start;
        lock (_lock)
        {
            start = id is not null && _pending.Any(x => x.LocalId == p.LocalId && x.Start);
            _pending.RemoveAll(x => x.LocalId == p.LocalId);
            _jobs.Remove(placeholder);
            if (id is { } jid) _tracked[jid] = new Tracked(_server, p.LocalSource, p.OutputFolder, InPlace: inPlace, Stream: stream, Block: block, Pieces: pieces);
        }
        Save();
        JobRemoved?.Invoke(placeholder.Id);
        QueueChanged?.Invoke();
        if (start) Fire(() => _client.StartAsync());
        if (id is not null) _ = Task.Run(CollectFinishedAsync);   // a short file, or one sent before KnA was closed, may be done already
    }

    // ------------------------------------------------------------------ music albums

    /// <summary>
    /// Music of this computer (files and folders; audio inside them): one job per album. An album whose files the server
    /// also reads (a shared NAS folder) is converted where it is; otherwise its tracks (and its cover images) are
    /// uploaded into a folder of their own and the converted album comes back into <paramref name="outputFolder"/>
    /// (null: next to the album).
    /// </summary>
    public int AddLocalMusic(IEnumerable<string> paths, Music.MusicSettings settings, string? outputFolder, IReadOnlyDictionary<string, List<int>>? picked = null)
    {
        var added = new List<QueueJob>();
        bool start = IsRunning;
        lock (_lock)
            foreach (var (root, found) in Music.MusicLibrary.Albums(paths))
            {
                var music = Music.MusicLibrary.Create(root, found, settings with { OutputFolder = null });
                Music.MusicLibrary.KeepPicked(music, picked);
                // a CUE sheet sent alone: the images it cuts go with it
                var files = found.Concat(music.Tracks.Where(t => t.Cue is not null).Select(t => t.Source).Where(f => !found.Contains(f) && File.Exists(f)).Distinct()).ToList();
                var a = new AlbumUpload(Guid.NewGuid(), root, files, music.Settings, outputFolder ?? Path.GetDirectoryName(root) ?? root, picked, start);
                _albums.Add(a);
                var job = new QueueJob
                {
                    Id = a.LocalId, SourcePath = root, Music = music, Status = JobStatus.Ready,
                    Stage = L.T("Waiting to be uploaded to the server"), RemoteSummary = L.T("On this computer: it is sent to the server first."),
                };
                _jobs.Add(job);
                added.Add(job);
            }
        foreach (var j in added) JobChanged?.Invoke(j);
        if (added.Count > 0) { QueueChanged?.Invoke(); _ = Task.Run(AlbumLoopAsync); }
        return added.Count;
    }

    /// <summary>
    /// Items of a Subsonic library of the server's account, converted by the server (it reads the library itself, with
    /// the password it keeps); the results come back into <paramref name="outputFolder"/> of this computer, except those
    /// only written back into the library. Returns how many albums were queued.
    /// </summary>
    public async Task<int> ConvertSubsonicAsync(string account, string kind, IReadOnlyList<string> ids, Music.MusicSettings settings,
        Music.SubsonicDelivery delivery, string outputFolder, CancellationToken ct = default)
    {
        var r = await _client.ConvertSubsonicAsync(account, kind, ids, settings with { OutputFolder = null }, delivery, ct);
        lock (_lock) foreach (var j in r.Home ?? []) _tracked[j.Id] = new Tracked(_server, j.Name, outputFolder, InPlace: false);
        Save();
        // queued already: a server lost right now tells the rest when it is back
        try { await SyncAsync(_life.Token); }
        catch (Exception ex) when (ex is RemoteException or OperationCanceledException) { return r.Added; }
        _ = Task.Run(CollectFinishedAsync);   // one that was done before it was known here
        return r.Added;
    }

    private async Task AlbumLoopAsync()
    {
        if (!await _albumGate.WaitAsync(0)) return;
        try
        {
            while (!_life.IsCancellationRequested && Connected)
            {
                if (NextAlbum() is not { } a) break;
                await SendAlbumAsync(a);
            }
        }
        finally { _albumGate.Release(); }
        if (!_life.IsCancellationRequested && Connected && NextAlbum() is not null) _ = Task.Run(AlbumLoopAsync);   // as in UploadLoopAsync
    }

    private AlbumUpload? NextAlbum() { lock (_lock) return _albums.FirstOrDefault(x => Going(x.LocalId)); }

    private async Task SendAlbumAsync(AlbumUpload a)
    {
        var job = Jobs.FirstOrDefault(j => j.Id == a.LocalId);
        if (job?.Music is not { } music) return;
        job.Status = JobStatus.Running;
        job.StartedAt = DateTimeOffset.Now;
        job.Stage = L.T("Looking for it in the server's folders");
        JobChanged?.Invoke(job);
        try
        {
            // Every track in a folder the server reads too: converted where it is, nothing to upload.
            var located = new List<string>();
            foreach (var f in a.Files)
            {
                if (await Paths.LocateAsync(f, _life.Token) is not { } sp) break;
                located.Add(sp);
            }
            bool inPlace = located.Count == a.Files.Count;
            var serverPaths = located;
            var picked = new Dictionary<string, List<int>>();
            void Pick(string local, string server) { if (a.Picked?.GetValueOrDefault(local) is { } numbers) picked[server] = numbers; }
            if (inPlace) for (int i = 0; i < located.Count; i++) Pick(a.Files[i], located[i]);
            var settings = a.Settings;
            if (!inPlace)
            {
                var uploadDir = await _client.UploadFolderAsync(_life.Token);
                var sep = uploadDir.Contains('\\') && !uploadDir.Contains('/') ? '\\' : '/';
                string Join(params string[] parts) => string.Join(sep, parts.Select((p, i) => i == 0 ? p.TrimEnd('/', '\\') : p.Trim('/', '\\')).Where(p => p.Length > 0));
                var name = Path.GetFileName(a.Root.TrimEnd(Path.DirectorySeparatorChar, '/'));
                var batch = Join(uploadDir, "kna-music-" + a.LocalId.ToString("N")[..12]);   // the same folder on a retry
                var albumDir = Join(batch, name);
                // With a name template the tracks go into a folder of their own, which is what comes back.
                if (!string.IsNullOrWhiteSpace(settings.NameTemplate))
                    settings = settings with { OutputFolder = Join(batch, $"{name} [{Music.MusicFormats.Name(settings.Format)}]") };
                var files = a.Files.Concat(CoverImages(a.Root, a.Files)).ToList();
                long total = files.Sum(f => File.Exists(f) ? new FileInfo(f).Length : 0), sent = 0;
                serverPaths = [];
                job.Stage = L.T("Uploading to the server");
                JobChanged?.Invoke(job);
                Dictionary<string, string> done;
                lock (_lock) if (!_albumSent.TryGetValue(a.LocalId, out done!)) _albumSent[a.LocalId] = done = [];
                foreach (var f in files)
                {
                    if (!File.Exists(f)) throw new RemoteException(L.T("Not found: {0}", f));
                    var rel = Path.GetRelativePath(a.Root, f);
                    var dir = Path.GetDirectoryName(rel);
                    if (!done.TryGetValue(f, out var path))
                        done[f] = path = await _client.UploadFileAsync(f, _life.Token, string.IsNullOrEmpty(dir) ? albumDir : Join([albumDir, .. dir.Split(Path.DirectorySeparatorChar)]));
                    if (Music.MusicLibrary.IsSource(f))
                    {
                        serverPaths.Add(path);
                        Pick(f, path);
                        if (music.Tracks.FirstOrDefault(t => t.Source == f) is { } t) { t.Percent = 0; t.Message = L.T("Uploaded"); }
                    }
                    sent += new FileInfo(f).Length;
                    job.StagePercent = total > 0 ? sent * 100.0 / total : null;
                    JobChanged?.Invoke(job);
                }
            }
            var ids = await _client.AddMusicAsync(serverPaths, settings, _life.Token, picked: picked.Count > 0 ? picked : null, request: a.LocalId);
            bool start;
            lock (_lock)
            {
                start = ids.Count > 0 && _albums.Any(x => x.LocalId == a.LocalId && x.Start);
                _albums.RemoveAll(x => x.LocalId == a.LocalId);
                _albumSent.Remove(a.LocalId);
                _jobs.Remove(job);
                foreach (var id in ids) _tracked[id] = new Tracked(_server, a.Root, a.OutputFolder, InPlace: inPlace);
            }
            Save();
            JobRemoved?.Invoke(job.Id);
            QueueChanged?.Invoke();
            if (start) Fire(() => _client.StartAsync());
            _ = Task.Run(CollectFinishedAsync);   // a short album may be done already
            if (ids.Count == 0) Notice?.Invoke(L.T("{0} was uploaded but the server did not queue it (no music it can read?).", Path.GetFileName(a.Root)), true);
            else if (ids.Any(id => Jobs.All(j => j.Id != id))) await SyncAsync(_life.Token);
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or UnauthorizedAccessException or JsonException)
        {
            job.Status = JobStatus.Error;
            job.Stage = null;
            job.Message = L.T("Upload failed: {0} — Retry sends it again from where it stopped.", ex.Message);
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>The album's images (cover.jpg, folder.png… in its folder and its disc folders): the server copies them next to the tracks.</summary>
    private static IEnumerable<string> CoverImages(string root, IReadOnlyList<string> tracks)
    {
        string[] exts = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"];
        var dirs = tracks.Select(Path.GetDirectoryName).OfType<string>().Append(root).Distinct();
        foreach (var d in dirs)
        {
            IEnumerable<string> images;
            try { images = Directory.EnumerateFiles(d).Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var i in images) yield return i;
        }
    }

    // ------------------------------------------------------------------ streaming mode

    /// <summary>
    /// The server has no room for the file: it reads it from here while it encodes (it keeps only the result). The
    /// bandwidth is measured first and the expected reading time said, with the reminder to keep this computer on.
    /// </summary>
    private async Task StartStreamingAsync(Pending p, QueueJob job, long size, TransferPlan plan)
    {
        job.Stage = L.T("Measuring the connection to the server");
        JobChanged?.Invoke(job);
        var (speed, block) = await _client.SpeedTestAsync(StreamRelay.DefaultBlock, _life.Token);
        var (stream, id, accepted) = await _client.CreateStreamAsync(p.LocalSource, p.Settings, block, _life.Token, plan.Pieces);
        Sent(p, job, id, inPlace: false, stream, accepted, plan.Pieces);
        if (plan.Pieces) Receive(id);
        if (Jobs.All(j => j.Id != id)) await SyncAsync(_life.Token);
        StartSender(stream, p.LocalSource, accepted);
        var text = L.T("{0}: {1}. Measured {2}/s: reading the whole file takes {3} (more if the encode is slower).",
            Path.GetFileName(p.LocalSource), plan.Why, SizeEstimate.Format((long)speed), TransferPlanner.Duration(size, speed));
        Notice?.Invoke(text, false);
        Notify?.Invoke(L.T("Keep this computer on"), text, false);
    }

    private void StartSender(string stream, string localPath, int block)
    {
        StreamSender sender;
        lock (_lock)
        {
            if (_senders.ContainsKey(stream)) return;
            sender = new StreamSender(_client, stream, localPath) { BlockSize = block };
            _senders[stream] = sender;
        }
        sender.Problem += text => Notice?.Invoke(text, true);
        sender.Finished += s => _ = Task.Run(async () =>
        {
            lock (_lock)
            {
                _senders.Remove(s.Stream);
                foreach (var (k, t) in _tracked.Where(t => t.Value.Stream == s.Stream).ToList()) _tracked[k] = t with { Stream = null };
            }
            Save();
            UpdateAwake();
            await s.DisposeAsync();
        });
        sender.Start();
        UpdateAwake();
    }

    /// <summary>Sources the server was reading from here before KnA was closed (or the connection lost): served again.</summary>
    private void ResumeStreams()
    {
        List<Tracked> streams;
        lock (_lock) streams = _tracked.Values.Where(t => t.Server == _server && t.Stream is not null && t.LocalResult is null).ToList();
        foreach (var t in streams)
        {
            if (File.Exists(t.LocalSource)) StartSender(t.Stream!, t.LocalSource, t.Block);
            else Notice?.Invoke(L.T("The server is waiting for {0}, which is no longer on this computer: remove the job or put the file back.", t.LocalSource), true);
        }
    }

    /// <summary>
    /// The computer is kept awake while the server still has to read a file from it (a job not finished yet); a
    /// finished job only waits for its result, which comes back at the next connection.
    /// </summary>
    private void UpdateAwake()
    {
        bool needed;
        lock (_lock)
            needed = _tracked.Any(t => t.Value.Stream is { } st && _senders.ContainsKey(st)
                                       && _jobs.FirstOrDefault(j => j.Id == t.Key) is not { Status: JobStatus.Done or JobStatus.Warning or JobStatus.Error })
                     || _receiving.Any(r => _jobs.FirstOrDefault(j => j.Id == r) is { Status: JobStatus.Done or JobStatus.Warning or JobStatus.Running });
        if (needed && _awake is null)
        {
            _awake = Platform.SleepInhibitor.Acquire(L.T("A KnA server is reading a file from this computer"));
            if (Platform.SleepInhibitor.Unavailable is { } why) Notice?.Invoke(why, true);
        }
        else if (!needed && _awake is { } a)
        {
            _awake = null;
            a.Dispose();
        }
    }

    // ------------------------------------------------------------------ the result in pieces (no room for it on the server)

    private readonly HashSet<Guid> _finishing = [];

    /// <summary>Takes a job's encoded video back while the server writes it, then makes the file here (one task per job).</summary>
    private void Receive(Guid id)
    {
        lock (_lock)
            if (Finish is null || _home.Contains(id) || !_tracked.TryGetValue(id, out var t) || !t.Pieces
                || _finishing.Contains(id) || !_receiving.Add(id)) return;   // in _finishing without a task: it failed here, Retry decides
        _ = Task.Run(async () =>
        {
            try { await ReceiveAsync(id); }
            catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
            catch (ObjectDisposedException) { }
            finally
            {
                lock (_lock) _receiving.Remove(id);
                if (!_life.IsCancellationRequested) UpdateAwake();
            }
        });
    }

    private async Task ReceiveAsync(Guid id)
    {
        Tracked t;
        lock (_lock) t = _tracked[id];
        var name = Path.GetFileName(t.LocalSource);
        var receiver = new PieceReceiver(_client, id, PieceReceiver.FolderFor(t.OutputFolder, id));
        int failures = 0;
        bool restart = false;
        while (true)
        {
            _life.Token.ThrowIfCancellationRequested();
            lock (_lock) if (!_tracked.ContainsKey(id)) { receiver.Clean(); return; }   // removed from the queue
            try
            {
                if (restart) await _client.RestartPiecesAsync(id, _life.Token);
                restart = false;
                // With a local result the file is made already, and only the server had not heard of it.
                if (t.LocalResult is null)
                {
                    var video = await receiver.TakeAsync(_life.Token);
                    failures = 0;
                    if (video is null)
                    {
                        await Task.Delay(PieceReceiver.Interval, _life.Token);
                        continue;
                    }
                    if (await FinishHereAsync(id, t, video, receiver) is not { } local) return;
                    lock (_lock) _tracked[id] = t = t with { LocalResult = local };
                    Save();
                    receiver.Clean();
                }
                ShowHome(id, t.LocalResult!);
                await _client.CollectedAsync(id, _life.Token);
                break;
            }
            catch (PiecesLostException ex)
            {
                Notice?.Invoke(L.T("{0}: {1} The server encodes it again from the start.", name, ex.Message), true);
                restart = true;
            }
            catch (RemoteException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
            {
                if (t.LocalResult is not null) break;
                receiver.Clean();   // the job is gone from the server (removed there): SyncAsync says why
                return;
            }
            catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException
                                           or InvalidOperationException or JsonException && ex is not ObjectDisposedException)
            {
                // Said once: the pieces wait on the server, which holds the encode meanwhile.
                if (++failures == 5) Notice?.Invoke(L.T("The video of {0} can't come back now ({1}): the server waits, KnA keeps trying.", name, ex.Message), true);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * failures)), _life.Token);
            }
        }
        lock (_lock) _tracked.Remove(id);
        Save();
        var done = L.T("{0} is done, made on this computer from the video the server encoded: {1}", name, t.LocalResult);
        Notice?.Invoke(done, false);
        Notify?.Invoke(L.T("The result is home"), done, false);
    }

    /// <summary>The job is a finished one of this computer from now on: the server is about to forget it.</summary>
    private void ShowHome(Guid id, string result)
    {
        QueueJob? job;
        lock (_lock)
        {
            if (!_home.Add(id)) return;
            _finishing.Remove(id);
            job = _jobs.FirstOrDefault(j => j.Id == id);
        }
        if (job is null) return;
        job.OutputPath = result;
        job.Stage = null;
        job.Progress = null;
        // A warning of the file made here (a missing glyph, metadata not added) stays in sight.
        if (job.Status != JobStatus.Warning)
        {
            job.Status = JobStatus.Done;
            job.Message = L.T("Made on this computer: {0}", result);
        }
        JobChanged?.Invoke(job);
    }

    /// <summary>
    /// All the video is here: audio, subtitles, chapters, dynamic HDR and the container are made on this computer from
    /// its own source. Null when it fails: said, with the pieces kept; Retry (or the next connection) tries again.
    /// </summary>
    private async Task<string?> FinishHereAsync(Guid id, Tracked t, ReceivedVideo video, PieceReceiver receiver)
    {
        await _finishGate.WaitAsync(_life.Token);
        try
        {
            if (Jobs.FirstOrDefault(j => j.Id == id) is not { } job) return null;
            lock (_lock) _finishing.Add(id);
            var local = new QueueJob
            {
                SourcePath = t.LocalSource, Settings = job.Settings, Received = video,
                Edit = await receiver.LocalEditAsync(job.Edit, job.SourcePath, t.LocalSource, t.OutputFolder, _life.Token),
            };
            Directory.CreateDirectory(t.OutputFolder);
            await Finish!(local, l =>
            {
                job.Status = l.Status is JobStatus.Ready ? JobStatus.Running : l.Status;
                job.Stage = L.T("On this computer: {0}", l.Stage ?? "");
                job.Progress = l.Progress;
                job.StagePercent = l.StagePercent;
                job.Message = l.Message;
                job.Causes = l.Causes;
                JobChanged?.Invoke(job);
            }, _life.Token);
            _finishLogs[id] = local.Log;
            _life.Token.ThrowIfCancellationRequested();
            if (local.Status is JobStatus.Done or JobStatus.Warning && local.OutputPath is { } path) return path;
            job.Status = JobStatus.Error;
            job.Stage = null;
            job.Progress = null;
            job.Message = L.T("The video is here, but the file could not be made: {0} — Retry makes it again, nothing is encoded twice.", local.Message);
            JobChanged?.Invoke(job);
            Notice?.Invoke(Path.GetFileName(t.LocalSource) + ": " + job.Message, true);
            return null;
        }
        catch { lock (_lock) _finishing.Remove(id); throw; }
        finally { _finishGate.Release(); }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> _finishLogs = new();

    // ------------------------------------------------------------------ results back home

    private async Task CollectFinishedAsync()
    {
        foreach (var j in Jobs.Where(j => !_tracked.GetValueOrDefault(j.Id, NoPieces).Pieces && j.Status is JobStatus.Done or JobStatus.Warning && j.OutputPath is not null && _tracked.ContainsKey(j.Id)))
            await BringHomeAsync(j.Id, j.OutputPath!);
    }

    private static readonly Tracked NoPieces = new("", "", "");

    private async Task BringHomeAsync(Guid id, string serverOutput)
    {
        Tracked? t;
        lock (_lock)
        {
            if (!_tracked.TryGetValue(id, out t) || !_downloading.Add(id)) return;
        }
        await _downloadGate.WaitAsync();
        try
        {
            var job = Jobs.FirstOrDefault(j => j.Id == id);
            if (job is not null)
            {
                job.Stage = L.T("Coming back to this computer");
                JobChanged?.Invoke(job);
            }
            var progress = new Progress<double>(p => { if (job is not null) { job.Stage = L.T("Coming back to this computer: {0:0}%", p); JobChanged?.Invoke(job); } });
            // Downloaded before but not yet forgotten by the server (connection lost in between): not downloaded twice.
            // A file read in place whose result the server wrote into the shared folder, where it should be: nothing to copy.
            var inShare = t.InPlace && Paths.ToLocal(serverOutput) is { } mapped && (File.Exists(mapped) || Directory.Exists(mapped))
                          && IsInside(mapped, t.OutputFolder) ? mapped : null;
            var local = t.LocalResult ?? inShare ?? await _client.DownloadResultAsync(id, serverOutput, t.OutputFolder, progress, _life.Token);
            lock (_lock)
            {
                _tracked[id] = t with { LocalResult = local };
                _home.Add(id);              // kept in the list as a local, finished job
                if (job is not null)
                {
                    job.OutputPath = local;
                    job.Stage = null;
                    job.Message = inShare is not null ? L.T("Written by the server in the shared folder: {0}", local) : L.T("Back on this computer: {0}", local);
                }
            }
            Save();
            if (job is not null) JobChanged?.Invoke(job);
            await _client.CollectedAsync(id, _life.Token);
            lock (_lock) _tracked.Remove(id);
            Save();
            var done = inShare is not null ? L.T("{0} is done, in the shared folder: {1}", Path.GetFileName(t.LocalSource), local)
                : L.T("{0} is back on this computer: {1}", Path.GetFileName(t.LocalSource), local);
            Notice?.Invoke(done, false);
            Notify?.Invoke(L.T("The result is home"), done, false);
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException)
        {
            Notice?.Invoke(L.T("The result of {0} could not come back yet ({1}): it waits on the server and is tried again at the next connection.",
                Path.GetFileName(t.LocalSource), ex.Message), true);
        }
        finally
        {
            lock (_lock) _downloading.Remove(id);
            _downloadGate.Release();
        }
    }

    private static bool IsInside(string path, string folder) =>
        string.Equals(Path.GetFullPath(Path.GetDirectoryName(path.TrimEnd('/', '\\')) ?? ""), Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ operations (IQueueEngine)

    private void Fire(Func<Task> call) => _ = Task.Run(async () =>
    {
        try { await call(); }
        catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException) { Notice?.Invoke(ex.Message, true); }
    });

    private (List<Guid> Server, List<QueueJob> Local) Split(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        lock (_lock)
        {
            var local = _jobs.Where(j => set.Contains(j.Id) && !IsServerJob(j)).ToList();
            return (set.Except(local.Select(j => j.Id)).ToList(), local);
        }
    }

    public void Remove(IEnumerable<Guid> ids)
    {
        var (server, local) = Split(ids);
        foreach (var j in local)
        {
            lock (_lock) { _jobs.Remove(j); _pending.RemoveAll(p => p.LocalId == j.Id); _albums.RemoveAll(a => a.LocalId == j.Id); _albumSent.Remove(j.Id); _home.Remove(j.Id); }
            JobRemoved?.Invoke(j.Id);
        }
        lock (_lock) foreach (var id in server) _tracked.Remove(id);
        Save();
        if (local.Count > 0) QueueChanged?.Invoke();
        if (server.Count > 0) Fire(() => _client.RemoveAsync(server));
    }

    public void Reset(IEnumerable<Guid> ids)
    {
        var (server, local) = Split(ids);
        foreach (var j in local.Where(j => j.Status == JobStatus.Error && _pending.Any(p => p.LocalId == j.Id)))
        {
            j.Status = JobStatus.Ready;
            j.Message = null;
            j.Stage = L.T("Waiting to be uploaded to the server");
            JobChanged?.Invoke(j);
        }
        foreach (var j in local.Where(j => j.Status == JobStatus.Error && _albums.Any(a => a.LocalId == j.Id)))
        {
            j.Status = JobStatus.Ready;
            j.Message = null;
            j.Stage = L.T("Waiting to be uploaded to the server");
            JobChanged?.Invoke(j);
        }
        if (local.Count > 0) { _ = Task.Run(UploadLoopAsync); _ = Task.Run(AlbumLoopAsync); }
        // The video is all here and only the file has to be made again: nothing for the server to do.
        List<Guid> here;
        lock (_lock) { here = server.Where(_finishing.Contains).ToList(); foreach (var id in here) _finishing.Remove(id); }
        foreach (var id in here) Receive(id);
        server = [.. server.Except(here)];
        if (server.Count > 0) Fire(() => _client.ResetAsync(server));
    }

    public void Move(Guid id, int delta) => Fire(() => _client.MoveAsync(id, delta));

    public void UpdateSettings(IEnumerable<Guid> ids, Func<JobSettings, JobSettings> update)
    {
        var (server, local) = Split(ids);
        foreach (var j in local.Where(j => j.Status != JobStatus.Running))
        {
            j.Settings = update(j.Settings);
            lock (_lock) { var i = _pending.FindIndex(p => p.LocalId == j.Id); if (i >= 0) _pending[i] = _pending[i] with { Settings = j.Settings }; }
            JobChanged?.Invoke(j);
        }
        Save();
        foreach (var group in server.Select(id => Jobs.FirstOrDefault(j => j.Id == id)).OfType<QueueJob>().GroupBy(j => update(j.Settings)))
        {
            var g = group.Select(j => j.Id).ToList();
            Fire(() => _client.UpdateSettingsAsync(g, group.Key));
        }
    }

    /// <summary>New music settings for albums: those still on this computer at once, the server's through its API.</summary>
    public void UpdateMusic(IEnumerable<Guid> ids, Music.MusicSettings settings)
    {
        var (server, local) = Split(ids);
        foreach (var j in local.Where(j => j.Music is not null && j.Status != JobStatus.Running))
        {
            lock (_lock) { var i = _albums.FindIndex(a => a.LocalId == j.Id); if (i >= 0) _albums[i] = _albums[i] with { Settings = settings with { OutputFolder = null } }; }
            j.Music!.Settings = settings;
            j.Music.FollowSacdArea();
            JobChanged?.Invoke(j);
        }
        if (server.Count > 0) Fire(() => _client.UpdateMusicAsync(server, settings with { OutputFolder = null }));
    }

    public void RemoveByStatus(params JobStatus[] statuses) => Remove(Jobs.Where(j => statuses.Contains(j.Status)).Select(j => j.Id));

    /// <summary>Starts the server's queue now, and again for each file still on its way when it arrives (an empty queue ends at once).</summary>
    public void Start()
    {
        StartSent(true);
        Fire(() => _client.StartAsync());
    }

    public void Stop()
    {
        StartSent(false);
        Fire(() => _client.StopAsync());
    }

    private void StartSent(bool start)
    {
        lock (_lock)
        {
            for (int i = 0; i < _pending.Count; i++) if (_pending[i].Server == _server) _pending[i] = _pending[i] with { Start = start };
            for (int i = 0; i < _albums.Count; i++) _albums[i] = _albums[i] with { Start = start };
        }
        Save();
        QueueChanged?.Invoke();
    }

    public void Pause() => Fire(() => _client.PauseAsync());
    public void Resume() => Fire(() => _client.ResumeAsync());

    /// <summary>The job's log: the server's, or this computer's note for an upload.</summary>
    public async Task<string> LogAsync(QueueJob job) =>
        _finishLogs.GetValueOrDefault(job.Id) is { } made ? (IsServerJob(job) ? await _client.LogAsync(job.Id) + "\n\n" : "") + made
        : IsServerJob(job) ? await _client.LogAsync(job.Id) : job.Message ?? job.Stage ?? "";

    public async Task<string> CommandAsync(QueueJob job) =>
        IsServerJob(job) ? await _client.CommandAsync(job.Id) : L.T("The command is built by the server once the file is uploaded.");

    /// <summary>A job of the server (not an upload waiting here nor a result already back).</summary>
    public bool OnServer(QueueJob job) { lock (_lock) return IsServerJob(job); }

    // ------------------------------------------------------------------ state file

    private void Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var st = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(_statePath), SettingsStore.Json);
            if (st is null) return;
            foreach (var (k, v) in st.Jobs) _tracked[k] = v;
            _pending.AddRange(st.Uploads);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
    }

    private void Save()
    {
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(new StateFile(new(_tracked), [.. _pending]), SettingsStore.Json);
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _life.Cancel();
        List<StreamSender> senders;
        lock (_lock) { senders = [.. _senders.Values]; _senders.Clear(); }
        foreach (var sd in senders) await sd.DisposeAsync();
        _awake?.Dispose();
        _awake = null;
        if (_listener is { } l) { try { await l; } catch (Exception) { } }
        Save();
        _client.Dispose();
        _life.Dispose();
    }
}
