using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

/// <summary>A finished piece of the encoded video; <paramref name="Collected"/>: safe on the client, deleted here.</summary>
public sealed record ResultPiece(int Index, string Name, long Bytes, string Sha256, double Seconds, bool Collected = false);

/// <summary>What the client is told: the pieces so far, and whether they are all there.</summary>
/// <param name="Session">Changes when the encode starts over: pieces of another session never mix with these.</param>
/// <param name="Start">Where the first piece starts on the final timeline (seconds).</param>
public sealed record ResultPiecesView(string Session, double Start, bool Complete, IReadOnlyList<ResultPiece> Pieces);

/// <summary>The encoded pieces a job is finished from on the client computer (see <see cref="QueueJob.Received"/>).</summary>
public sealed record ReceivedVideo(IReadOnlyList<string> Files, double Start, string Folder);

/// <summary>
/// The result of a streamed job sent back while it is written (<see cref="QueueJob.ReturnPieces"/>): for a server
/// without room even for the finished file. The server only encodes the video; every finished piece waits here until
/// the client has it (checked by size and SHA-256), then it is deleted. When too many wait, the reading of the source
/// is held (<see cref="StreamRelay.Hold"/>), so the encoder stops by itself instead of filling the disk. The list of
/// pieces survives a stop and a restart: the encode goes on after the last finished piece, also when the client
/// already took it away.
/// </summary>
public sealed class ResultPieces
{
    /// <summary>Pieces that may wait for the client before the encoder is held.</summary>
    public const int MaxWaiting = 2;
    private const long LowDisk = 512L << 20;

    private sealed record State(string Key, string Session, double Start, bool Complete, List<ResultPiece> Pieces);

    private static readonly ConcurrentDictionary<string, ResultPieces> Known = new();
    private readonly object _lock = new();
    private readonly string _source;
    private State _state;

    public string Folder { get; }
    private string StatePath => Path.Combine(Folder, "pieces.json");

    private ResultPieces(string folder, string source)
    {
        Folder = folder;
        _source = source;
        _state = Load() ?? new State("", NewSession(), 0, false, []);
    }

    public static string FolderFor(QueueJob job, SettingsStore store) =>
        Path.Combine(WorkFolders.Chunks(job, store), "p-" + job.Id.ToString("N")[..12]);

    public static ResultPieces For(QueueJob job, SettingsStore store)
    {
        var folder = FolderFor(job, store);
        return Known.GetOrAdd(folder, f => new ResultPieces(f, job.SourcePath));
    }

