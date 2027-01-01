using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Pictures of an odd size: one rule for every path, nothing cut, resampled or shifted.</summary>
public class EvenSizeTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    [Theory]
    [InlineData(null, 854, 482)]
    [InlineData("yuv420p10le", 854, 482)]
    [InlineData("yuv422p10le", 854, 481)]   // 4:2:2 halves the colours across only
    [InlineData("p210le", 854, 481)]
    [InlineData("yuv444p10le", 853, 481)]
    [InlineData("gbrp12le", 853, 481)]
    public void The_size_follows_what_the_format_can_hold(string? written, int width, int height) =>
        Assert.Equal((width, height), EvenSize.For(853, 481, written));

    private static MediaInfo Web(int width, int height, string format = "yuv420p", string codec = "vp9") => FfprobeParser.Parse("/m/web.webm", $$"""
        {"format":{"duration":"10.0","format_name":"webm"},"streams":[{"index":0,"codec_type":"video","codec_name":"{{codec}}","width":{{width}},"height":{{height}},
        "pix_fmt":"{{format}}","sample_aspect_ratio":"1:1","r_frame_rate":"25/1","avg_frame_rate":"25/1","color_range":"pc","color_space":"smpte170m"}]}
        """);

    private static CompiledJob Compile(MediaInfo m, JobSettings s, BuildOptions? o = null, PreviewRequest? preview = null, bool pipe = false) =>
        CommandBuilder.Compile(new CompileContext { Source = m, Settings = s, Options = o ?? new BuildOptions(), Preview = preview, Chunk = pipe ? new ChunkRequest(0, 5) { Y4m = true } : null });

    private static readonly JobSettings Hevc = new() { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Resolution = 0 };

    [Theory]
    [InlineData(EncoderBackend.Software, EncoderProgram.FFmpeg)]
    [InlineData(EncoderBackend.Nvenc, EncoderProgram.FFmpeg)]
    [InlineData(EncoderBackend.Amf, EncoderProgram.FFmpeg)]
    [InlineData(EncoderBackend.Qsv, EncoderProgram.FFmpeg)]
    [InlineData(EncoderBackend.Nvenc, EncoderProgram.Rigaya)]
    [InlineData(EncoderBackend.Amf, EncoderProgram.Rigaya)]
    [InlineData(EncoderBackend.Qsv, EncoderProgram.Rigaya)]
    public void No_card_decodes_an_odd_size_and_nothing_resizes_it(EncoderBackend backend, EncoderProgram program)
    {
        var s = Hevc with { Backend = backend, Encoder = new EncoderOverrides { Program = program } };
        var tools = new Dictionary<EncoderBackend, string> { [backend] = "/t/enc" };
        foreach (var mode in new[] { HardwareDecoding.Auto, HardwareDecoding.Always })
        {
            var o = new BuildOptions { HardwareDecoding = mode, RigayaEncoders = program == EncoderProgram.Rigaya ? tools : new Dictionary<EncoderBackend, string>() };
            bool pipe = program == EncoderProgram.Rigaya;
            var job = Compile(Web(853, 481), s, o);
            CompiledJob[] odd = [Compile(Web(853, 481), s, o, null, pipe), Compile(Web(853, 481), s, o, new PreviewRequest(PreviewKind.Frame, 1)), Compile(Web(853, 481), s, o, new PreviewRequest(PreviewKind.Clip, 1))];
            Assert.All(odd, j =>
            {
                var line = string.Join(' ', j.Plan.Arguments);
                Assert.DoesNotContain("-hwaccel", line);
                Assert.DoesNotContain("852", line);
                Assert.Contains("pad=854:482", line);
            });
            Assert.Contains(job.Issues, x => !x.IsError && x.Message.Contains("854×482"));
            Assert.All(odd[1..], j => Assert.DoesNotContain(j.Issues, x => x.Message.Contains("854×482")));
            if (program == EncoderProgram.Rigaya)
            {
                // What is written to the user is what happens: the processor decodes.
                Assert.False(job.Rigaya!.CardDecodes);
                Assert.DoesNotContain(job.Gpu!.Steps, x => x.Name == "GPU decoding");
                Assert.Contains(job.Issues, x => x.Message.Contains("decoded and filtered on the CPU"));
            }
        }
        // An even size still goes to the card.
        if (backend == EncoderBackend.Nvenc) Assert.Contains("-hwaccel", Compile(Web(854, 480), s, new BuildOptions { RigayaEncoders = tools }, null, program == EncoderProgram.Rigaya).Plan.Arguments);
    }

    [Fact]
    public void The_card_is_named_when_it_decodes_for_ffmpeg()
    {
        var s = Hevc with { Backend = EncoderBackend.Nvenc, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya }, VideoFilters = new VideoFilterSettings { Custom = "eq=saturation=1.2" } };
        CompiledJob Job(HardwareDecoding mode, bool pipe = false) => Compile(Web(1280, 720), s, new BuildOptions { HardwareDecoding = mode, RigayaEncoders = new Dictionary<EncoderBackend, string> { [EncoderBackend.Nvenc] = "/t/enc" } }, null, pipe);
        var card = Job(HardwareDecoding.Auto);
        Assert.Contains("-hwaccel", Job(HardwareDecoding.Auto, true).Plan.Arguments);
        Assert.Contains(card.Gpu!.Steps, x => x.Name == "GPU decoding" && x.Place == StepPlace.Gpu);
        Assert.Contains(card.Issues, x => x.Message.Contains("the GPU decodes and encodes"));
        var cpu = Job(HardwareDecoding.Off);
        Assert.DoesNotContain("-hwaccel", Job(HardwareDecoding.Off, true).Plan.Arguments);
        Assert.Contains(cpu.Gpu!.Steps, x => x.Name == "Decoding" && x.Place == StepPlace.CpuFfmpeg);
    }

    [Fact]
    public void Each_format_gets_only_what_it_needs()
    {
        string Line(ProResProfile profile, int width = 853, int height = 481) =>
            string.Join(' ', Compile(Web(width, height), new JobSettings { Profile = ProfileKind.Professional, Codec = VideoCodec.ProRes, Resolution = 0, Pro = new ProSettings { ProRes = profile } }).Plan.Arguments);
        Assert.Contains("pad=854:481", Line(ProResProfile.Hq));
        Assert.DoesNotContain("pad=", Line(ProResProfile.Hq, 854));
        Assert.DoesNotContain("pad=", Line(ProResProfile.P4444));
        // A resize brings its own even size; a rotation swaps the two sides first.
        var small = string.Join(' ', Compile(Web(1921, 1081), Hevc with { Resolution = 480 }).Plan.Arguments);
        Assert.Contains("pad=1922:1082", small);
        Assert.Matches("scale=[0-9]*[02468]:[0-9]*[02468]:", small);
        var turned = string.Join(' ', Compile(Web(853, 480), Hevc with { VideoFilters = new VideoFilterSettings { Orientation = 90 } }).Plan.Arguments);
        Assert.Contains("pad=480:854", turned);
    }

    /// <summary>Through the real FFmpeg, every source pixel stays where it was with its own value; the colours the file declares too.</summary>
    [FfmpegTheory]
    [InlineData("yuv420p", 853, 480)]
    [InlineData("yuv420p", 854, 481)]
    [InlineData("yuv420p", 853, 481)]
    [InlineData("yuv420p10le", 853, 481)]
    [InlineData("yuv422p", 853, 480)]
    [InlineData("yuv422p", 854, 481)]
    [InlineData("yuv422p", 853, 481)]
    [InlineData("yuv444p", 853, 480)]
    [InlineData("yuv444p", 854, 481)]
    [InlineData("yuv444p", 853, 481)]
    public async Task Every_pixel_stays_as_it_was(string format, int width, int height)
    {
        async Task Ffmpeg(params string[] args)
        {
            var r = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", .. args]);
            Assert.True(r.ExitCode == 0, r.StdErr);
        }
        string name = Path.Combine(fx.Dir, $"odd-{format}-{width}x{height}"), src = name + ".mkv";
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=854x482:rate=25:duration=0.08", "-vf",
            $"format=yuv444p,crop={width}:{height}:0:0:exact=1,format={format},setparams=range=pc:colorspace=smpte170m", "-c:v", "ffv1", src);
        var prober = new MediaProber(fx.Tools!.Ffprobe);
        var v = (await prober.ProbeAsync(src)).PrimaryVideo!;
        Assert.Equal((width, height), (v.Width, v.Height));
        var (w, h) = EvenSize.For(width, height, null);
        await Ffmpeg("-i", src, "-filter_complex", "[0:v]" + EvenSize.Filter(v, w, h, v), "-c:v", "ffv1", name + "-even.mkv");
        var even = (await prober.ProbeAsync(name + "-even.mkv")).PrimaryVideo!;
        Assert.Equal((w, h, format), (even.Width, even.Height, even.PixelFormat));
        Assert.Equal(1.0, even.SampleAspectRatio, 3);
        if (format != "yuv444p") Assert.Equal(("pc", "smpte170m"), (even.ColorRange, even.ColorSpace));

        await Ffmpeg("-i", src, "-f", "rawvideo", name + ".a");
        await Ffmpeg("-i", name + "-even.mkv", "-f", "rawvideo", name + ".b");
        byte[] a = File.ReadAllBytes(name + ".a"), b = File.ReadAllBytes(name + ".b");
        var (sx, sy) = EvenSize.Chroma(format);
        int bytes = v.BitDepth > 8 ? 2 : 1, oa = 0, ob = 0;
        while (ob < b.Length)
            for (int plane = 0; plane < 3; plane++)
            {
                int Side(int size, int step) => plane == 0 ? size : (size + step - 1) / step;
                int wa = Side(width, sx), ha = Side(height, sy), wb = Side(w, sx), hb = Side(h, sy);
                for (int y = 0; y < hb; y++)
                    for (int x = 0; x < wb * bytes; x++)
                    {
                        // Past the edge: its last column, its last row.
                        int column = Math.Min(x / bytes, wa - 1) * bytes + x % bytes;
                        if (a[oa + Math.Min(y, ha - 1) * wa * bytes + column] != b[ob + y * wb * bytes + x]) Assert.Fail($"plane {plane}, {x}×{y}");
                    }
                oa += wa * ha * bytes;
                ob += wb * hb * bytes;
            }
        Assert.Equal(a.Length, oa);
    }

    /// <summary>The whole command, for each chroma an encoder writes: it runs, at the size said.</summary>
    [FfmpegTheory]
    [InlineData(VideoCodec.H264, ProResProfile.Hq, 854, 482)]
    [InlineData(VideoCodec.ProRes, ProResProfile.Hq, 854, 481)]
    [InlineData(VideoCodec.ProRes, ProResProfile.P4444, 853, 481)]
    public async Task The_encode_comes_out_at_the_size_said(VideoCodec codec, ProResProfile profile, int width, int height)
    {
        var src = Path.Combine(fx.Dir, $"web-{codec}-{profile}.mkv");
        var g = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=854x482:rate=25:duration=0.4",
            "-vf", "format=yuv444p,crop=853:481:0:0:exact=1,format=yuv420p", "-c:v", "ffv1", src]);
        Assert.True(g.ExitCode == 0, g.StdErr);
        var prober = new MediaProber(fx.Tools.Ffprobe);
        // A crop on top: the bars are counted from the picture's own edges.
        foreach (var crop in new CropSettings?[] { null, new CropSettings { Top = 20, Bottom = 20 } })
        {
            var job = CommandBuilder.Compile(new CompileContext
            {
                Source = await prober.ProbeAsync(src), ForcedOutputPath = src + ".out.mkv",
                Settings = new JobSettings { Profile = codec == VideoCodec.ProRes ? ProfileKind.Professional : ProfileKind.UniversalMkv, Codec = codec, Resolution = 0, TenBit = false, Pro = new ProSettings { ProRes = profile }, VideoFilters = new VideoFilterSettings { Crop = crop } },
            });
            Assert.False(job.HasErrors, string.Join("\n", job.Issues.Select(x => x.Message)));
            var r = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-y", .. job.Plan.Arguments.Where(x => x != "-n")]);
            Assert.True(r.ExitCode == 0, r.StdErr);
            var v = (await prober.ProbeAsync(src + ".out.mkv")).PrimaryVideo!;
            Assert.Equal((width, height - (crop is null ? 0 : 40)), (v.Width, v.Height));
            Assert.Equal(1.0, v.SampleAspectRatio, 3);
        }
    }
}
