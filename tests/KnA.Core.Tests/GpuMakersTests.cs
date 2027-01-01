using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

/// <summary>
/// Every maker of graphics cards the same way, not NVIDIA only: Intel, AMD, Apple, VA-API and Vulkan, integrated cards and
/// two cards in one machine. None of this needs the card: what only a real card proves is the hardware check's job.
/// </summary>
public class GpuMakersTests
{
    private static FfmpegCapabilities Caps(params EncoderCapability[] encoders) => new("test", encoders, true, DateTimeOffset.Now) { Schema = FfmpegCapabilities.CurrentSchema };
    private static EncoderCapability Works(VideoCodec c, EncoderBackend b, bool ten = true) => new(c, b, VideoEncoders.EncoderName(c, b)!, true, true, ten, null);
    private static EncoderCapability Dead(VideoCodec c, EncoderBackend b, string why = "no device") => new(c, b, VideoEncoders.EncoderName(c, b)!, true, false, false, why);

    public static TheoryData<VideoCodec, EncoderBackend> HardwareEncoders()
    {
        var data = new TheoryData<VideoCodec, EncoderBackend>();
        foreach (var b in VideoEncoders.AllBackends.Where(b => b != EncoderBackend.Software))
            foreach (var c in Enum.GetValues<VideoCodec>())
                if (VideoEncoders.Candidates(c, b).Count > 0) data.Add(c, b);
        return data;
    }

    /// <summary>With two cards the default Direct3D adapter can be the other maker's: AMF refuses a device that is not its own.</summary>
    [Theory]
    [InlineData(EncoderBackend.Amf, "0x1002")]
    [InlineData(EncoderBackend.Qsv, "0x8086")]
    public void Windows_decodes_on_the_card_that_encodes(EncoderBackend backend, string vendor)
    {
        Assert.Equal(["-init_hw_device", $"d3d11va=dec:,vendor_id={vendor}", "-hwaccel", "d3d11va", "-hwaccel_device", "dec"], VideoEncoders.D3d11DecodeArgs(backend));
        if (OperatingSystem.IsWindows()) Assert.Equal(VideoEncoders.D3d11DecodeArgs(backend), VideoEncoders.HwDecodeArgs(HardwareDecoding.Auto, backend, null, new VideoStream { Width = 1920, Height = 1080 }));
    }

    [Fact]
    public void An_encoder_with_8_bit_only_is_checked_at_8_bit()
    {
        var caps = Caps(Works(VideoCodec.H264, EncoderBackend.Amf, ten: false), Works(VideoCodec.HEVC, EncoderBackend.Amf, ten: false) with { Error10 = "no Main10" },
            Dead(VideoCodec.AV1, EncoderBackend.Amf), Works(VideoCodec.HEVC, EncoderBackend.Nvenc), Works(VideoCodec.HEVC, EncoderBackend.Software));
        Assert.False(HardwareCheck.TestDepth(caps, VideoCodec.H264, EncoderBackend.Amf));
        Assert.False(HardwareCheck.TestDepth(caps, VideoCodec.HEVC, EncoderBackend.Amf));
        Assert.Null(HardwareCheck.TestDepth(caps, VideoCodec.AV1, EncoderBackend.Amf));
        Assert.True(HardwareCheck.TestDepth(caps, VideoCodec.HEVC, EncoderBackend.Nvenc));
        // A 10-bit job that moves to another encoder says why, not "?".
        var (moved, said) = EncoderFallback.Apply(new JobSettings { Codec = VideoCodec.HEVC, Backend = EncoderBackend.Amf, TenBit = true }, caps);
        Assert.Equal(EncoderBackend.Nvenc, moved.Backend);
        Assert.Contains("no Main10", said!.Message);
    }

    // ---------------------------------------------------------------- 10 bit that only rigaya's encoder makes

    private static FfmpegCapabilities AmdTen(string? mode, params EncoderCapability[] more) =>
        Caps([Works(VideoCodec.HEVC, EncoderBackend.Amf, ten: false) with { Error10 = "Init() failed", Rigaya10 = mode }, .. more]);

