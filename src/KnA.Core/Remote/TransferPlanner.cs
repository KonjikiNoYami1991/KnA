using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.Core.Remote;

/// <summary>How a file goes to the server, and why (said to the person).</summary>
/// <param name="Mode">Upload or Stream; null: it can't go (not enough room even for the result).</param>
/// <param name="Pieces">Streamed, and the encoded video comes back in pieces while it is written: the server keeps nothing.</param>
public sealed record TransferPlan(TransferMode? Mode, string Why, bool Pieces = false);

/// <summary>
/// Chooses by itself between a whole upload and streaming (autoencoder rule), from the server's free space, the
/// source's size and the result's expected size; the person's choice in Settings wins when it can work.
/// </summary>
public static class TransferPlanner
{
    /// <summary>Kept free on the server beyond what a job needs (temporary files, other jobs).</summary>
    public static long Margin(long bytes) => (1L << 30) + bytes / 20;

    /// <summary>
    /// What the result may take on the server: the maximum size when one is set, otherwise as much as the source
    /// (an encode is rarely bigger: kept on the safe side, never a guess that fills the disk).
    /// </summary>
    public static long ExpectedResult(long source, JobSettings s) =>
        s.Encoder.RateControl == RateControl.TargetSize && s.Encoder.TargetSizeMB is > 0 and var mb ? (long)(mb * (1 << 20)) : source;

    /// <summary>
    /// Room for an encode whose video goes back in pieces: a few pieces of about a minute (a fortieth of a film is
    /// three minutes of it), never more than the source, plus what <see cref="Queue.ResultPieces"/> keeps free.
    /// </summary>
    public static long PiecesRoom(long source) => (512L << 20) + Math.Min(source, Math.Max(2L << 30, source / 40));

    /// <param name="canFinish">This computer can make the file from the pieces (it has FFmpeg).</param>
    public static TransferPlan Choose(long source, JobSettings settings, ServerSpace? space, TransferMode preferred, bool canFinish = false)
    {
        if (space is null || space.Free < 0)
            return new(TransferMode.Upload, space is null ? L.T("the server does not offer streaming (older version): the file is uploaded")
                : L.T("the server's free space is unknown: the file is uploaded"));
        long result = ExpectedResult(source, settings);
        bool uploadFits = space.Free >= source + result + Margin(source + result);
        bool piecesFit = canFinish && space is { Streaming: true, Pieces: true } && space.Free >= PiecesRoom(source);
        bool streamFits = space.Streaming && space.Free >= result + Margin(result);
        string free = SizeEstimate.Format(space.Free);
        return preferred switch
        {
            TransferMode.Upload when uploadFits => new(TransferMode.Upload, L.T("uploaded whole, as chosen in Settings")),
            TransferMode.Stream when streamFits => new(TransferMode.Stream, L.T("streamed, as chosen in Settings")),
            _ when uploadFits => new(TransferMode.Upload,
                L.T("the server has room for the file and its result ({0} free): uploaded whole, this computer may then be switched off", free)),
            _ when streamFits => new(TransferMode.Stream,
                L.T("the server has room only for the result ({0} free, the file is {1}): the server reads it from this computer while it encodes — keep this computer on and connected until it is done",
                    free, SizeEstimate.Format(source))),
            _ when piecesFit => new(TransferMode.Stream,
                L.T("the server has no room even for the result ({0} free, the file is {1}): it reads the file from this computer and sends the video back while it encodes, and KnA makes the file here — keep this computer on and connected until it is done",
                    free, SizeEstimate.Format(source)), Pieces: true),
            _ => new(null, L.T("the server has no room even for the result ({0} free, about {1} needed): free space on the server, or encode it on this computer (Settings → KnA server → This computer)",
                free, SizeEstimate.Format(result + Margin(result)))),
        };
    }

    /// <summary>"about 12 min" for reading <paramref name="bytes"/> at <paramref name="bytesPerSecond"/>.</summary>
    public static string Duration(long bytes, double bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "?";
        var t = TimeSpan.FromSeconds(bytes / bytesPerSecond);
        return t.TotalHours >= 1 ? L.T("about {0} h {1} min", (int)t.TotalHours, t.Minutes)
            : L.T("about {0} min", Math.Max(1, (int)Math.Ceiling(t.TotalMinutes)));
    }
}

/// <summary>
/// This computer's side of streaming mode: asks the server which blocks of the file it wants and sends them, a few
/// at a time, until the server no longer needs the file. A lost connection is retried by itself.
/// </summary>
public sealed class StreamSender : IAsyncDisposable
{
    private readonly KnaClient _client;
    private readonly CancellationTokenSource _stop = new();
    private Task? _run;
    private long _sent;
    private readonly System.Diagnostics.Stopwatch _clock = new();

    public string Stream { get; }
    public string LocalPath { get; }
    /// <summary>The server no longer needs the file (job collected or removed).</summary>
    public event Action<StreamSender>? Finished;
    /// <summary>A problem worth saying (file gone, server unreachable for long).</summary>
    public event Action<string>? Problem;

    public StreamSender(KnaClient client, string stream, string localPath)
    {
        _client = client;
        Stream = stream;
        LocalPath = localPath;
    }

    public double BytesPerSecond => _clock.Elapsed.TotalSeconds > 1 ? _sent / _clock.Elapsed.TotalSeconds : 0;

    public void Start(int workers = 3)
    {
        _clock.Start();
        _run = Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(WorkAsync)));
        _ = _run.ContinueWith(_ => { if (!_stop.IsCancellationRequested) Finished?.Invoke(this); }, TaskScheduler.Default);
    }

    private async Task WorkAsync()
    {
        int failures = 0;
        bool told = false;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var wants = await _client.StreamWantsAsync(Stream, 2, _stop.Token);
                if (wants is null) { await _stop.CancelAsync(); return; }
                if (wants.Count == 0) continue;
                await using var file = new FileStream(LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true);
                foreach (var index in wants)
                {
                    var block = BlockSize;
                    file.Position = index * block;
                    var buffer = new byte[(int)Math.Min(block, Math.Max(0, file.Length - index * block))];
                    await file.ReadExactlyAsync(buffer, _stop.Token);
                    if (!await _client.StreamBlockAsync(Stream, index, buffer, _stop.Token)) { await _stop.CancelAsync(); return; }
                    Interlocked.Add(ref _sent, buffer.Length);
                }
                failures = 0;
                told = false;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                Problem?.Invoke(L.T("{0} can't be read any more ({1}): the server is waiting for it.", Path.GetFileName(LocalPath), ex.Message));
                await DelayAsync(30);
            }
            catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException or System.Text.Json.JsonException)
            {
                if (++failures >= 6 && !told)
                {
                    told = true;
                    Problem?.Invoke(L.T("The server can't be reached to send {0} ({1}): retrying by itself; the encode waits meanwhile.", Path.GetFileName(LocalPath), ex.Message));
                }
                await DelayAsync(Math.Min(30, 2 * failures));
            }
        }
    }

    /// <summary>The block size the server uses for this file (from its first answer).</summary>
    public int BlockSize { get; set; } = StreamRelay.DefaultBlock;

    private async Task DelayAsync(int seconds)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), _stop.Token); }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_run is { } r) { try { await r; } catch (Exception) { } }
        _stop.Dispose();
    }
}
