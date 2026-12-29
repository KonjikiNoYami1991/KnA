using System.Globalization;
using System.Security.Cryptography;
using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Client mode, a server without room even for the result: the video goes back in pieces while it is encoded.</summary>
[Collection("streamed sources")]
public sealed class ResultPiecesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-pieces-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Pieces_are_chosen_only_when_the_result_has_no_room()
    {
        var s = new JobSettings();
        long gb = 1L << 30;
        TransferPlan Choose(long free, bool pieces = true, bool canFinish = true, TransferMode mode = TransferMode.Automatic) =>
            TransferPlanner.Choose(40 * gb, s, new ServerSpace(free, true, 0, pieces), mode, canFinish);
        Assert.Equal((TransferMode.Stream, false), (Choose(60 * gb).Mode!.Value, Choose(60 * gb).Pieces));
        foreach (var mode in Enum.GetValues<TransferMode>())
            Assert.Equal((TransferMode.Stream, true), (Choose(5 * gb, mode: mode).Mode!.Value, Choose(5 * gb, mode: mode).Pieces));
        Assert.Null(Choose(5 * gb, pieces: false).Mode);        // an older server
        Assert.Null(Choose(5 * gb, canFinish: false).Mode);     // no FFmpeg here
        Assert.Null(Choose(2 * gb).Mode);                       // not even a few pieces
    }

    [Fact]
    public void What_cannot_go_back_in_pieces_is_said()
    {
        Assert.Null(ResultPieces.Blocker(new JobSettings { Profile = ProfileKind.UniversalMkv }));
        Assert.NotNull(ResultPieces.Blocker(new JobSettings { Profile = ProfileKind.RemuxMkv }));
        Assert.Null(ResultPieces.Blocker(new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc }));
        Assert.NotNull(ResultPieces.Blocker(new JobSettings { Profile = ProfileKind.UniversalMkv },
            new JobEdit { Segments = [new TrimSegment(0, 1), new TrimSegment(2, 3)] }));
    }

    [Fact]
    public async Task A_piece_is_deleted_only_when_the_client_has_it_and_never_mixes_with_another_encode()
    {
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        var src = Path.Combine(_dir, "a.mkv");
        File.WriteAllText(src, "x");
        var job = new QueueJob { SourcePath = src, ReturnPieces = true };
        var p = ResultPieces.For(job, store);
        async Task Add(int i)
        {
            var f = Path.Combine(_dir, "tmp" + i);
            File.WriteAllText(f, "piece " + i);
            await p.AddAsync(i, f, 60);
        }
        p.Begin("k", 0, sequential: true);
        await Add(0);
        await Add(1);
        var session = p.View.Session;
        Assert.Equal(Convert.ToHexString(SHA256.HashData("piece 0"u8)), p.View.Pieces[0].Sha256);
        Assert.False(p.Collected("another session", 0));
        Assert.True(File.Exists(p.PathOf(0)));
        Assert.True(p.Collected(session, 0));
        Assert.Null(p.PathOf(0));
        Assert.True(p.Has(0));

        // The encode goes on: the collected piece still counts, one lost here before the client had it does not.
        p.Begin("k", 0, sequential: true);
        Assert.Equal((session, 2), (p.View.Session, p.View.Pieces.Count));
        File.Delete(p.PathOf(1)!);
        p.Begin("k", 0, sequential: true);
        Assert.Equal((session, 1), (p.View.Session, p.View.Pieces.Count));
        // A later one is already on the client: it can't be replaced, so everything starts over.
        await Add(1);
        await Add(2);
        Assert.True(p.Collected(session, 2));
        File.Delete(p.PathOf(1)!);
        p.Begin("k", 0, sequential: true);
        Assert.NotEqual(session, p.View.Session);
        Assert.Empty(p.View.Pieces);
        // Other settings: another encode.
        await Add(0);
        session = p.View.Session;
        p.Begin("k2", 0, sequential: true);
        Assert.NotEqual(session, p.View.Session);
        Assert.Empty(Directory.GetFiles(p.Folder, "piece_*"));
        ResultPieces.Forget(job, store);
        Assert.False(Directory.Exists(p.Folder));
    }

    [Fact]
    public async Task A_held_source_waits_and_a_client_that_goes_away_is_noticed()
    {
        using var relay = new StreamRelay(null) { StallTimeout = TimeSpan.FromMilliseconds(700) };
        var st = relay.Create("a.mkv", 1000, _dir, null);
        var before = DateTimeOffset.Now;
        relay.Put(st.Id, 0, new byte[1000]);
        Assert.Equal(10, (await relay.ReadAsync(st.Id, 0, 10, CancellationToken.None)).Length);
        relay.Hold(st.Placeholder, true);
        var read = relay.ReadAsync(st.Id, 0, 10, CancellationToken.None);
        await Task.Delay(300);
        Assert.False(read.IsCompleted);
        relay.Hold(st.Placeholder, false);
        Assert.Equal(10, (await read).Length);
        Assert.Null(StreamRelay.StalledSince(st.Placeholder, before));

        relay.Hold(st.Placeholder, true);
        await Assert.ThrowsAsync<IOException>(() => relay.ReadAsync(st.Id, 0, 10, CancellationToken.None));
        Assert.NotNull(StreamRelay.StalledSince(st.Placeholder, before));
        int back = 0;
        relay.Returned += _ => back++;
        await relay.WantsAsync(st.Id, 1, TimeSpan.FromMilliseconds(1), CancellationToken.None);
        await relay.WantsAsync(st.Id, 1, TimeSpan.FromMilliseconds(1), CancellationToken.None);
        Assert.Equal(1, back);
    }

    /// <summary>
    /// The whole way without HTTP: the server's queue encodes a streamed source, the pieces leave while it runs, the
    /// client goes away long enough to make the encode fail and comes back; the file made here has every frame.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task The_file_made_from_the_pieces_has_every_frame_also_after_the_client_went_away(bool segments, bool nvencc)
    {
        if (FfmpegLocator.Locate(null, _dir) is not { } tools || nvencc && !OperatingSystem.IsLinux()) return;
        if (nvencc) RigayaRunTests.WriteFakeEncoder(Path.Combine(_dir, "server"), tools.Ffmpeg, failNative: true);
        const int frames = 1200;
        var src = Path.Combine(_dir, "film.mkv");
        var srt = Path.Combine(_dir, "s.srt");
        File.WriteAllText(srt, "1\n00:00:01,000 --> 00:00:03,000\nHello\n");
        var made = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24000/1001",
            "-f", "lavfi", "-i", "sine", "-i", srt, "-map", "0", "-map", "1", "-map", "2", "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-t", "50.05",
            "-c:v", "rawvideo", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "srt", src]);
        Assert.Equal(0, made.ExitCode);
        var data = await File.ReadAllBytesAsync(src);
        Assert.True(data.Length > 90 << 20);   // far more than what is read ahead: the absence is really felt

        using var relay = new StreamRelay(null) { StallTimeout = TimeSpan.FromSeconds(8) };
        using var server = new QueueService(new SettingsStore(Path.Combine(_dir, "server")), restoreQueue: false);
        server.Settings.HardwareDecoding = HardwareDecoding.Off;
        var st = relay.Create("film.mkv", data.Length, Path.Combine(_dir, "uploads"), null);
        bool away = false;
        using var life = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var client = Task.Run(async () =>
        {
            while (!life.IsCancellationRequested)
            {
                if (away) { await Task.Delay(50); continue; }
                foreach (var i in await relay.WantsAsync(st.Id, 2, TimeSpan.FromMilliseconds(200), CancellationToken.None))
                {
                    if (away) break;   // cut in the middle: the block never arrives
                    long at = i * st.Block;
                    relay.Put(st.Id, i, data.AsSpan((int)at, (int)Math.Min(st.Block, data.Length - at)).ToArray());
                    await Task.Delay(400);   // slow enough for the absence to fall inside the encode
                }
            }
        });
        ResumableEncoder.PieceSeconds = 4;
        ChunkedEncoder.StaggerSeconds = 0;
        try
        {
            var settings = new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Quality = QualityLevel.Normal, Resolution = 0, Subtitles = SubtitleMode.Softsub };
            if (segments) settings = settings with { Chunks = new ChunkSettings { Enabled = true, Workers = 2, TargetSeconds = 5 } };
            if (nvencc)
                settings = settings with
                {
                    Backend = EncoderBackend.Nvenc, TenBit = false, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya },
                    Chunks = new ChunkSettings { TargetSeconds = 5 },
                };
            var job = Assert.Single(server.AddPaths([st.Placeholder], settings, null, null, null, forClient: true, returnPieces: true));
            var pieces = ResultPieces.For(job, server.Store);
            var here = Directory.CreateDirectory(Path.Combine(_dir, "here")).FullName;
            int most = 0;
            void Take()
            {
                var v = pieces.View;
                most = Math.Max(most, v.Pieces.Count(p => !p.Collected));
                foreach (var p in v.Pieces.Where(p => !p.Collected))
                {
                    File.Copy(pieces.PathOf(p.Index)!, Path.Combine(here, $"piece_{p.Index:00000}.mkv"), true);
                    Assert.True(pieces.Collected(v.Session, p.Index));
                }
            }
            async Task RunAsync(Func<bool> until)
            {
                while (!until() && !life.IsCancellationRequested) { Take(); await Task.Delay(100); }
            }
            server.Start();
            await RunAsync(() => pieces.Pieces.Count(p => p.Collected) >= 2 || !server.IsRunning);
            Assert.True(server.IsRunning, job.Message + job.Log);
            away = true;
            await RunAsync(() => !server.IsRunning);
            Assert.True(job.Status == JobStatus.Error, $"{job.Status}\n{job.Log}");   // never taken for the end of the film
            Assert.False(pieces.View.Complete);
            Assert.Contains("stopped sending", job.Message);
            int kept = pieces.Pieces.Count;

            away = false;
            server.Reset([job.Id]);
            server.Start();
            await RunAsync(() => !server.IsRunning);
            Take();
            Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
            var view = pieces.View;
            Assert.True(view.Complete);
            Assert.Equal(nvencc, job.Log.Contains("Command (NVEncC, FFmpeg pipe)"));
            Assert.True(view.Pieces.Count > kept);
            Assert.Empty(Directory.GetFiles(pieces.Folder, "piece_*"));   // nothing of the result left on the server
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "uploads"), "*.mkv", SearchOption.AllDirectories).Where(f => f != st.Placeholder));

            using var local = new QueueService(new SettingsStore(Path.Combine(_dir, "client")), restoreQueue: false);
            var mine = new QueueJob
            {
                SourcePath = src, Settings = job.Settings, Edit = job.Edit with { OutputFolder = Path.Combine(_dir, "out") },
                Received = new ReceivedVideo([.. view.Pieces.Select(p => Path.Combine(here, $"piece_{p.Index:00000}.mkv"))], view.Start, here),
            };
            await local.FinishReceivedAsync(mine, _ => { }, CancellationToken.None);
            Assert.True(mine.Status is JobStatus.Done or JobStatus.Warning, mine.Message + "\n" + mine.Log);
            var count = await ProcessRunner.RunAsync(tools.Ffprobe, ["-v", "error", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", mine.OutputPath!]);
            Assert.True(frames == int.Parse(count.StdOut.Trim().TrimEnd(','), CultureInfo.InvariantCulture), count.StdOut + mine.Log + job.Log);
            var m = await new MediaProber(tools.Ffprobe).ProbeAsync(mine.OutputPath!);
            Assert.Single(m.Audio);
            Assert.Single(m.Subtitles);
            Assert.InRange(m.Duration.TotalSeconds, 49.9, 50.3);
        }
        finally
        {
            ResumableEncoder.PieceSeconds = 60;
            ChunkedEncoder.StaggerSeconds = 4;
            life.Cancel();
            await client;
        }
    }
}

