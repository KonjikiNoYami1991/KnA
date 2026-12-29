using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using KnA.Core.Localization;

namespace KnA.Core.Remote;

/// <summary>A source the server reads from a client computer while it encodes (streaming mode).</summary>
public sealed record StreamInfo(string Id, string Token, string Name, long Size, string Placeholder, Guid? Owner, DateTimeOffset Created, int Block = StreamRelay.DefaultBlock)
{
    public long Blocks => (Size + Block - 1) / Block;
}

/// <summary>
/// Streaming mode of a KnA server (the server has no room for the source): the source stays on the client computer and
/// the server's programs read it as an HTTP URL on the loopback interface, with range requests (seekable: analysis,
/// previews, two passes, chunked encoding, keyframe search, HDR metadata extraction all work as on a file). The relay
/// turns each read into blocks the client is asked for (it polls <see cref="WantsAsync"/> and sends them with
/// <see cref="Put"/>); a few blocks are kept in memory and read ahead, nothing is written to disk.
/// <para>The job's source is a small empty placeholder file in the uploads folder, so every path rule of an uploaded
/// file still holds (output folder, outbox, clean-up); programs started by KnA get the URL instead of the placeholder
/// (<see cref="Processing.ProcessRunner.CreateStartInfo"/>). A dropped connection only stalls the reads: they go on
/// when the client is back (within <see cref="StallTimeout"/>), and the resumable / chunked encoding resumes from the
/// last finished segment if a job had to stop.</para>
/// </summary>
public sealed class StreamRelay : IDisposable
{
    /// <summary>Bytes of one block asked of the client (smaller when a reverse proxy refuses big requests).</summary>
    public const int DefaultBlock = 4 << 20, MinBlock = 256 << 10;
    /// <summary>Bytes asked ahead of the one being read (sequential reading never waits for a round trip).</summary>
    private const int ReadAheadBytes = 24 << 20;
    /// <summary>Bytes kept in memory per source.</summary>
    private const int CacheBytes = 64 << 20;

    /// <summary>The relay of this process (the server's), for the programs started by KnA.</summary>
    public static StreamRelay? Current { get; private set; }

    private readonly ConcurrentDictionary<string, Source> _sources = new();
    private readonly ConcurrentDictionary<string, string> _byPlaceholder = new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _life = new();
    private readonly string? _stateDir;
    private readonly Action<string>? _log;

    /// <summary>How long a read waits for a client that went away before it fails (the job then stops, resumable).</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(Settings.AppEnv.Int("STREAM_WAIT_MIN", 20) is > 0 and var m ? m : 20);

    public int Port { get; }

