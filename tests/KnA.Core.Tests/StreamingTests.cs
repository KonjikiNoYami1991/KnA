using System.Net;
using KnA.Core.Encoding;
using KnA.Core.Platform;
using KnA.Core.Processing;
using KnA.Core.Remote;

namespace KnA.Core.Tests;

/// <summary>Streaming mode (the server reads the source from the client) and the D-Bus pieces of the Linux keyring.</summary>
[Collection("streamed sources")]   // one relay per process
public sealed class StreamingTests
{
    [Theory]
    [InlineData("bytes=0-", 1000, 0, 999)]
    [InlineData("bytes=100-199", 1000, 100, 199)]
    [InlineData("bytes=900-5000", 1000, 900, 999)]
    [InlineData("bytes=-10", 1000, 990, 999)]
    public void Ranges_are_read_as_ffmpeg_sends_them(string header, long size, long from, long to) =>
        Assert.Equal((from, to), StreamRelay.ParseRange(header, size));

    [Theory]
    [InlineData("bytes=1000-")]
    [InlineData("bytes=5-1")]
    [InlineData("bytes=0-1,5-9")]
    [InlineData("items=0-")]
    public void Ranges_that_cannot_be_served_are_refused(string header) => Assert.Null(StreamRelay.ParseRange(header, 1000));

    /// <summary>A fake client: answers the relay's wishes from a local file, like <see cref="StreamSender"/> does.</summary>
    private static async Task ServeAsync(StreamRelay relay, StreamInfo st, byte[] data, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            IReadOnlyList<long> wants;
            try { wants = await relay.WantsAsync(st.Id, 4, TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { return; }
            foreach (var i in wants)
            {
                long at = i * st.Block;
                Assert.True(relay.Put(st.Id, i, data.AsSpan((int)at, (int)Math.Min(st.Block, data.Length - at)).ToArray()));
            }
        }
    }

    [Fact]
    public async Task The_relay_serves_a_client_file_with_ranges_over_loopback_http()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            using var relay = new StreamRelay(Path.Combine(dir, "state"), makeCurrent: false);
            var data = new byte[(3 << 20) + 12345];
            new Random(7).NextBytes(data);
            var st = relay.Create("Film: part 1.mkv", data.Length, Path.Combine(dir, "uploads"), null, StreamRelay.MinBlock);
            Assert.True(File.Exists(st.Placeholder));
            Assert.Equal(0, new FileInfo(st.Placeholder).Length);       // nothing of the source on the server's disk
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var client = ServeAsync(relay, st, data, cts.Token);

            var url = relay.UrlFor(st.Placeholder)!;
            Assert.StartsWith($"http://127.0.0.1:{relay.Port}/s/{st.Id}/", url);
            using var http = new HttpClient();
            Assert.Equal(data, await http.GetByteArrayAsync(url, cts.Token));
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1_000_000, 1_000_099);
            using var res = await http.SendAsync(req, cts.Token);
            Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
            Assert.Equal("bytes", res.Headers.AcceptRanges.Single());
            Assert.Equal(data.AsSpan(1_000_000, 100).ToArray(), await res.Content.ReadAsByteArrayAsync(cts.Token));
            // Without the token: nothing.
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://127.0.0.1:{relay.Port}/s/{st.Id}/x/y", cts.Token)).StatusCode);