/// <summary>
/// Against a real server on a disk with no room for the result (KNA_TEST_SMALL_SERVER=url|user|password, KNA_TEST_FILM = a
/// video of several minutes): the desktop's queue sends it, KnA is closed halfway and opened again, the file is made here.
/// </summary>
public sealed class SmallServerTests
{
    [Fact]
    public async Task A_server_without_room_encodes_and_the_file_is_made_here()
    {
        if (Environment.GetEnvironmentVariable("KNA_TEST_SMALL_SERVER")?.Split('|') is not [var url, var user, var password]
            || Environment.GetEnvironmentVariable("KNA_TEST_FILM") is not { } film) return;
        var dir = Directory.CreateTempSubdirectory("kna-small-").FullName;
        var output = Path.Combine(dir, "home");
        using var local = new QueueService(new SettingsStore(Path.Combine(dir, "data")), restoreQueue: false);
        var notices = new List<string>();
        RemoteQueue Open()
        {
            var r = new RemoteQueue(new KnaClient(url, user, password), local.Store.DataDirectory) { Finish = local.FinishReceivedAsync };
            r.Notice += (text, _) => { lock (notices) notices.Add(text); };
            return r;
        }
        string Said() { lock (notices) return string.Join('\n', notices); }
        async Task Until(Func<bool> done, int seconds)
        {
            for (int i = 0; i < seconds * 5 && !done(); i++) await Task.Delay(200);
            Assert.True(done(), Said());
        }
        int Pieces() => Directory.Exists(output) ? Directory.EnumerateFiles(output, "piece_*.mkv", SearchOption.AllDirectories).Count() : 0;

        await using (var remote = Open())
        {
            await remote.ConnectAsync();
            Assert.Equal(1, remote.AddLocalPaths([film], new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Resolution = 0, Subtitles = SubtitleMode.Softsub }, [".mkv"], output));
            await Until(() => remote.Jobs.Any(j => remote.OnServer(j)), 30);
            // A subtitle added on the server: brought here for the finished file.
            var extra = Path.Combine(dir, "extra.srt");
            File.WriteAllText(extra, "1\n00:00:02,000 --> 00:00:04,000\nAdded\n");
            var there = await remote.Client.UploadFileAsync(extra);
            await remote.Client.DropAsync([there], remote.Jobs[0].Id, new JobSettings());
            await remote.Client.StartAsync();
            await Until(() => Pieces() >= 1, 60);
        }
        await using (var remote = Open())
        {
            await remote.ConnectAsync();
            await Until(() => remote.Jobs.Any(j => !remote.OnServer(j) && j.Status is JobStatus.Done or JobStatus.Warning), 150);
            var job = remote.Jobs.Single();
            Assert.StartsWith(output, job.OutputPath);
            var m = await new MediaProber(local.Tools!.Ffprobe).ProbeAsync(job.OutputPath!);
            var src = await new MediaProber(local.Tools.Ffprobe).ProbeAsync(film);
            Assert.InRange(m.Duration.TotalSeconds, src.Duration.TotalSeconds - 0.2, src.Duration.TotalSeconds + 0.2);
            Assert.Equal((src.Audio.Count, src.Subtitles.Count + 1), (m.Audio.Count, m.Subtitles.Count));
            await Until(() => Said().Contains(Path.GetFileName(job.OutputPath!)), 20);
            Assert.Empty((await remote.Client.StateAsync()).Jobs);
            Assert.False(Directory.Exists(Path.Combine(output, WorkFolders.FolderName)));
            async Task<string> Frames(string f) => (await ProcessRunner.RunAsync(local.Tools.Ffprobe, ["-v", "error", "-count_packets", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", f])).StdOut.Trim();
            Assert.Equal(await Frames(film), await Frames(job.OutputPath!));
            Console.WriteLine(Said());
        }
        Directory.Delete(dir, true);
    }
}