    /// <param name="stateDirectory">Where the sources are remembered across a restart of the server (null: not kept).</param>
    public StreamRelay(string? stateDirectory = null, Action<string>? log = null, bool makeCurrent = true)
    {
        _stateDir = stateDirectory;
        _log = log;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
        if (makeCurrent) Current = this;
        if (_stateDir is null) return;
        Directory.CreateDirectory(_stateDir);
        foreach (var f in Directory.EnumerateFiles(_stateDir, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<StreamInfo>(File.ReadAllText(f)) is { } s && File.Exists(s.Placeholder)) Add(s, persist: false);
                else File.Delete(f);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------------ sources

    /// <summary>
    /// A new streamed source: its placeholder is created in <paramref name="folder"/> with a name no other file has.
    /// </summary>
    public StreamInfo Create(string name, long size, string folder, Guid? owner, int block = DefaultBlock)
    {
        if (size <= 0) throw new InvalidOperationException(L.T("The file is empty."));
        block = Math.Clamp(block, MinBlock, DefaultBlock);
        Directory.CreateDirectory(folder);
        var safe = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
        if (safe.Trim('.', ' ').Length == 0) safe = "stream.mkv";
        var path = Path.Combine(folder, safe);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(safe)} ({i}){Path.GetExtension(safe)}");
        File.WriteAllBytes(path, []);
        var info = new StreamInfo(Guid.NewGuid().ToString("N")[..16], Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)),
            safe, size, Path.GetFullPath(path), owner, DateTimeOffset.Now, block);
        Add(info, persist: true);
        return info;
    }

    private void Add(StreamInfo info, bool persist)
    {
        _sources[info.Id] = new Source(info);
        _byPlaceholder[info.Placeholder] = info.Id;
        if (persist && _stateDir is not null)
        {
            try { File.WriteAllText(Path.Combine(_stateDir, info.Id + ".json"), JsonSerializer.Serialize(info)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Invoke($"Stream {info.Id}: {ex.Message}"); }
        }
    }

    public StreamInfo? Get(string id) => _sources.TryGetValue(id, out var s) ? s.Info : null;
    public IReadOnlyList<StreamInfo> All => [.. _sources.Values.Select(s => s.Info)];

    /// <summary>The streamed source whose placeholder is <paramref name="path"/>, or null.</summary>
    public StreamInfo? ByPlaceholder(string path)
    {
        if (string.IsNullOrEmpty(path) || _byPlaceholder.IsEmpty) return null;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return _byPlaceholder.TryGetValue(full, out var id) ? Get(id) : null;
    }

    /// <summary>The URL KnA's programs read instead of the placeholder, or null when <paramref name="arg"/> is not one.</summary>
    public string? UrlFor(string arg) =>
        ByPlaceholder(arg) is { } s ? $"http://127.0.0.1:{Port}/s/{s.Id}/{s.Token}/{Uri.EscapeDataString(s.Name)}" : null;

    /// <summary>The placeholder of a streamed source (null: not streamed, by this server).</summary>
    public static bool IsStreamed(string path) => Current?.ByPlaceholder(path) is not null;

    /// <summary>The source is gone (job finished and collected, or removed): reads fail, the placeholder is deleted.</summary>
    public void Drop(string id)
    {
        if (!_sources.TryRemove(id, out var s)) return;
        _byPlaceholder.TryRemove(s.Info.Placeholder, out _);
        s.Fail(new IOException(L.T("The streamed source was closed.")));
        try
        {
            if (File.Exists(s.Info.Placeholder) && new FileInfo(s.Info.Placeholder).Length == 0) File.Delete(s.Info.Placeholder);
            if (_stateDir is not null) File.Delete(Path.Combine(_stateDir, id + ".json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Sources whose placeholder no job uses any more (<paramref name="inUse"/>) are dropped.</summary>
    public void DropUnused(Func<string, bool> inUse)
    {
        foreach (var s in All)
            if (!inUse(s.Placeholder) && DateTimeOffset.Now - s.Created > TimeSpan.FromMinutes(2)) Drop(s.Id);
    }

    /// <summary>
    /// Holds (or lets go) every read of a streamed source: the encoder waits, nothing fails. Used while the client is
    /// behind in taking the encoded pieces back (<see cref="Queue.ResultPieces"/>). No effect on other files.
    /// </summary>
    public void Hold(string placeholder, bool on)
    {
        if (ByPlaceholder(placeholder) is { } st && _sources.TryGetValue(st.Id, out var s)) s.Hold(on);
    }

    /// <summary>
    /// A read of this source failed after <paramref name="since"/> because the client went away: FFmpeg may take it for
    /// the end of the file and finish without an error, so what it wrote is not complete. Null: nothing of the kind.
    /// </summary>
    public static string? StalledSince(string path, DateTimeOffset since) =>
        Current is { } r && r.ByPlaceholder(path) is { } st && r._sources.TryGetValue(st.Id, out var s) && s.StalledAt >= since
            ? StallMessage(r.StallTimeout) : null;

    /// <summary>The client is back after its absence made a job fail: the job can go on.</summary>
    public event Action<StreamInfo>? Returned;

    private static string StallMessage(TimeSpan stall) =>
        L.T("The computer that streams the source stopped sending it (switched off or disconnected for more than {0} minutes).", (int)stall.TotalMinutes);

    // ------------------------------------------------------------------ the client's side

    /// <summary>
    /// Blocks the server wants of <paramref name="id"/> (indexes; offset = index × <see cref="StreamInfo.Block"/>), waiting
    /// up to <paramref name="wait"/> for one. Empty: nothing to send now (the client asks again).
    /// </summary>
    public async Task<IReadOnlyList<long>> WantsAsync(string id, int max, TimeSpan wait, CancellationToken ct)
    {
        if (!_sources.TryGetValue(id, out var s)) throw new KeyNotFoundException(id);
        s.Seen(StallTimeout);
        if (s.TakeReturned()) Returned?.Invoke(s.Info);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        cts.CancelAfter(wait);
        try
        {
            while (true)
            {
                var taken = s.Take(max);
                if (taken.Count > 0) return taken;
                await s.Signal.WaitAsync(cts.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return []; }
    }

    /// <summary>A block sent by the client. False: not a block of this source (wrong index or length).</summary>
    public bool Put(string id, long index, byte[] data)
    {
        if (!_sources.TryGetValue(id, out var s)) throw new KeyNotFoundException(id);
        s.Seen(StallTimeout);
        return s.Deliver(index, data);
    }

    /// <summary>Bytes per second the client sent its last blocks at (0 = not measured yet).</summary>
    public double Throughput(string id) => _sources.TryGetValue(id, out var s) ? s.Throughput : 0;

    /// <summary>When the client last asked for or sent a block (null: never).</summary>
    public DateTimeOffset? ClientSeen(string id) => _sources.TryGetValue(id, out var s) ? s.ClientSeen : null;

    // ------------------------------------------------------------------ reading (what the server's programs do)

    /// <summary>Reads <paramref name="count"/> bytes at <paramref name="offset"/> (fewer at the end of the file).</summary>
    public async Task<ReadOnlyMemory<byte>> ReadAsync(string id, long offset, int count, CancellationToken ct)
    {
        if (!_sources.TryGetValue(id, out var s)) throw new IOException(L.T("The streamed source was closed."));
        if (offset >= s.Info.Size || count <= 0) return ReadOnlyMemory<byte>.Empty;
        await s.GateAsync(StallTimeout, ct);
        long index = offset / s.Info.Block;
        var block = await s.BlockAsync(index, StallTimeout, ct);
        int start = (int)(offset - index * s.Info.Block);
        return block.AsMemory(start, Math.Min(count, block.Length - start));
    }

    private sealed class Source(StreamInfo info)
    {
        public StreamInfo Info { get; } = info;
        public SemaphoreSlim Signal { get; } = new(0);
        public DateTimeOffset? ClientSeen { get; private set; }
        public double Throughput { get; private set; }
        /// <summary>When a read last failed because the client was away.</summary>
        public DateTimeOffset? StalledAt { get; private set; }
        private bool _away;
        private TaskCompletionSource? _held;
        private readonly object _lock = new();
        private readonly Dictionary<long, byte[]> _cache = [];
        private readonly LinkedList<long> _lru = new();
        private readonly Dictionary<long, TaskCompletionSource<byte[]>> _waiting = [];
        // Not handed to the client yet. The blocks a program is waiting for go first, in the order they were asked: with the
        // last one first, a reader could be overtaken without end by the others (segments side by side read far apart).
        private readonly LinkedList<long> _urgent = new(), _wanted = new();
        private readonly Dictionary<long, DateTimeOffset> _handed = [];     // handed, not arrived
        private Exception? _failed;
        private DateTimeOffset _alive;                                      // the last block that came, or the client's return
        private long _windowBytes;
        private DateTimeOffset _windowStart = DateTimeOffset.Now;

        public long Blocks => Info.Blocks;
        private int ReadAhead => Math.Max(2, ReadAheadBytes / Info.Block);
        private int CacheBlocks => Math.Max(4, CacheBytes / Info.Block);
        private int LengthOf(long index) => (int)Math.Min(Info.Block, Info.Size - index * Info.Block);

        /// <summary>The client asked for or sent something. Back after a silence, it gets the whole wait again to send a block.</summary>
        public void Seen(TimeSpan stall)
        {
            lock (_lock)
            {
                var now = DateTimeOffset.Now;
                var silence = stall / 2 < TimeSpan.FromSeconds(45) ? stall / 2 : TimeSpan.FromSeconds(45);
                if (_away || now - ClientSeen > silence) _alive = now;
                ClientSeen = now;
            }
        }

        public void Hold(bool on)
        {
            TaskCompletionSource? release = null;
            lock (_lock)
            {
                if (on == _held is not null) return;
                if (on) _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                else (release, _held) = (_held, null);
            }
            release?.TrySetResult();
        }

        /// <summary>Waits while the source is held, as long as the client is there.</summary>
        public async Task GateAsync(TimeSpan stall, CancellationToken ct)
        {
            var from = DateTimeOffset.Now;
            while (true)
            {
                Task held;
                lock (_lock)
                {
                    if (_failed is not null) throw _failed;
                    if (_held is null) return;
                    held = _held.Task;
                }
                await Task.WhenAny(held, Task.Delay(stall < TimeSpan.FromSeconds(5) ? stall : TimeSpan.FromSeconds(5), ct));
                ct.ThrowIfCancellationRequested();
                var seen = ClientSeen > from ? ClientSeen.Value : from;
                if (!held.IsCompleted && DateTimeOffset.Now - seen > stall) throw Stalled(stall);
            }
        }

        private IOException Stalled(TimeSpan stall)
        {
            lock (_lock)
            {
                StalledAt = DateTimeOffset.Now;
                _away = true;
                // What it had been asked for never came: asked again as soon as it is back, also for the other readers.
                foreach (var i in _handed.OrderByDescending(h => h.Value).Select(h => h.Key).ToList()) OfferAgain(i);
            }
            return new IOException(StallMessage(stall));
        }

        /// <summary>True once, when the client asks for blocks again after a read had failed for its absence.</summary>
        public bool TakeReturned()
        {
            lock (_lock) { var was = _away; _away = false; return was; }
        }

        /// <summary>
        /// A block, as soon as it is here. The wait fails only when the client sends nothing at all for
        /// <paramref name="stall"/>: while other blocks arrive it is there, and this one's turn comes.
        /// </summary>
        public async Task<byte[]> BlockAsync(long index, TimeSpan stall, CancellationToken ct)
        {
            var from = DateTimeOffset.Now;
            Task<byte[]> wait;
            lock (_lock)
            {
                if (_failed is not null) throw _failed;
                for (long i = index; i < Math.Min(Blocks, index + 1 + ReadAhead); i++) Want(i, i == index);
                if (_cache.TryGetValue(index, out var hit)) { Touch(index); return hit; }
                wait = _waiting[index].Task;
            }
            while (true)
            {
                TimeSpan left;
                lock (_lock) left = (_alive > from ? _alive : from) + stall - DateTimeOffset.Now;
                if (left <= TimeSpan.Zero && !wait.IsCompleted) throw Stalled(stall);
                try { return await wait.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, ct); }
                catch (TimeoutException) { }   // the client may have sent other blocks meanwhile
            }
        }

        /// <summary>Asks for a block unless it is cached, asked already or on its way (urgent: a program is waiting for it).</summary>
        private void Want(long index, bool urgent)
        {
            if (_cache.ContainsKey(index)) return;
            if (!_waiting.ContainsKey(index)) _waiting[index] = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_handed.TryGetValue(index, out var when))
            {
                if (DateTimeOffset.Now - when < TimeSpan.FromSeconds(90)) return;
                _handed.Remove(index);                                       // lost on the way (client restarted): asked again
            }
            if (_urgent.Contains(index) || (!urgent && _wanted.Contains(index))) return;
            _wanted.Remove(index);
            (urgent ? _urgent : _wanted).AddLast(index);
            Signal.Release();
        }

        /// <summary>A block handed to the client that never came: first in line, if somebody still wants it.</summary>
        private void OfferAgain(long index)
        {
            _handed.Remove(index);
            if (!_waiting.ContainsKey(index) || _urgent.Contains(index)) return;
            _wanted.Remove(index);
            _urgent.AddFirst(index);
            Signal.Release();
        }

        public List<long> Take(int max)
        {
            lock (_lock)
            {
                // Blocks handed long ago and never sent are offered again.
                foreach (var (i, _) in _handed.Where(h => DateTimeOffset.Now - h.Value > TimeSpan.FromSeconds(90)).ToList()) OfferAgain(i);
                var list = new List<long>();
                while (list.Count < max && (_urgent.First ?? _wanted.First) is { } n)
                {
                    n.List!.Remove(n);
                    if (!_waiting.ContainsKey(n.Value)) continue;
                    _handed[n.Value] = DateTimeOffset.Now;
                    list.Add(n.Value);
                }
                return list;
            }
        }

        public bool Deliver(long index, byte[] data)
        {
            if (index < 0 || index >= Blocks || data.Length != LengthOf(index)) return false;
            TaskCompletionSource<byte[]>? tcs;
            lock (_lock)
            {
                _alive = DateTimeOffset.Now;
                _handed.Remove(index);
                _urgent.Remove(index);
                _wanted.Remove(index);
                _cache[index] = data;
                Touch(index);
                while (_cache.Count > CacheBlocks && _lru.Last is { } old)
                {
                    _lru.RemoveLast();
                    _cache.Remove(old.Value);
                }
                _waiting.Remove(index, out tcs);
                _windowBytes += data.Length;
                var span = DateTimeOffset.Now - _windowStart;
                if (span > TimeSpan.FromSeconds(5))
                {
                    Throughput = Throughput <= 0 ? _windowBytes / span.TotalSeconds : 0.5 * Throughput + 0.5 * _windowBytes / span.TotalSeconds;
                    _windowBytes = 0;
                    _windowStart = DateTimeOffset.Now;
                }
            }
            tcs?.TrySetResult(data);
            return true;
        }

        private void Touch(long index)
        {
            _lru.Remove(index);
            _lru.AddFirst(index);
        }

        public void Fail(Exception ex)
        {
            List<TaskCompletionSource<byte[]>> all;
            lock (_lock)
            {
                _failed = ex;
                all = [.. _waiting.Values];
                _waiting.Clear();
            }
            foreach (var t in all) t.TrySetException(ex);
        }
    }

    // ------------------------------------------------------------------ loopback HTTP (FFmpeg, ffprobe…)

    private async Task AcceptLoopAsync()
    {
        while (!_life.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_life.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var net = client.GetStream();
        try
        {
            var (method, target, headers) = await ReadRequestAsync(net, _life.Token);
            // /s/{id}/{token}/{name}
            var parts = target.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || parts[0] != "s" || !_sources.TryGetValue(parts[1], out var s)
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(parts[2]), System.Text.Encoding.ASCII.GetBytes(s.Info.Token)))
            {
                await WriteHeadAsync(net, "404 Not Found", [("Content-Length", "0")]);
                return;
            }
            long size = s.Info.Size, from = 0, to = size - 1;
            bool partial = false;
            if (headers.TryGetValue("range", out var range) && ParseRange(range, size) is { } r)
            {
                (from, to) = r;
                partial = true;
            }
            else if (headers.ContainsKey("range"))
            {
                await WriteHeadAsync(net, "416 Range Not Satisfiable", [("Content-Range", $"bytes */{size}"), ("Content-Length", "0")]);
                return;
            }
            var head = new List<(string, string)> { ("Accept-Ranges", "bytes"), ("Content-Type", "application/octet-stream"), ("Content-Length", (to - from + 1).ToString()) };
            if (partial) head.Add(("Content-Range", $"bytes {from}-{to}/{size}"));
            await WriteHeadAsync(net, partial ? "206 Partial Content" : "200 OK", head);
            if (method == "HEAD") return;
            // A program that seeks or is stopped closes its connection: its read ends there. Left waiting, it could time out
            // later and be taken for the client's absence by the run that came after.
            using var gone = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            var closed = WatchCloseAsync(net, gone);
            try
            {
                for (long pos = from; pos <= to;)
                {
                    var chunk = await ReadAsync(s.Info.Id, pos, (int)Math.Min(s.Info.Block, to - pos + 1), gone.Token);
                    if (chunk.Length == 0) break;
                    await net.WriteAsync(chunk, gone.Token);
                    pos += chunk.Length;
                }
            }
            finally
            {
                await gone.CancelAsync();
                await closed;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException) { }
    }

    /// <summary>Cancels <paramref name="gone"/> when the program at the other end closes the connection (it sends nothing after its request).</summary>
    private static async Task WatchCloseAsync(NetworkStream net, CancellationTokenSource gone)
    {
        var rest = new byte[256];
        try
        {
            while (await net.ReadAsync(rest, gone.Token) > 0) { }
            await gone.CancelAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { await gone.CancelAsync(); }
    }

    /// <summary>"bytes=a-b", "bytes=a-" or "bytes=-n" (a single range); null when it can't be served.</summary>
    internal static (long From, long To)? ParseRange(string header, long size)
    {
        var h = header.Trim();
        if (!h.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || h.Contains(',')) return null;
        var spec = h[6..].Split('-', 2);
        if (spec.Length != 2) return null;
        if (spec[0].Length == 0)
        {
            if (!long.TryParse(spec[1], out var tail) || tail <= 0) return null;
            return (Math.Max(0, size - tail), size - 1);
        }
        if (!long.TryParse(spec[0], out var a) || a >= size || a < 0) return null;
        long b = spec[1].Length == 0 ? size - 1 : long.TryParse(spec[1], out var e) ? Math.Min(e, size - 1) : -1;
        return b < a ? null : (a, b);
    }

    private static async Task<(string Method, string Target, Dictionary<string, string> Headers)> ReadRequestAsync(NetworkStream net, CancellationToken ct)
    {
        var buf = new List<byte>(1024);
        var one = new byte[1];
        while (buf.Count < 16384)
        {
            if (await net.ReadAsync(one, ct) == 0) throw new InvalidDataException("closed");
            buf.Add(one[0]);
            int n = buf.Count;
            if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n') break;
        }
        var lines = System.Text.Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        if (first.Length < 2 || first[0] is not ("GET" or "HEAD")) throw new InvalidDataException("method");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1))
            if (l.IndexOf(':') is var i and > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();
        return (first[0], first[1], headers);
    }

    private static Task WriteHeadAsync(NetworkStream net, string status, IEnumerable<(string Name, string Value)> headers)
    {
        var sb = new StringBuilder($"HTTP/1.1 {status}\r\n");
        foreach (var (n, v) in headers) sb.Append(n).Append(": ").Append(v).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        return net.WriteAsync(System.Text.Encoding.ASCII.GetBytes(sb.ToString())).AsTask();
    }

    public void Dispose()
    {
        _life.Cancel();
        try { _listener.Stop(); } catch (SocketException) { }
        foreach (var s in _sources.Values) s.Fail(new IOException(L.T("The streamed source was closed.")));
        if (Current == this) Current = null;
        _life.Dispose();
    }
}