            // A restart of the server: the source is known again from its state.
            using var again = new StreamRelay(Path.Combine(dir, "state"), makeCurrent: false);
            Assert.Equal(st.Id, again.ByPlaceholder(st.Placeholder)?.Id);
            relay.Drop(st.Id);
            Assert.False(File.Exists(st.Placeholder));
            cts.Cancel();
            await client;
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_client_that_goes_away_makes_the_reads_fail_plainly_after_the_wait()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            using var relay = new StreamRelay(null, makeCurrent: false) { StallTimeout = TimeSpan.FromMilliseconds(300) };
            var st = relay.Create("a.mkv", 1000, dir, null);
            var ex = await Assert.ThrowsAsync<IOException>(() => relay.ReadAsync(st.Id, 0, 10, CancellationToken.None));
            Assert.Contains("stopped sending", ex.Message);
            Assert.False(relay.Put(st.Id, 0, new byte[999]));           // wrong length: not a block of this file
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Segments side by side: with the last request served first, one of them could wait for ever.</summary>
    [Fact]
    public async Task A_read_is_not_overtaken_without_end_by_the_ones_that_come_later()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            using var relay = new StreamRelay(null, makeCurrent: false);
            const int block = StreamRelay.MinBlock;
            var st = relay.Create("a.mkv", 5000L * block, dir, null, block);
            var first = relay.ReadAsync(st.Id, 0, 10, CancellationToken.None);
            var others = new List<Task>();
            for (int i = 1; i <= 20 && !first.IsCompleted; i++)
            {
                for (int j = 0; j < 2; j++) others.Add(relay.ReadAsync(st.Id, (200L * i + 100 * j) * block, 10, CancellationToken.None));
                foreach (var b in await relay.WantsAsync(st.Id, 1, TimeSpan.FromSeconds(5), CancellationToken.None)) Assert.True(relay.Put(st.Id, b, new byte[block]));
                await Task.WhenAny(first, Task.Delay(20));
            }
            Assert.True(first.IsCompleted);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_client_that_sends_other_blocks_is_not_taken_for_gone()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            var stall = TimeSpan.FromSeconds(3);
            using var relay = new StreamRelay(null) { StallTimeout = stall };
            const int block = StreamRelay.MinBlock;
            var st = relay.Create("a.mkv", 500L * block, dir, null, block);
            var before = DateTimeOffset.Now;
            var read = relay.ReadAsync(st.Id, 0, 10, CancellationToken.None);
            for (long i = 300; DateTimeOffset.Now - before < 1.7 * stall; i++)
            {
                relay.Put(st.Id, i, new byte[block]);
                await Task.Delay(200);
            }
            Assert.False(read.IsCompleted);
            Assert.Null(StreamRelay.StalledSince(st.Placeholder, before));
            relay.Put(st.Id, 0, new byte[block]);
            Assert.Equal(10, (await read).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task What_an_absent_client_had_been_asked_for_is_asked_again_for_every_reader()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            using var relay = new StreamRelay(null, makeCurrent: false) { StallTimeout = TimeSpan.FromSeconds(2) };
            const int block = StreamRelay.MinBlock;
            var st = relay.Create("a.mkv", 1000L * block, dir, null, block);
            var one = relay.ReadAsync(st.Id, 0, 10, CancellationToken.None);
            await Task.Delay(1000);
            var two = relay.ReadAsync(st.Id, 500L * block, 10, CancellationToken.None);
            Assert.Equal([0, 500], await relay.WantsAsync(st.Id, 2, TimeSpan.FromSeconds(1), CancellationToken.None));   // never sent
            await Assert.ThrowsAsync<IOException>(() => one);
            Assert.Contains(500, await relay.WantsAsync(st.Id, 2, TimeSpan.FromSeconds(1), CancellationToken.None));
            relay.Put(st.Id, 500, new byte[block]);
            Assert.Equal(10, (await two).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_program_that_closed_its_connection_is_not_a_client_that_went_away()
    {
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            using var relay = new StreamRelay(null) { StallTimeout = TimeSpan.FromSeconds(1) };
            var st = relay.Create("a.mkv", 1000, dir, null);
            var before = DateTimeOffset.Now;
            using (var program = new System.Net.Sockets.TcpClient())
            {
                await program.ConnectAsync(System.Net.IPAddress.Loopback, relay.Port);
                await program.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes($"GET {new Uri(relay.UrlFor(st.Placeholder)!).AbsolutePath} HTTP/1.1\r\n\r\n"));
                Assert.NotEmpty(await relay.WantsAsync(st.Id, 1, TimeSpan.FromSeconds(5), CancellationToken.None));   // it is reading
            }
            await Task.Delay(2000);
            Assert.Null(StreamRelay.StalledSince(st.Placeholder, before));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task FFmpeg_reads_and_seeks_a_streamed_source()
    {
        if (!File.Exists("/usr/bin/ffmpeg") || !File.Exists("/usr/bin/ffprobe")) return;
        var dir = Directory.CreateTempSubdirectory("kna-relay").FullName;
        try
        {
            var src = Path.Combine(dir, "src.mkv");
            var made = await ProcessRunner.RunAsync("/usr/bin/ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=6",
                "-f", "lavfi", "-i", "sine=duration=6", "-c:v", "libx264", "-g", "25", "-c:a", "aac", "-shortest", src]);
            Assert.Equal(0, made.ExitCode);
            var data = await File.ReadAllBytesAsync(src);
            using var relay = new StreamRelay(null);                      // the process's relay: KnA's programs get its URL
            var st = relay.Create("src.mkv", data.Length, Path.Combine(dir, "uploads"), null, StreamRelay.MinBlock);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var client = ServeAsync(relay, st, data, cts.Token);

            // The placeholder is what the job knows; the programs are given the URL.
            var psi = ProcessRunner.CreateStartInfo("/usr/bin/ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", st.Placeholder]);
            Assert.StartsWith("http://127.0.0.1:", psi.ArgumentList[^1]);
            var probe = await ProcessRunner.RunAsync("/usr/bin/ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", st.Placeholder]);
            Assert.Equal(0, probe.ExitCode);
            Assert.InRange(double.Parse(probe.StdOut.Trim(), System.Globalization.CultureInfo.InvariantCulture), 5.5, 6.5);
            var frame = Path.Combine(dir, "frame.png");
            var seek = await ProcessRunner.RunAsync("/usr/bin/ffmpeg", ["-v", "error", "-ss", "4", "-i", st.Placeholder, "-frames:v", "1", frame]);
            Assert.Equal(0, seek.ExitCode);
            Assert.True(new FileInfo(frame).Length > 0);
            cts.Cancel();
            await client;
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_transfer_is_chosen_by_the_servers_room()
    {
        var s = new JobSettings();
        long gb = 1L << 30;
        Assert.Equal(TransferMode.Upload, TransferPlanner.Choose(10 * gb, s, new ServerSpace(100 * gb, true, 0), TransferMode.Automatic).Mode);
        Assert.Equal(TransferMode.Stream, TransferPlanner.Choose(10 * gb, s, new ServerSpace(15 * gb, true, 0), TransferMode.Automatic).Mode);
        Assert.Null(TransferPlanner.Choose(10 * gb, s, new ServerSpace(5 * gb, true, 0), TransferMode.Automatic).Mode);
        // An older server: always the whole upload.
        Assert.Equal(TransferMode.Upload, TransferPlanner.Choose(10 * gb, s, null, TransferMode.Stream).Mode);
        // The person's choice wins when it can work.
        Assert.Equal(TransferMode.Stream, TransferPlanner.Choose(10 * gb, s, new ServerSpace(100 * gb, true, 0), TransferMode.Stream).Mode);
        Assert.Equal(TransferMode.Stream, TransferPlanner.Choose(10 * gb, s, new ServerSpace(15 * gb, true, 0), TransferMode.Upload).Mode);
        // A maximum size makes the result's room known.
        var small = s with { Encoder = s.Encoder with { RateControl = RateControl.TargetSize, TargetSizeMB = 500 } };
        Assert.Equal(TransferMode.Upload, TransferPlanner.Choose(10 * gb, small, new ServerSpace(13 * gb, true, 0), TransferMode.Automatic).Mode);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void Secret_service_keys_agree_on_both_sides_and_secrets_round_trip()
    {
        if (!OperatingSystem.IsLinux()) return;
        var a = new LinuxSecretService.DiffieHellman();
        var b = new LinuxSecretService.DiffieHellman();
        var k1 = a.SharedKey(b.PublicKey);
        Assert.Equal(16, k1.Length);
        Assert.Equal(k1, b.SharedKey(a.PublicKey));
        var session = new LinuxSecretService.Session(null, "/s", k1);
        var (iv, value) = session.Encrypt("pässwörd"u8.ToArray());
        Assert.Equal(16, iv.Length);
        Assert.Equal(0, value.Length % 16);
        Assert.Equal("pässwörd", System.Text.Encoding.UTF8.GetString(new LinuxSecretService.Session(null, "/s", b.SharedKey(a.PublicKey)).Decrypt(iv, value)));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => a.SharedKey([1]));
    }
}

public sealed class StreamMirrorTests
{
    [Fact]
    public void A_streamed_job_says_so_once()
    {
        var job = new KnA.Core.Queue.QueueJob { SourcePath = "x.mkv" };
        var dto = new RemoteJob { Id = job.Id, Status = KnA.Core.Queue.JobStatus.Ready, Stream = new StreamState("s", 0, null, false) };
        RemoteQueue.Mirror(job, dto);
        RemoteQueue.Mirror(job, dto);
        Assert.Equal(1, job.RemoteSummary!.Split('⇅').Length - 1);
    }
}