    /// <summary>The job left the queue: its pieces go with it.</summary>
    public static void Forget(QueueJob job, SettingsStore store)
    {
        var folder = FolderFor(job, store);
        if (Known.TryRemove(folder, out _)) StreamRelay.Current?.Hold(job.SourcePath, false);
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Why a job's video can't be sent back in pieces, or null when it can: said before anything starts, never an
    /// encode that ends with something missing.
    /// </summary>
    public static string? Blocker(JobSettings s, JobEdit? edit = null, IReadOnlyCollection<EncoderBackend>? rigaya = null, Tools.FfmpegCapabilities? caps = null)
    {
        var p = s.ProfileDefinition;
        if (!p.EncodesVideo || p.IsImages) return L.T("the profile \"{0}\" does not encode a video", p.Name);
        if (RigayaEncoders.Wanted(s, rigaya, caps))
            return L.T("{0} writes the video in one file (choose FFmpeg as the encoder program to send it back in pieces)", RigayaEncoders.DisplayName(s.Backend));
        if (edit?.IsMultiSegment == true) return L.T("several cut segments are joined into one file");
        if (edit?.Tracks?.Any(t => t is { Include: true, Kind: "video", CopyVideo: true }) == true) return L.T("the video is copied, not encoded");
        return null;
    }

    private static string NewSession() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// The encode starts or goes on: pieces of the same job, settings and source are kept, anything else is dropped.
    /// <paramref name="sequential"/>: the pieces follow each other (one encoder), so nothing after a lost one counts.
    /// </summary>
    public void Begin(string key, double start, bool sequential)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Folder);
            var kept = _state.Pieces.OrderBy(p => p.Index).ToList();
            bool same = _state.Key == key && Math.Abs(_state.Start - start) < 0.0005;
            if (same && sequential)
            {
                int whole = kept.TakeWhile((p, i) => p.Index == i && Present(p)).Count();
                same = kept.Skip(whole).All(p => !p.Collected);   // the client holds later ones: they can't be replaced
                kept = kept.Take(whole).ToList();
            }
            else if (same) kept = kept.Where(Present).ToList();
            _state = same ? _state with { Pieces = kept, Complete = false } : new State(key, NewSession(), start, false, []);
            foreach (var f in Directory.GetFiles(Folder))
                if (f != StatePath && _state.Pieces.All(p => p.Name != Path.GetFileName(f))) TryDelete(f);
            Save();
            UpdateHold();
        }
    }

    private bool Present(ResultPiece p) =>
        p.Collected || (new FileInfo(Path.Combine(Folder, p.Name)) is { Exists: true } f && f.Length == p.Bytes);

    /// <summary>Everything is dropped: the next run encodes from the start (the client lost pieces it had taken).</summary>
    public void Restart()
    {
        lock (_lock)
        {
            foreach (var p in _state.Pieces) TryDelete(Path.Combine(Folder, p.Name));
            _state = new State("", NewSession(), 0, false, []);
            if (Directory.Exists(Folder)) Save();
            UpdateHold();
        }
    }

    public IReadOnlyList<ResultPiece> Pieces { get { lock (_lock) return [.. _state.Pieces.OrderBy(p => p.Index)]; } }
    public bool Has(int index) { lock (_lock) return _state.Pieces.Any(p => p.Index == index); }
    public ResultPiecesView View { get { lock (_lock) return new(_state.Session, _state.Start, _state.Complete, [.. _state.Pieces.OrderBy(p => p.Index)]); } }

    /// <summary>A finished piece joins the ones waiting for the client (its file is moved here).</summary>
    public async Task AddAsync(int index, string file, double seconds, CancellationToken ct = default)
    {
        string sha;
        long bytes;
        await using (var s = File.OpenRead(file))
        {
            bytes = s.Length;
            sha = Convert.ToHexString(await SHA256.HashDataAsync(s, ct));
        }
        lock (_lock)
        {
            var name = $"piece_{index:00000}.mkv";
            File.Move(file, Path.Combine(Folder, name), overwrite: true);
            _state = _state with { Pieces = [.. _state.Pieces.Where(p => p.Index != index), new ResultPiece(index, name, bytes, sha, seconds)] };
            Save();
            UpdateHold();
        }
    }

    /// <summary>All the pieces are written.</summary>
    public void Finish()
    {
        lock (_lock)
        {
            _state = _state with { Complete = true };
            Save();
            StreamRelay.Current?.Hold(_source, false);
        }
    }

    /// <summary>The file of a piece still here, or null.</summary>
    public string? PathOf(int index)
    {
        lock (_lock)
            return _state.Pieces.FirstOrDefault(p => p.Index == index && !p.Collected) is { } p && File.Exists(Path.Combine(Folder, p.Name))
                ? Path.Combine(Folder, p.Name) : null;
    }

    /// <summary>The client has the piece, checked: it is deleted here. False: not a piece of this session.</summary>
    public bool Collected(string session, int index)
    {
        lock (_lock)
        {
            int i = _state.Pieces.FindIndex(p => p.Index == index);
            if (session != _state.Session || i < 0) return false;
            var piece = _state.Pieces[i];
            var list = _state.Pieces.ToList();
            list[i] = piece with { Collected = true };
            _state = _state with { Pieces = list };
            Save();   // before deleting: a crash in between leaves a file too many, never a piece too few
            TryDelete(Path.Combine(Folder, piece.Name));
            UpdateHold();
            return true;
        }
    }

    /// <summary>Holds the source while the client is behind (or the disk is nearly full), lets it go otherwise.</summary>
    private void UpdateHold()
    {
        // Finished: another job may be reading the same source now (equal parts), the hold is its own business.
        if (_state.Complete || StreamRelay.Current is not { } relay) return;
        int waiting = _state.Pieces.Count(p => !p.Collected);
        relay.Hold(_source, waiting >= MaxWaiting || (waiting > 0 && WorkFolders.FreeSpace(Folder) is >= 0 and < LowDisk));
    }

    private State? Load()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save()
    {
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_state));
        File.Move(tmp, StatePath, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