    [Fact]
    public void Ten_bit_that_only_rigaya_makes_stays_on_the_card()
    {
        var ten = new JobSettings { Codec = VideoCodec.HEVC, Backend = EncoderBackend.Amf, TenBit = true, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya } };
        var cpu = Works(VideoCodec.HEVC, EncoderBackend.Software);
        var caps = AmdTen("main10", cpu);
        Assert.True(caps.IsUsable(VideoCodec.HEVC, EncoderBackend.Amf, true));
        Assert.Null(caps.Resolve(VideoCodec.HEVC, EncoderBackend.Amf, true));   // FFmpeg's encoder still does not
        Assert.Null(EncoderFallback.Apply(ten, caps).Said);
        Assert.Equal((EncoderBackend.Amf, true), QuickMode.PickEncoder(VideoCodec.HEVC, true, caps));
        // With FFmpeg as the program, or a VCEEncC that does not make it either, the job goes on elsewhere, and says why.
        var ffmpeg = EncoderFallback.Apply(ten with { Encoder = new EncoderOverrides { Program = EncoderProgram.FFmpeg } }, caps);
        Assert.Equal(EncoderBackend.Software, ffmpeg.Settings.Backend);
        Assert.Contains("Init() failed", ffmpeg.Said!.Message);
        Assert.Equal(EncoderBackend.Software, EncoderFallback.Apply(ten, AmdTen(null, cpu)).Settings.Backend);
        // 8 bit is not touched.
        Assert.Null(EncoderFallback.Apply(ten with { TenBit = false }, caps).Said);
    }

    [Fact]
    public void Ten_bit_needs_the_profile_that_says_so()
    {
        static VideoStream V(string codec, int depth, string profile) => new() { Index = 0, Kind = "video", CodecName = codec, BitDepth = depth, Profile = profile };
        Assert.True(RigayaTenBit.Is10Bit(V("hevc", 10, "Main 10")));
        Assert.False(RigayaTenBit.Is10Bit(V("hevc", 10, "Main")));   // players that trust the profile show a broken picture
        Assert.False(RigayaTenBit.Is10Bit(V("hevc", 8, "Main 10")));
        Assert.True(RigayaTenBit.Is10Bit(V("av1", 10, "Main")));
    }

    /// <summary>A stand-in VCEEncC: refuses the named profile, or writes 8 bit and ends well, or does what it is asked.</summary>
    [Theory]
    [InlineData("good", "main10")]
    [InlineData("noprofile", "auto")]
    [InlineData("eight", null)]
    [InlineData("dead", null)]
    public async Task What_rigaya_wrote_is_read_back_not_believed(string kind, string? mode)
    {
        if (!OperatingSystem.IsLinux() || FfmpegLocator.Locate(null, Path.GetTempPath()) is not { } tools) return;
        var dir = Directory.CreateTempSubdirectory("kna-fake-").FullName;
        try
        {
            var exe = Path.Combine(dir, "vceencc");
            File.WriteAllText(exe, $$"""
                #!/bin/sh
                for a in "$@"; do case "$prev" in -o) out="$a";; -i) in="$a";; esac; prev="$a"; done
                case "{{kind}} $*" in dead*|noprofile*main10*) echo "encoder->Init() failed: invalid param." >&2; exit 1;; esac
                exec "{{tools.Ffmpeg}}" -v error -y -i "$in" -c:v libx265 -preset ultrafast -x265-params log-level=none -pix_fmt {{(kind == "eight" ? "yuv420p" : "yuv420p10le")}} "$out"
                """.Replace("\r", ""));
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var caps = await RigayaTenBit.CompleteAsync(AmdTen(null), tools, new Dictionary<EncoderBackend, string> { [EncoderBackend.Amf] = exe }, null, CancellationToken.None);
            Assert.Equal(mode, caps.RigayaOnly(VideoCodec.HEVC, EncoderBackend.Amf));
            var r = await RigayaTenBit.TestAsync(tools, exe, EncoderBackend.Amf, VideoCodec.HEVC, caps, CancellationToken.None);
            Assert.Contains(kind switch { "eight" => "8 bit, Main", "dead" => "Init() failed", _ => "10 bit, Main 10" }, r.Found);
            Assert.Contains("--output-depth 10", r.Log);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Every_maker_has_its_encoders()
    {
        foreach (var b in new[] { EncoderBackend.Nvenc, EncoderBackend.Qsv, EncoderBackend.Amf, EncoderBackend.Vaapi, EncoderBackend.Vulkan })
            Assert.All(new[] { VideoCodec.H264, VideoCodec.HEVC, VideoCodec.AV1 }, c => Assert.NotNull(VideoEncoders.EncoderName(c, b)));
        Assert.Equal(["h264_videotoolbox", "hevc_videotoolbox", "prores_videotoolbox"],
            Enum.GetValues<VideoCodec>().Select(c => VideoEncoders.EncoderName(c, EncoderBackend.VideoToolbox)).OfType<string>());
    }

    /// <summary>Each command names its encoder, sets a quality that gets better with the level, and asks 10 bit only where offered.</summary>
    [Theory]
    [MemberData(nameof(HardwareEncoders))]
    public void Every_hardware_encoder_gets_a_whole_command(VideoCodec codec, EncoderBackend backend)
    {
        var encoder = VideoEncoders.EncoderName(codec, backend)!;
        var commands = EncoderCommandCheck.Commands(codec, backend, encoder);
        Assert.All(commands, c => Assert.Equal(["-c:v", encoder], c.Args.Take(2)));
        Assert.All(commands, c => Assert.Equal(0, c.Args.Count % 2));
        if (VideoEncoders.QualityOption(encoder) is not { } quality) return;
        double Value(QualityLevel q) => VideoEncoders.AutoValues(new VideoEncodeRequest(codec, backend, q, false, ProfileKind.UniversalMkv, 24, false)).Quality!.Value;
        // AMD's and Apple's scales grow with the quality, the others shrink.
        bool higherIsBetter = backend is EncoderBackend.Amf or EncoderBackend.VideoToolbox;
        Assert.True(higherIsBetter ? Value(QualityLevel.VeryHigh) > Value(QualityLevel.Draft) : Value(QualityLevel.VeryHigh) < Value(QualityLevel.Draft), encoder);
        Assert.All(Enum.GetValues<QualityLevel>(), q => Assert.InRange(Value(q), quality.Min, quality.Max));
        if (backend is EncoderBackend.Vaapi or EncoderBackend.Vulkan)
        {
            // Frames go up to the card in the filter chain, with the depth that was asked.
            Assert.DoesNotContain("-pix_fmt", commands[0].Args);
            Assert.EndsWith(",hwupload", VideoEncoders.FilterTail(backend, codec, false));
            Assert.Contains("-init_hw_device", VideoEncoders.GlobalArgs(backend, null));
        }
        else Assert.Equal("nv12", commands[0].Args[commands[0].Args.IndexOf("-pix_fmt") + 1]);
    }

    /// <summary>
    /// The real FFmpeg of this machine: every command for every hardware encoder it has compiled in is held against that
    /// encoder's own options. Ubuntu's FFmpeg has NVIDIA, Intel and VA-API; AMD, Vulkan and Apple are in the packages'
    /// FFmpeg, where the hardware check does the same ("Commands accepted (read without the card)").
    /// </summary>
    [Fact]
    public async Task The_installed_ffmpeg_takes_every_command_of_the_encoders_it_has()
    {
        var dir = Directory.CreateTempSubdirectory("kna-gpu-").FullName;
        try
        {
            if (FfmpegLocator.Locate(null, dir) is not { } tools) return;   // no FFmpeg here: nothing to check
            var compiled = (await HardwareDetector.DescribeAsync(tools.Ffmpeg, false, null, default)).Encoders;
            var refused = new List<string>();
            int commands = 0;
            foreach (var (codec, backend) in HardwareEncoders().Select(r => r.Data))
                foreach (var encoder in VideoEncoders.Candidates(codec, backend).Where(compiled.Contains))
                {
                    var options = await ToolHelp.FfmpegEncoderAsync(tools.Ffmpeg, encoder, 'V');
                    var formats = await ToolHelp.FfmpegEncoderPixelFormatsAsync(tools.Ffmpeg, encoder);
                    Assert.NotEmpty(options);
                    foreach (var (name, args) in EncoderCommandCheck.Commands(codec, backend, encoder))
                    {
                        commands++;
                        refused.AddRange(EncoderCommandCheck.Problems(args, options, formats).Select(p => $"{encoder} ({name}): {p}"));
                    }
                }
            // NVENC's "uhq" tune (HEVC, AV1) came with FFmpeg 7.1 (docs/TODO.md 5.G2): an older FFmpeg, like Ubuntu 24.04's 6.1, has not got it.
            var version = System.Text.RegularExpressions.Regex.Match((await KnA.Core.Processing.ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-version"])).StdOut, @"version n?(\d+)\.(\d+)");
            if (version.Success && (int.Parse(version.Groups[1].Value), int.Parse(version.Groups[2].Value)).CompareTo((7, 1)) < 0)
                refused.RemoveAll(r => r.Contains("_nvenc (tune uhq)"));
            Assert.True(refused.Count == 0, string.Join('\n', refused));
            // The CPU encoders too: the same table, the same check.
            foreach (var codec in Enum.GetValues<VideoCodec>())
                foreach (var encoder in VideoEncoders.Candidates(codec, EncoderBackend.Software).Where(compiled.Contains))
                {
                    var options = await ToolHelp.FfmpegEncoderAsync(tools.Ffmpeg, encoder, 'V');
                    var formats = await ToolHelp.FfmpegEncoderPixelFormatsAsync(tools.Ffmpeg, encoder);
                    foreach (var (name, args) in EncoderCommandCheck.Commands(codec, EncoderBackend.Software, encoder))
                        refused.AddRange(EncoderCommandCheck.Problems(args, options, formats).Select(p => $"{encoder} ({name}): {p}"));
                }
            Assert.True(refused.Count == 0, string.Join('\n', refused));
        }
        finally { Directory.Delete(dir, true); }
    }

    private const string Help = """
        Encoder hevc_test [a test]:
            Supported pixel formats: nv12 p010le
        hevc_test AVOptions:
          -quality           <int>        E..V....... Set the encoding quality preset (from 0 to 10) (default speed)
             speed           5            E..V.......
             quality         0            E..V.......
          -level             <int>        E..V....... (from 1 to 51) (default 30)
          -b                 <int64>      E..VA...... set bitrate (in bits/s) (from 0 to I64_MAX) (default 200000)
          -aud               <boolean>    E..V....... (default false)
          -flags             <flags>      ED.VAS..... (default 0)
             mv4                          E..V....... use four motion vectors per macroblock (MPEG-4)
        """;

    [Fact]
    public void A_wrong_option_value_or_pixel_format_is_found_without_the_card()
    {
        var options = ToolHelp.ParseFfmpeg(Help, 'V');
        var formats = EncoderCommandCheck.PixelFormats(Help);
        Assert.Equal(["nv12", "p010le"], formats);
        List<string> Problems(params string[] args) => EncoderCommandCheck.Problems(args, options, formats);
        Assert.Empty(Problems("-c:v", "hevc_test", "-quality", "quality", "-level", "51", "-b:v", "5000k", "-aud", "1", "-flags", "+mv4", "-pix_fmt", "p010le", "-tag:v", "hvc1", "-q:v", "3"));
        Assert.Equal(["-quality best: not one of speed, quality"], Problems("-quality", "best"));
        Assert.Equal(["-level 52: outside 1…51"], Problems("-level", "52"));
        Assert.Equal(["-qvbr_quality_level: no such option"], Problems("-qvbr_quality_level", "30"));
        Assert.Equal(["-pix_fmt yuv420p: the encoder takes nv12 p010le"], Problems("-pix_fmt", "yuv420p"));
        Assert.Equal(["-flags +mv4+aic: no flag \"aic\""], Problems("-flags", "+mv4+aic"));
        Assert.Equal(["-aud maybe: not a yes / no value"], Problems("-aud", "maybe"));
    }

    /// <summary>What the package's FFmpeg 9.1 refused when the check first read its tables (2026-12-28), kept from coming back.</summary>
    [Fact]
    public void What_the_real_tables_refused_stays_fixed()
    {
        List<string> Bitrate(VideoCodec codec, EncoderBackend backend)
        {
            var args = VideoEncoders.BuildArgs(new VideoEncodeRequest(codec, backend, QualityLevel.Normal, false, ProfileKind.UniversalMkv, 24, false));
            VideoEncoders.ApplyOverrides(args, new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 5000 }, 24);
            return args;
        }
        // Vulkan's H.264 / HEVC / AV1 encoders name their modes in small letters, its FFV1 and VA-API in capitals.
        Assert.Equal("vbr", Bitrate(VideoCodec.HEVC, EncoderBackend.Vulkan)[Bitrate(VideoCodec.HEVC, EncoderBackend.Vulkan).IndexOf("-rc_mode") + 1]);
        Assert.Equal("VBR", Bitrate(VideoCodec.HEVC, EncoderBackend.Vaapi)[Bitrate(VideoCodec.HEVC, EncoderBackend.Vaapi).IndexOf("-rc_mode") + 1]);
        Assert.Equal("VBR", Bitrate(VideoCodec.FFV1, EncoderBackend.Vulkan)[Bitrate(VideoCodec.FFV1, EncoderBackend.Vulkan).IndexOf("-rc_mode") + 1]);
        Assert.Equal(63, VideoEncoders.QualityOption("libvvenc")!.Value.Max);
        Assert.DoesNotContain("uhq", VideoEncoders.TuneValues("h264_nvenc"));
        Assert.Contains("uhq", VideoEncoders.TuneValues("hevc_nvenc"));
        // Quick Sync's VP9 and MPEG-2 have no lookahead; CineForm's third quality is "film1+".
        var lookahead = VideoEncoders.BuildArgs(new VideoEncodeRequest(VideoCodec.VP9, EncoderBackend.Qsv, QualityLevel.Normal, false, ProfileKind.UniversalMkv, 24, false));
        VideoEncoders.ApplyOverrides(lookahead, new EncoderOverrides { Lookahead = 20 }, 24);
        Assert.DoesNotContain("-look_ahead_depth", lookahead);
        Assert.Contains("film1+", VideoEncoders.BuildArgs(new VideoEncodeRequest(VideoCodec.CineForm, EncoderBackend.Software, QualityLevel.AboveNormal, false, ProfileKind.Professional, 24, false)));
    }

    // ---------------------------------------------------------------- which card is taken

    [Fact]
    public void With_an_integrated_and_a_dedicated_card_the_order_is_fixed_and_the_depth_comes_first()
    {
        // Intel integrated + NVIDIA dedicated (the common laptop and desktop pair): NVIDIA.
        var intelNvidia = Caps(Works(VideoCodec.HEVC, EncoderBackend.Qsv), Works(VideoCodec.HEVC, EncoderBackend.Nvenc));
        Assert.Equal((EncoderBackend.Nvenc, true), QuickMode.PickEncoder(VideoCodec.HEVC, true, intelNvidia));
        // AMD integrated + NVIDIA dedicated.
        Assert.Equal(EncoderBackend.Nvenc, QuickMode.PickEncoder(VideoCodec.H264, false, Caps(Works(VideoCodec.H264, EncoderBackend.Amf), Works(VideoCodec.H264, EncoderBackend.Nvenc))).Backend);
        // Intel integrated + AMD dedicated: Quick Sync.
        Assert.Equal(EncoderBackend.Qsv, QuickMode.PickEncoder(VideoCodec.HEVC, true, Caps(Works(VideoCodec.HEVC, EncoderBackend.Amf), Works(VideoCodec.HEVC, EncoderBackend.Qsv))).Backend);
        // An old NVIDIA card without AV1 next to an Intel one with it: the card that makes the codec.
        var av1OnIntel = Caps(Works(VideoCodec.HEVC, EncoderBackend.Nvenc), Dead(VideoCodec.AV1, EncoderBackend.Nvenc), Works(VideoCodec.AV1, EncoderBackend.Qsv));
        Assert.Equal((EncoderBackend.Qsv, true), QuickMode.PickEncoder(VideoCodec.AV1, true, av1OnIntel));
        // The first card makes HEVC in 8 bit only, the second in 10: 10 bit were asked, the second is taken.
        var depth = Caps(Works(VideoCodec.HEVC, EncoderBackend.Nvenc, ten: false), Works(VideoCodec.HEVC, EncoderBackend.Amf));
        Assert.Equal((EncoderBackend.Amf, true), QuickMode.PickEncoder(VideoCodec.HEVC, true, depth));
        Assert.Equal((EncoderBackend.Nvenc, false), QuickMode.PickEncoder(VideoCodec.HEVC, false, depth));
    }

    [Theory]
    [InlineData(EncoderBackend.Qsv)]
    [InlineData(EncoderBackend.Amf)]
    [InlineData(EncoderBackend.VideoToolbox)]
    [InlineData(EncoderBackend.Vaapi)]
    [InlineData(EncoderBackend.Vulkan)]
    [InlineData(EncoderBackend.Nvenc)]
    public void A_single_card_of_any_maker_is_taken_and_the_cpu_when_it_does_not_answer(EncoderBackend backend)
    {
        Assert.Equal((backend, true), QuickMode.PickEncoder(VideoCodec.HEVC, true, Caps(Works(VideoCodec.HEVC, backend))));
        Assert.Equal((backend, false), QuickMode.PickEncoder(VideoCodec.HEVC, true, Caps(Works(VideoCodec.HEVC, backend, ten: false))));
        // Compiled into FFmpeg, but the card or its driver is not there.
        Assert.Equal((EncoderBackend.Software, true), QuickMode.PickEncoder(VideoCodec.HEVC, true, Caps(Dead(VideoCodec.HEVC, backend))));
        var plan = QuickMode.Build(new QuickChoice { Destination = "tv" }, Caps(Works(VideoCodec.HEVC, backend), Works(VideoCodec.H264, backend, ten: false)));
        Assert.Equal(backend, plan.Settings.Backend);
    }

    private static readonly KnA.Core.Media.MediaInfo Film = new()
    {
        Path = "/m/film.mkv", Duration = TimeSpan.FromMinutes(90),
        Video = [new KnA.Core.Media.VideoStream { Index = 0, Kind = "video", CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 24 }],
    };

    private static CompiledJob Compile(JobSettings settings, FfmpegCapabilities caps) => CommandBuilder.Compile(new CompileContext
    {
        Source = Film, Media = new Dictionary<string, KnA.Core.Media.MediaInfo> { [Film.Path] = Film }, Settings = settings, Edit = new(),
        Options = new BuildOptions { Capabilities = caps },
    });

    /// <summary>Seen on a virtual Mac (2027-01-01): an M1 encodes but does not decode AV1, and FFmpeg does not go back to the CPU by itself.</summary>
    [Theory]
    [InlineData("av1", true, true)]
    [InlineData("av1", false, false)]
    [InlineData("av1", null, false)]     // never tried: dav1d always reads it
    [InlineData("h264", false, true)]
    public void A_card_is_asked_to_decode_av1_only_when_it_was_seen_doing_it(string codec, bool? decodes, bool asked)
    {
        var caps = Caps(Works(VideoCodec.HEVC, EncoderBackend.VideoToolbox)) with { Av1Decoding = decodes switch { true => [EncoderBackend.VideoToolbox], false => [], null => null } };
        var film = new KnA.Core.Media.MediaInfo
        {
            Path = "/m/web.mkv", Duration = TimeSpan.FromMinutes(90),
            Video = [new KnA.Core.Media.VideoStream { Index = 0, Kind = "video", CodecName = codec, Width = 1920, Height = 1080, FrameRate = 24 }],
        };
        var job = CommandBuilder.Compile(new CompileContext
        {
            Source = film, Media = new Dictionary<string, KnA.Core.Media.MediaInfo> { [film.Path] = film }, Edit = new(),
            Settings = new JobSettings { Codec = VideoCodec.HEVC, Backend = EncoderBackend.VideoToolbox },
            Options = new BuildOptions { Capabilities = caps },
        });
        Assert.Equal("hevc_videotoolbox", Encoder(job));
        Assert.Equal(asked, job.Plan.Arguments.Contains("-hwaccel"));
    }

    private static string Encoder(CompiledJob job) => job.Plan.Arguments[job.Plan.Arguments.ToList().IndexOf("-c:v") + 1];

    /// <summary>Asked by the user (2026-12-28): no job left standing because its card does not answer.</summary>
    [Theory]
    [InlineData(EncoderBackend.Qsv)]
    [InlineData(EncoderBackend.Amf)]
    [InlineData(EncoderBackend.Vaapi)]
    [InlineData(EncoderBackend.Nvenc)]
    public void A_job_whose_card_does_not_answer_goes_on_with_the_processor_and_says_so(EncoderBackend backend)
    {
        var settings = new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = backend, TenBit = true, Subtitles = SubtitleMode.None };
        var job = Compile(settings, Caps(Dead(VideoCodec.HEVC, backend, "driver too old"), Works(VideoCodec.HEVC, EncoderBackend.Software)));
        Assert.DoesNotContain(job.Issues, i => i.IsError);
        var said = Assert.Single(job.Issues, i => i.Message.Contains("driver too old"));
        Assert.Contains(backend.Display(), said.Message);
        Assert.Contains("much longer", said.Message);
        Assert.Equal("libx265", Encoder(job));
        Assert.Contains("yuv420p10le", job.Plan.Arguments);   // the depth that was asked is kept

        // The card answers: nothing is said, nothing changes.
        var fine = Compile(settings, Caps(Works(VideoCodec.HEVC, backend), Works(VideoCodec.HEVC, EncoderBackend.Software)));
        Assert.Empty(fine.Issues);
        Assert.Equal(VideoEncoders.EncoderName(VideoCodec.HEVC, backend), Encoder(fine));

        // Nothing here makes the codec: the job stops with the reason, as before.
        var nothing = Compile(settings, Caps(Dead(VideoCodec.HEVC, backend, "driver too old")));
        Assert.Contains(nothing.Issues, i => i.IsError && i.Message.Contains("driver too old"));
    }

    [Fact]
    public void Another_card_is_taken_before_the_processor_at_the_same_depth_without_the_first_cards_own_parameters()
    {
        var settings = new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc, TenBit = true, Subtitles = SubtitleMode.None,
            Encoder = new EncoderOverrides { Program = EncoderProgram.FFmpeg, Speed = "p7", Tune = "uhq", Lookahead = 32, Extra = "-spatial-aq 1", KeyframeSeconds = 2 },
        };
        // NVIDIA does not answer, Intel makes 10 bit, AMD only 8: Intel.
        var caps = Caps(Dead(VideoCodec.HEVC, EncoderBackend.Nvenc), Works(VideoCodec.HEVC, EncoderBackend.Amf, ten: false),
            Works(VideoCodec.HEVC, EncoderBackend.Qsv), Works(VideoCodec.HEVC, EncoderBackend.Software));
        var (went, said) = EncoderFallback.Apply(settings, caps);
        Assert.Equal(EncoderBackend.Qsv, went.Backend);
        Assert.Equal(new EncoderOverrides { KeyframeSeconds = 2 }, went.Encoder);
        Assert.Contains("left out", said!.Message);
        Assert.DoesNotContain("much longer", said.Message);
        var job = Compile(settings, caps);
        Assert.Equal("hevc_qsv", Encoder(job));
        Assert.DoesNotContain("p7", job.Plan.Arguments);
        Assert.DoesNotContain("-spatial-aq", job.Plan.Arguments);
        Assert.Equal("48", job.Plan.Arguments[job.Plan.Arguments.ToList().IndexOf("-g") + 1]);

        // A bitrate means the same for every encoder: it is kept. A quality number does not: the level takes its place.
        var bitrate = EncoderFallback.Apply(settings with { Encoder = new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 4000, MaxBitrateKbps = 6000 } }, caps);
        Assert.Equal((RateControl.Bitrate, 4000, 6000), (bitrate.Settings.Encoder.RateControl, bitrate.Settings.Encoder.BitrateKbps, bitrate.Settings.Encoder.MaxBitrateKbps));
        Assert.DoesNotContain("left out", bitrate.Said!.Message);
        var quality = EncoderFallback.Apply(settings with { Encoder = new EncoderOverrides { RateControl = RateControl.Quality, QualityValue = 19 } }, caps);
        Assert.Equal(new EncoderOverrides(), quality.Settings.Encoder);

        // The processor's choice, a remux, and a machine never tested: left alone.
        Assert.Null(EncoderFallback.Apply(settings with { Backend = EncoderBackend.Software }, caps).Said);
        Assert.Null(EncoderFallback.Apply(settings with { Profile = ProfileKind.RemuxMkv }, caps).Said);
        Assert.Null(EncoderFallback.Apply(settings, null).Said);
    }

    // ---------------------------------------------------------------- whose card it is

    [Theory]
    [InlineData("0x10de:0x2c05:nvidia:", GpuMaker.Nvidia)]
    [InlineData("0x8086:0x46a6:i915:", GpuMaker.Intel)]
    [InlineData("0x8086:0x56a0:xe:", GpuMaker.Intel)]
    [InlineData("0x1002:0x1900:amdgpu:", GpuMaker.Amd)]
    [InlineData(@"NVIDIA GeForce GTX 1650|32.0.15.6094|PCI\VEN_10DE&DEV_1F82", GpuMaker.Nvidia)]
    [InlineData(@"Intel(R) UHD Graphics 630|31.0.101.2125|PCI\VEN_8086&DEV_3E92", GpuMaker.Intel)]
    [InlineData(@"AMD Radeon(TM) Graphics|31.0.21921.1000|PCI\VEN_1002&DEV_1638", GpuMaker.Amd)]
    [InlineData("Intel(R) Arc(TM) A380 Graphics|31.0.101.5186|", GpuMaker.Intel)]
    [InlineData("Radeon RX 6600|31.0.24027.1012|", GpuMaker.Amd)]
    [InlineData("NVRM version: NVIDIA UNIX x86_64 Kernel Module  570.86.16", GpuMaker.Nvidia)]
    public void The_maker_of_a_card_is_read_on_windows_and_linux(string line, GpuMaker maker) => Assert.Equal(maker, MachineFingerprint.MakerOf(line));

    [Theory]
    // Mesa's AMD driver file is on every Linux system: it is no card.
    [InlineData("/usr/lib/x86_64-linux-gnu/dri/radeonsi_drv_video.so|123|456")]
    [InlineData("/usr/lib/x86_64-linux-gnu/libnvidia-encode.so.1|1|2")]
    [InlineData(@"Microsoft Basic Display Adapter|10.0.26100.1|ROOT\BasicDisplay")]
    [InlineData("0x1a03:0x2000:ast:")]
    [InlineData("0x1af4:0x1050:virtio-pci:")]
    [InlineData("macOS 15.2 Arm64")]
    public void What_is_no_card_of_the_three_makers_is_none(string line) => Assert.Null(MachineFingerprint.MakerOf(line));

    [Fact]
    public void A_card_without_a_working_encoder_is_said_per_maker()
    {
        var intelAndNvidia = MachineFingerprint.Makers(["0x8086:0x46a6:i915:", "0x10de:0x2c05:nvidia:", "/usr/lib/x86_64-linux-gnu/dri/radeonsi_drv_video.so|1|2"]);
        Assert.Equal([GpuMaker.Nvidia, GpuMaker.Intel], intelAndNvidia.Order());
        // Linux: the Intel card through VA-API is a working card; NVIDIA's encoder does not answer.
        var caps = Caps(Dead(VideoCodec.H264, EncoderBackend.Nvenc, "Cannot load libnvidia-encode.so.1"), Dead(VideoCodec.H264, EncoderBackend.Qsv), Works(VideoCodec.H264, EncoderBackend.Vaapi));
        var broken = Assert.Single(HardwareCheck.Broken(intelAndNvidia, caps, linux: true));
        Assert.Contains("NVENC", broken);
        Assert.Contains("libnvidia-encode", broken);
        // Windows has no VA-API: there the same Intel card counts as not answering.
        Assert.Equal(2, HardwareCheck.Broken(intelAndNvidia, caps, linux: false).Count);
        // No card of a maker: its encoders failing is nothing to tell (FFmpeg has them all compiled in).
        Assert.Empty(HardwareCheck.Broken([], Caps(Dead(VideoCodec.H264, EncoderBackend.Amf), Dead(VideoCodec.H264, EncoderBackend.Nvenc)), linux: true));
    }

    // ---------------------------------------------------------------- VA-API with two cards

    /// <summary>A stand-in FFmpeg with VA-API encoders that encode only on the second render node (the first card has none).</summary>
    private static string FakeFfmpeg(string dir, string workingNode, string name = "ffmpeg")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, $$"""
            #!/bin/sh
            case "$*" in
              *-version*) echo "ffmpeg version test"; exit 0;;
              *-encoders*) echo " V....D h264_vaapi           H.264/AVC (VAAPI) (codec h264)"; echo " V....D hevc_vaapi           H.265/HEVC (VAAPI) (codec hevc)"; echo " V....D libx264              H.264"; exit 0;;
              *-filters*|*-demuxers*|*-protocols*) exit 0;;
              *vaapi=va:{{workingNode}}*) exit 0;;
              *vaapi*) echo "Failed to initialise VAAPI connection: -1 (unknown libva error)." >&2; exit 1;;
              *) exit 0;;
            esac
            """.Replace("\r", ""));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task The_render_node_that_encodes_is_found_without_a_path_to_type()
    {
        if (OperatingSystem.IsWindows()) return;   // VA-API is Linux's
        var dir = Directory.CreateTempSubdirectory("kna-vaapi-").FullName;
        try
        {
            string first = Path.Combine(dir, "renderD128"), second = Path.Combine(dir, "renderD129");
            File.WriteAllText(first, "");
            File.WriteAllText(second, "");
            string ffmpeg = FakeFfmpeg(dir, second), deaf = FakeFfmpeg(dir, "/nowhere", "ffmpeg-deaf");
            // A script just written can be "busy" for an instant while another test starts a program (Linux, ETXTBSY).
            async Task<FfmpegCapabilities> Detect(string exe, string? named, params string[] nodes)
            {
                for (int attempt = 0; ; attempt++)
                    try { return await HardwareDetector.DetectAsync(exe, [], named, nodes, null, default); }
                    catch (System.ComponentModel.Win32Exception) when (attempt < 10) { await Task.Delay(200); }
            }

            var caps = await Detect(ffmpeg, null, first, second);
            Assert.Equal(second, caps.VaapiDevice);
            Assert.True(caps.IsUsable(VideoCodec.H264, EncoderBackend.Vaapi, false));
            Assert.True(caps.IsUsable(VideoCodec.HEVC, EncoderBackend.Vaapi, true));

            // A container that was given only the second card's node.
            Assert.Equal(second, (await Detect(ffmpeg, null, second)).VaapiDevice);

            // A node named in Settings is the person's choice: no other is tried.
            var named = await Detect(ffmpeg, first, first, second);
            Assert.Null(named.VaapiDevice);
            Assert.False(named.IsUsable(VideoCodec.H264, EncoderBackend.Vaapi, false));
            Assert.Contains("VAAPI", named.Find(VideoCodec.H264, EncoderBackend.Vaapi)!.Error);

            // No node encodes: nothing is found and the encoder is not offered.
            var none = await Detect(deaf, null, first, second);
            Assert.Null(none.VaapiDevice);
            Assert.False(none.IsUsable(VideoCodec.H264, EncoderBackend.Vaapi, false));
        }
        finally { Directory.Delete(dir, true); }
    }
}
