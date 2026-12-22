using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

public class Foobar2000CompanionTests
{
    /// <summary>A stand-in for foo_kna: answers hello, and decodes any file to one second of a 24-bit stereo sine.</summary>
    private sealed class FakeComponent : IAsyncDisposable
    {
        public string Pipe { get; } = "kna-test-" + Guid.NewGuid().ToString("N")[..8];
        public bool FailMidway { get; set; }
        public bool OldComponent { get; set; }
        public List<string> Decoded { get; } = [];
        public List<string> Dsps { get; } = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public FakeComponent() => _loop = Task.Run(LoopAsync);

        private async Task LoopAsync()
        {
            NamedPipeServerStream Listen() => new(Pipe, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var next = Listen();
            while (!_stop.IsCancellationRequested)
            {
                await using var p = next;
                try { await p.WaitForConnectionAsync(_stop.Token); } catch (OperationCanceledException) { return; }
                // before this one closes: with no instance left the socket goes away on Unix, resetting whoever is connecting
                next = Listen();
                var line = new List<byte>();
                var one = new byte[1];
                while (await p.ReadAsync(one) == 1 && one[0] != '\n') line.Add(one[0]);
                using var req = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString([.. line]));
                async Task Say(object o) => await p.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o) + "\n"));
                if (req.RootElement.GetProperty("op").GetString() == "hello") { await Say(new { ok = true, v = 1, component = "test", foobar2000 = "2.26", dspPresets = new[] { "Upsample" } }); continue; }
                if (req.RootElement.GetProperty("op").GetString() is "tags" or "settags")
                {
                    // the fake format: the file is its tags, as JSON
                    var file = req.RootElement.GetProperty("path").GetString()!;
                    var tags = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(file))!;
                    if (OldComponent) { await Say(new { ok = false, error = "unknown request" }); continue; }
                    if (req.RootElement.TryGetProperty("meta", out var set))
                    {
                        foreach (var m in set.EnumerateObject())
                            if (m.Value.GetArrayLength() == 0) tags.Remove(m.Name); else tags[m.Name] = m.Value.Deserialize<string[]>()!;
                        File.WriteAllText(file, JsonSerializer.Serialize(tags));
                    }
                    await Say(new { ok = true, length = 2.0, meta = tags });
                    continue;
                }
                lock (Decoded) Decoded.Add(req.RootElement.GetProperty("path").GetString()!);
                var dsp = req.RootElement.TryGetProperty("dsp", out var d) ? d.GetString() : null;
                if (dsp is not null) lock (Dsps) Dsps.Add(dsp);
                await Say(new
                {
                    ok = true, rate = 44100, channels = 2, mask = 3, bits = 24, @float = false, lossless = true, length = 1.0, codec = "OptimFROG", dsp,
                    meta = new Dictionary<string, string[]> { ["TITLE"] = ["Ofr Song"], ["ARTIST"] = ["A", "B"], ["TRACKNUMBER"] = ["1"], ["ALBUM"] = ["Odd Formats"] },
                });
                var block = new byte[4410 * 2 * 4];
                for (int b = 0, frame = 0; b < 10; b++)
                {
                    for (int i = 0; i < 4410; i++, frame++)
                    {
                        // values on the 24-bit grid, as foobar2000 gives an integer source
                        var v = (float)(Math.Round(Math.Sin(frame * 2 * Math.PI * 440 / 44100) * 0.5 * 8388608) / 8388608);
                        BinaryPrimitives.WriteSingleLittleEndian(block.AsSpan(i * 8), v);
                        BinaryPrimitives.WriteSingleLittleEndian(block.AsSpan(i * 8 + 4), -v);
                    }
                    var len = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(len, block.Length);
                    await p.WriteAsync(len); await p.WriteAsync(block);
                    if (FailMidway && b == 4) break;
                }
                await p.WriteAsync(new byte[4]);
                await Say(FailMidway ? new { ok = false, error = "Unsupported format or corrupted file" } : new { ok = true });
                await p.FlushAsync();
            }
        }

        public async ValueTask DisposeAsync() { _stop.Cancel(); try { await _loop; } catch (OperationCanceledException) { } }
    }

    private static (string Dir, string Root, string File) Album()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fb2k-").FullName;
        var root = Directory.CreateDirectory(Path.Combine(dir, "Odd Formats")).FullName;
        var file = Path.Combine(root, "01 song.ofr");
        File.WriteAllBytes(file, System.Text.Encoding.ASCII.GetBytes("OFR not really, FFmpeg cannot read this"));
        return (dir, root, file);
    }

    [Fact]
    public async Task A_file_only_foobar2000_reads_is_decoded_through_foo_kna_losslessly_with_its_tags()
    {
        var (dir, root, file) = Album();
        var old = MusicRunner.Foobar2000Link;
        await using var fake = new FakeComponent();
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            MusicRunner.Foobar2000Link = async (_, ct) =>
            {
                var c = new Foobar2000Companion(fake.Pipe);
                return await c.HelloAsync(TimeSpan.FromSeconds(5), ct) is not null ? (c, null) : (null, "no fake");
            };
            var s = new MusicSettings { Format = MusicFormat.Flac, OutputFolder = Path.Combine(dir, "out") };
            var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, [file], s) };
            await JobRunner.RunAsync(job, new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(dir, "data")), new ProcessGroup(), _ => { }), CancellationToken.None);

            Assert.True(job.Status == JobStatus.Done, job.Log);
            Assert.Equal([file], fake.Decoded);
            Assert.Contains("foobar2000 decoded 01 song.ofr: OptimFROG", job.Log);
            var output = job.Music!.Tracks[0].Output!;
            var probe = await MusicProbe.ProbeAsync(tools.Ffprobe, output, CancellationToken.None);
            Assert.Equal(44100, probe.SampleRate);
            Assert.Equal(24, probe.Bits);
            Assert.Equal(1.0, probe.Duration.TotalSeconds, 2);
            Assert.Equal("Ofr Song", probe.Tag("title"));
            Assert.Equal("A;B", probe.Tag("artist"));
            Assert.Equal("Odd Formats", probe.Tag("album"));
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_decode_that_fails_midway_is_an_error_on_its_track_never_a_short_file()
    {
        var (dir, root, file) = Album();
        var old = MusicRunner.Foobar2000Link;
        await using var fake = new FakeComponent { FailMidway = true };
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((new Foobar2000Companion(fake.Pipe), null));
            var s = new MusicSettings { Format = MusicFormat.Flac, OutputFolder = Path.Combine(dir, "out") };
            var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, [file], s) };
            await JobRunner.RunAsync(job, new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(dir, "data")), new ProcessGroup(), _ => { }), CancellationToken.None);

            Assert.Equal(JobStatus.Error, job.Status);
            Assert.Contains("Unsupported format or corrupted file", job.Music!.Tracks[0].Message);
            Assert.False(Directory.Exists(Path.Combine(dir, "out")) && Directory.EnumerateFiles(Path.Combine(dir, "out"), "*.flac", SearchOption.AllDirectories).Any());
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Without_foobar2000_the_track_says_what_would_read_it()
    {
        var (dir, root, file) = Album();
        var old = MusicRunner.Foobar2000Link;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((null, "foobar2000 was not found (Settings → foobar2000)."));
            var s = new MusicSettings { Format = MusicFormat.Flac, OutputFolder = Path.Combine(dir, "out") };
            var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, [file], s) };
            await JobRunner.RunAsync(job, new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(dir, "data")), new ProcessGroup(), _ => { }), CancellationToken.None);

            Assert.Equal(JobStatus.Error, job.Status);
            Assert.Contains("foo_kna", job.Music!.Tracks[0].Message);
            Assert.Contains("Settings → foobar2000", job.Music.Tracks[0].Message);
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_wav_writer_keeps_24_bit_samples_exactly()
    {
        var dir = Directory.CreateTempSubdirectory("kna-wav-").FullName;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var wav = Path.Combine(dir, "x.wav");
            var samples = new byte[3 * 4];
            float[] values = [0.5f, -1f, 1f / 8388608];
            for (int i = 0; i < 3; i++) BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(i * 4), values[i]);
            await using (var w = new WavWriter(wav, 48000, 1, 0, 24, false)) w.WriteFloat(samples);
            var bytes = await File.ReadAllBytesAsync(wav);
            Assert.Equal(104 + 9, bytes.Length - 1);   // header + 3 samples of 3 bytes + pad byte
            Assert.Equal([0x00, 0x00, 0x40, 0x00, 0x00, 0x80, 0x01, 0x00, 0x00], bytes[104..113]);
            var probe = await MusicProbe.ProbeAsync(tools.Ffprobe, wav, CancellationToken.None);
            Assert.Equal(48000, probe.SampleRate);
            Assert.Equal(24, probe.Bits);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Tags_of_formats_only_foobar2000_reads_are_written_and_undone_through_foo_kna()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fb2ktags-").FullName;
        var old = MusicRunner.Foobar2000Link;
        await using var fake = new FakeComponent();
        try
        {
            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((new Foobar2000Companion(fake.Pipe), null));
            var tak = Path.Combine(dir, "01.tak");
            var original = JsonSerializer.Serialize(new Dictionary<string, string[]> { ["TITLE"] = ["perché"], ["ALBUM ARTIST"] = ["X"], ["TRACKNUMBER"] = ["1/9"], ["COMMENT"] = ["mine"] });
            File.WriteAllText(tak, original);
            var foobar = new FoobarTags(null, always: false);
            var read = Assert.Single(await AutoTagger.ReadAsync(AutoTagger.FilesOf(dir), null, foobar));
            Assert.Equal(("perché", "X", 1, 2.0), (read.Title, read.AlbumArtist, read.Track, read.Seconds));

            (string, Dictionary<string, string[]>)[] plan = [(tak, new() { ["TITLE"] = ["Così \"so\""], ["ALBUMARTIST"] = ["Y"], ["TRACKTOTAL"] = ["9"] })];
            var undo = new TagUndoStore(Path.Combine(dir, "data"));
            Assert.Empty(await AutoTagger.WriteAsync(plan, undo, "x", foobar: foobar));
            var now = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(tak))!;
            Assert.Equal(["Così \"so\""], now["TITLE"]);
            Assert.Equal(["Y"], now["ALBUM ARTIST"]);
            Assert.Equal(["9"], now["TOTALTRACKS"]);
            Assert.Equal(["mine"], now["COMMENT"]);   // what KnA does not touch stays

            Assert.Empty(await undo.UndoAsync(Assert.Single(undo.List()).Id, foobar));
            Assert.Equal(JsonSerializer.Deserialize<Dictionary<string, string[]>>(original)!.OrderBy(k => k.Key), JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(tak))!.OrderBy(k => k.Key));

            fake.OldComponent = true;   // foo_kna 1.1: said, the file untouched
            var before = File.ReadAllText(tak);
            Assert.Contains("foo_kna", Assert.Single(await AutoTagger.WriteAsync(plan, undo, "x", foobar: foobar)));
            Assert.Equal(before, File.ReadAllText(tak));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Without_foobar2000_KnA_writes_the_tags_itself_and_says_it_except_where_it_cannot()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fb2ktags-").FullName;
        var old = MusicRunner.Foobar2000Link;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((null, "no foobar2000"));
            string flac = Path.Combine(dir, "a.flac"), tak = Path.Combine(dir, "b.tak");
            Assert.Equal(0, (await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=d=1", "-c:a", "flac", flac])).ExitCode);
            File.WriteAllText(tak, "{}");
            var foobar = new FoobarTags(null, always: true);
            var problems = await AutoTagger.WriteAsync([(flac, new() { ["TITLE"] = ["T"] }), (tak, new() { ["TITLE"] = ["T"] })], null, "x", foobar: foobar);
            Assert.Contains("b.tak", Assert.Single(problems));
            Assert.Contains("no foobar2000", problems[0]);
            Assert.Contains("no foobar2000", foobar.Note);
            Assert.Equal(["T"], TagFields.Read(flac, ["TITLE"])["TITLE"]);
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task With_a_foobar2000_dsp_every_track_goes_through_it_and_without_foobar2000_none_is_converted()
    {
        var dir = Directory.CreateTempSubdirectory("kna-fb2kdsp-").FullName;
        var old = MusicRunner.Foobar2000Link;
        await using var fake = new FakeComponent();
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;
            var root = Directory.CreateDirectory(Path.Combine(dir, "Album")).FullName;
            var flac = Path.Combine(root, "01 a.flac");
            Assert.Equal(0, (await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=d=1", "-c:a", "flac", flac])).ExitCode);
            var s = new MusicSettings { Format = MusicFormat.Flac, OutputFolder = Path.Combine(dir, "out"), Foobar2000Dsp = "Upsample" };
            var c = new Foobar2000Companion(fake.Pipe);
            Assert.Equal(["Upsample"], (await c.HelloAsync(TimeSpan.FromSeconds(5), CancellationToken.None))!.DspPresets);

            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((c, null));
            var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, [flac], s) };
            await JobRunner.RunAsync(job, new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(dir, "data")), new ProcessGroup(), _ => { }), CancellationToken.None);
            Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Log);
            Assert.Equal([flac], fake.Decoded);       // FFmpeg reads FLAC, but the DSP was asked for
            Assert.Equal(["Upsample"], fake.Dsps);
            Assert.Contains("foobar2000 DSP \"Upsample\"", job.Log);

            MusicRunner.Foobar2000Link = (_, _) => Task.FromResult<(Foobar2000Companion?, string?)>((null, "foobar2000 was not found (Settings → foobar2000)."));
            var none = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, [flac], s with { OutputFolder = Path.Combine(dir, "out2") }) };
            await JobRunner.RunAsync(none, new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(dir, "data")), new ProcessGroup(), _ => { }), CancellationToken.None);
            Assert.Equal(JobStatus.Error, none.Status);
            Assert.Contains("Upsample", none.Music!.Tracks[0].Message);
        }
        finally { MusicRunner.Foobar2000Link = old; Directory.Delete(dir, true); }
    }
}
