using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

public class RigayaArgsTests
{
    private static VideoStream Video(HdrInfo? hdr = null) => new()
    {
        Index = 0, Kind = "video", CodecName = "hevc", Width = 3840, Height = 2160, FrameRate = 23.976, BitDepth = 10, Hdr = hdr ?? HdrInfo.Sdr,
    };
    private static readonly VideoStream Uhd = Video();

    private static MediaInfo Media(VideoStream v) => new()
    {
        Path = "/m/film.mkv", Duration = TimeSpan.FromMinutes(100),
        Video = [v], Audio = [new AudioStream { Index = 1, Kind = "audio", CodecName = "ac3", Channels = 6, Language = "ita" }],
    };

    private static CompileContext Ctx(MediaInfo m, JobSettings s, JobEdit? edit = null) => new()
    {
        Source = m, Media = new Dictionary<string, MediaInfo> { [m.Path] = m }, Settings = s, Edit = edit ?? new(),
        Options = new BuildOptions { RigayaEncoders = new Dictionary<EncoderBackend, string> { [EncoderBackend.Nvenc] = "/t/NVEncC64" } },
    };

    private static readonly JobSettings Nvencc = new()
    {
        Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc, Resolution = 0, Subtitles = SubtitleMode.None,
        Hdr = HdrMode.Preserve, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya },
    };

    [Fact]
    public void Encoder_options_follow_quality_and_hand_set_values()
    {
        var hdr = new HdrPlan();
        var a = RigayaEncoders.EncoderArgs(EncoderBackend.Nvenc, VideoCodec.HEVC, QualityLevel.Normal, true, new(), 24, hdr, Uhd, false);
        Assert.Equal(["-c", "hevc", "--qvbr", "25", "-u", "P4", "--tune", "hq", "--aq", "--lookahead", "32", "--output-depth", "10", "--profile", "main10"], a.Take(15));
        var b = RigayaEncoders.EncoderArgs(EncoderBackend.Qsv, VideoCodec.AV1, QualityLevel.VeryHigh, false,
            new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 9000, MaxBitrateKbps = 15000, KeyframeSeconds = 10, Extra = "--tune perceptual" }, 25, hdr, Uhd, false);
        Assert.Equal(["-c", "av1", "--vbr", "9000", "--max-bitrate", "15000", "-u", "best", "--output-depth", "8", "--gop-len", "250"], b.Take(12));
        Assert.Equal(["--tune", "perceptual"], b.TakeLast(2));
        var c = RigayaEncoders.EncoderArgs(EncoderBackend.Amf, VideoCodec.HEVC, QualityLevel.High, false, new(), 25, hdr, Uhd, false);
        Assert.Contains("20:22:24", c);   // HEVC on VCEEncC: CQP with I < P < B
    }

    [Theory]
    // Nothing declared: as players guess, a wide film without its black bars included.
    [InlineData(1280, 536, null, null, null, null, "bt709 bt709 bt709 limited")]
    [InlineData(720, 576, null, null, null, null, "smpte170m smpte170m smpte170m limited")]
    // Declared: kept, whatever the size.
    [InlineData(854, 480, "bt709", "bt709", "bt709", "tv", "bt709 bt709 bt709 limited")]
    [InlineData(1920, 1080, "bt470bg", "bt470bg", "smpte170m", "pc", "bt470bg smpte170m bt470bg full")]
    [InlineData(3840, 2160, "bt2020nc", null, null, "tv", "bt2020 bt2020-10 bt2020nc limited")]
    // A name the encoders do not take.
    [InlineData(1920, 1080, "gbr", "unknown", "unknown", null, "bt709 bt709 bt709 limited")]
    public void The_encoder_is_told_the_colours_the_source_has(int width, int height, string? matrix, string? primaries, string? transfer, string? range, string told)
    {
        var v = new VideoStream { Kind = "video", CodecName = "h264", Width = width, Height = height, FrameRate = 25, ColorSpace = matrix, ColorPrimaries = primaries, ColorTransfer = transfer, ColorRange = range };
        var plan = CommandBuilder.Compile(Ctx(Media(v), Nvencc)).Rigaya!;
        foreach (var a in new[] { plan.NativeArgs!.ToList(), plan.EncoderArgs.ToList() })
            Assert.Equal(told, string.Join(' ', new[] { "--colorprim", "--transfer", "--colormatrix", "--colorrange" }.Select(o => a[a.IndexOf(o) + 1])));
        var y4m = CommandBuilder.Compile(Ctx(Media(v), Nvencc) with { Chunk = new ChunkRequest(0, 20) { Y4m = true } }).Plan.Arguments.ToList();
        Assert.Equal(range == "pc", y4m[y4m.IndexOf("-filter_complex") + 1].Contains("scale=out_range=pc,format=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("bt470bg", "pc", "setparams=colorspace=bt470bg:range=pc")]
    [InlineData("bt709", null, "setparams=colorspace=bt709")]
    [InlineData(null, null, null)]
    [InlineData("gbr", "pc", null)]
    public void A_script_gets_back_the_colours_of_the_file_it_reads(string? matrix, string? range, string? filter)
    {
        var source = Media(new VideoStream { Kind = "video", CodecName = "h264", Width = 1280, Height = 720, FrameRate = 25, ColorSpace = matrix, ColorRange = range });
        var script = new MediaInfo { Path = "/w/job.vpy", Duration = source.Duration, Video = [new VideoStream { Kind = "video", CodecName = "rawvideo", Width = 1280, Height = 720, FrameRate = 25 }] };
        var job = Nvencc with { Backend = EncoderBackend.Software, Encoder = new EncoderOverrides() };
        var tracks = new List<TrackPlan> { new() { File = script.Path, Stream = 0, Kind = "video" } };
        foreach (bool y4m in new[] { false, true })
        {
            var ctx = Ctx(source, job, new JobEdit { Tracks = tracks }) with
            {
                Media = new Dictionary<string, MediaInfo> { [source.Path] = source, [script.Path] = script },
                Chunk = y4m ? new ChunkRequest(0, 20) { Y4m = true } : null,
            };
            var a = CommandBuilder.Compile(ctx).Plan.Arguments.ToList();
            var graph = a[a.IndexOf("-filter_complex") + 1];
            if (filter is null) Assert.DoesNotContain("setparams", graph);
            else Assert.Contains("]" + filter, graph);
            Assert.Equal(y4m && matrix != "gbr" && range == "pc", graph.Contains("scale=out_range=pc", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(EncoderBackend.Amf, "h264", true, true)]
    [InlineData(EncoderBackend.Amf, "h264", false, false)]
    [InlineData(EncoderBackend.Nvenc, "h264", true, false)]
    [InlineData(EncoderBackend.Nvenc, "vc1", true, true)]
    [InlineData(EncoderBackend.Nvenc, "vc1", false, false)]
    public void Uneven_frames_an_encoder_reads_wrong_come_from_ffmpeg(EncoderBackend backend, string codec, bool variable, bool pipe)
    {
        var v = new VideoStream { Kind = "video", CodecName = codec, Width = 1280, Height = 720, FrameRate = 25, VariableFrameRate = variable };
        var ctx = Ctx(Media(v), Nvencc with { Backend = backend }) with { Options = new BuildOptions { RigayaEncoders = new Dictionary<EncoderBackend, string> { [backend] = "/t/enc" } } };
        Assert.Equal(pipe, CommandBuilder.Compile(ctx).Rigaya!.NativeArgs is null);
    }

    [Theory]
    [InlineData(853, 480, true)]
    [InlineData(854, 481, true)]
    [InlineData(854, 480, false)]
    public void A_picture_of_an_odd_size_comes_from_ffmpeg(int width, int height, bool pipe)
    {
        var v = new VideoStream { Kind = "video", CodecName = "vp9", Width = width, Height = height, FrameRate = 25 };
        Assert.Equal(pipe, CommandBuilder.Compile(Ctx(Media(v), Nvencc)).Rigaya!.NativeArgs is null);
    }

    [Fact]
    public void Plain_hdr_source_is_read_by_the_encoder_with_dolby_vision_from_kna_rpu()
    {
        var dv = Video(new HdrInfo { Format = HdrFormat.Hdr10, DolbyVisionProfile = 8, DolbyVisionCompatibility = 1, MaxCll = 1000, MaxFall = 400 });
        var ctx = Ctx(Media(dv), Nvencc with { Resolution = 1080 }) with
        {
            Hdr = new HdrEnvironment(true, false, true, true),
            HdrFiles = new HdrSideFiles("/w/RPU.kept.bin", "/w/hdr10plus.json", "/w/RPU.bin"),
        };
        var job = CommandBuilder.Compile(ctx);
        Assert.False(job.HasErrors, string.Join("\n", job.Issues.Select(i => i.Message)));
        var r = Assert.IsType<RigayaPlan>(job.Rigaya);
        var n = Assert.IsAssignableFrom<IReadOnlyList<string>>(r.NativeArgs);
        Assert.Equal(["--avhw", "-i", "/m/film.mkv", "--output-res", "1920x1080", "--vpp-resize", "lanczos3"], n.Take(7));
        Assert.Contains("--master-display", n);
        // The encoder numbers the frames it reads itself: the uncut RPU; the FFmpeg pipe gets the frames already cut.
        Assert.Equal("/w/RPU.bin", n[n.ToList().IndexOf("--dolby-vision-rpu") + 1]);
        Assert.Equal("8.1", n[n.ToList().IndexOf("--dolby-vision-profile") + 1]);
        Assert.Equal("/w/RPU.kept.bin", r.EncoderArgs[r.EncoderArgs.ToList().IndexOf("--dolby-vision-rpu") + 1]);
        Assert.DoesNotContain("--parallel", n);
        Assert.Equal("video.mkv", n[^1]);
        Assert.Equal(HdrCarry.Encoder, job.Hdr.DolbyVision);
    }

    [Fact]
    public void Filters_and_trim_run_on_the_gpu_inside_the_encoder()
    {
        var m = Media(Uhd);
        var job = CommandBuilder.Compile(Ctx(m, Nvencc with
        {
            Resolution = 1080,
            VideoFilters = new VideoFilterSettings { Denoise = FilterStrength.Light, Deband = FilterStrength.Medium, Sharpen = FilterStrength.Light, Deinterlace = DeinterlaceMode.Force, Crop = new CropSettings(0, 140, 0, 140) },
        }));
        var n = job.Rigaya!.NativeArgs!.ToList();
        Assert.Null(job.Rigaya.PipeReason);
        Assert.Equal(["--avhw", "-i", "/m/film.mkv"], n.Take(3));
        Assert.Equal("luma_spatial=2,chroma_spatial=1.5,luma_temporal=3,chroma_temporal=2.25", n[n.IndexOf("--vpp-hqdn3d") + 1]);   // = FFmpeg's hqdn3d light
        Assert.Equal("range=15,thre=15,dither=15", n[n.IndexOf("--vpp-deband") + 1]);
        Assert.Equal("sharpness=0.3", n[n.IndexOf("--vpp-cas") + 1]);
        Assert.Equal("0,140,0,140", n[n.IndexOf("--crop") + 1]);
        Assert.Equal("1920x940", n[n.IndexOf("--output-res") + 1]);   // 3840×1880 after the crop
        Assert.Equal("lanczos3", n[n.IndexOf("--vpp-resize") + 1]);
        Assert.Contains("--vpp-bwdif", n);
        Assert.True(job.Gpu!.AllOnGpu);

        var trimmed = CommandBuilder.Compile(Ctx(m, Nvencc, new JobEdit { TrimStart = 10, TrimEnd = 20 }));
        var t = trimmed.Rigaya!.NativeArgs!.ToList();
        Assert.Equal("240:479", t[t.IndexOf("--trim") + 1]);   // frames 10 s × 23.976 … 20 s, exact
        Assert.Equal(10, trimmed.Rigaya.TrimStart);
        var toEnd = CommandBuilder.Compile(Ctx(m, Nvencc, new JobEdit { TrimStart = 10 })).Rigaya!.NativeArgs!.ToList();
        Assert.Equal("240:0", toEnd[toEnd.IndexOf("--trim") + 1]);

        // A variable frame rate can't be cut by frame number: FFmpeg reads and trims, and KnA says why.
        var vfr = new VideoStream { Index = 0, Kind = "video", CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 29.97, VariableFrameRate = true };
        var piped = CommandBuilder.Compile(Ctx(Media(vfr), Nvencc with { Codec = VideoCodec.H264 }, new JobEdit { TrimStart = 10, TrimEnd = 20 }));
        Assert.Null(piped.Rigaya!.NativeArgs);
        Assert.Contains("variable", piped.Rigaya.PipeReason);
        Assert.Contains(piped.Gpu!.Steps, x => x.Place == StepPlace.CpuFfmpeg);
        Assert.Contains(piped.Issues, x => !x.IsError && x.Message.Contains("FFmpeg's help"));

        var y4m = CommandBuilder.Compile(Ctx(m, Nvencc) with { Chunk = new ChunkRequest(10, 20) { Y4m = true } });
        var a = y4m.Plan.Arguments.ToList();
        Assert.Equal(["-f", "yuv4mpegpipe", "pipe:1"], a.TakeLast(3));
        Assert.DoesNotContain("out_range", a[a.IndexOf("-filter_complex") + 1]);
        Assert.Equal("pipe:2", a[a.IndexOf("-progress") + 1]);
        Assert.Equal("yuv420p10le", a[a.IndexOf("-pix_fmt") + 1]);
        Assert.Contains("format=yuv420p10le", a[a.IndexOf("-filter_complex") + 1]);
        Assert.DoesNotContain("hevc_nvenc", a);
    }

    [Fact]
    public void Missing_encoder_is_an_error_and_ffmpeg_program_is_untouched()
    {
        var m = Media(Uhd);
        var missing = CommandBuilder.Compile(Ctx(m, Nvencc) with { Options = new BuildOptions() });
        Assert.Contains(missing.Issues, i => i.IsError && i.Message.Contains("NVEncC"));
        var ffmpeg = CommandBuilder.Compile(Ctx(m, Nvencc with { Encoder = new() { Program = EncoderProgram.FFmpeg } }));
        Assert.Null(ffmpeg.Rigaya);
        Assert.Contains("hevc_nvenc", ffmpeg.Plan.Arguments);
    }

    [Fact]
    public void Gpu_first_auto_picks_the_installed_rigaya_encoder_and_falls_back_to_ffmpeg()
    {
        var m = Media(Uhd);
        var auto = Nvencc with { Encoder = new() };
        Assert.Equal(EncoderProgram.Auto, auto.Encoder.Program);
        Assert.NotNull(CommandBuilder.Compile(Ctx(m, auto)).Rigaya);
        // Not installed: FFmpeg's GPU encoder, no error.
        var none = CommandBuilder.Compile(Ctx(m, auto) with { Options = new BuildOptions() });
        Assert.False(none.HasErrors);
        Assert.Null(none.Rigaya);
        Assert.Contains("hevc_nvenc", none.Plan.Arguments);
        Assert.Equal(EncoderProgram.Rigaya, RigayaEncoders.Resolve(auto, [EncoderBackend.Nvenc]));
        Assert.Equal(EncoderProgram.FFmpeg, RigayaEncoders.Resolve(auto, []));
        // H.264 on the CPU: never.
        Assert.False(RigayaEncoders.Wanted(auto with { Backend = EncoderBackend.Software }, [EncoderBackend.Nvenc]));
    }

    [Fact]
    public void Status_lines_become_progress()
    {
        var p = RigayaEncoders.ParseProgress("[42.5%] 1234 frames: 245.67 fps, 5432 kb/s, remain 0:01:23, GPU 45%", TimeSpan.FromSeconds(100), 24);
        Assert.NotNull(p);
        Assert.Equal(42.5, p!.Position.TotalSeconds, 3);
        Assert.Equal(1234, p.Frame);
        Assert.Equal(245.67, p.Fps, 2);
        Assert.Null(RigayaEncoders.ParseProgress("NVEncC (x64) 8.0 (r3000) by rigaya", TimeSpan.Zero, 24));
    }
}

public class RigayaRunTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    /// <summary>A stand-in for NVEncC (no NVIDIA GPU here): FFmpeg encodes what the real encoder would read.</summary>
    internal static void WriteFakeEncoder(string data, string ffmpeg, bool failNative, double times = 0, double misses = 0, int step = 1, bool refuseBFrames = false, string native = "null", string piped = "null")
    {
        var dir = Path.Combine(AppPaths.Tools(data), "nvencc");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "nvencc");
        // times: slowed down to that many times real time, so it can be stopped halfway; what is ready is written at once.
        var pace = times > 0 ? FormattableString.Invariant($"-readrate {times}") : "";
        // misses: follows the bitrate it is given, but by this much too high (as a hardware encoder on a short clip).
        // step: only moves in steps of this many kb/s, so a small cut gives the same file.
        var rate = misses > 0 ? "-b:v ${kb}k -minrate ${kb}k -maxrate ${kb}k -bufsize ${kb}k" : "";
        // native, piped: a filter that spoils what is read one way or the other. The colours it is told are written, not applied.
        var enc = $"-c:v libx264 -preset ultrafast -bf 3 -g 48 {rate} -cluster_time_limit 1000 -flush_packets 1 -x264-params range=$range:colormatrix=$matrix:colorprim=$prim";
        File.WriteAllText(path, $$"""
            #!/bin/sh
            out=""; in=""; y4m=0; prev=""; trim=""; kb=1000; range=tv; matrix=undef; prim=undef
            for a in "$@"; do
              case "$prev" in -o) out="$a";; -i) in="$a";; --trim) trim="$a";; --colorrange) [ "$a" = full ] && range=pc;; --colormatrix) matrix="$a";; --colorprim) prim="$a";; --vbr) kb=$(((a + {{step - 1}}) / {{step}} * {{step}} * {{(int)(misses * 100)}} / 100));; esac
              [ "$a" = "--y4m" ] && y4m=1
              prev="$a"
            done
            {{(refuseBFrames ? "case \" $* \" in *' -b 0 '*) ;; *) echo 'avout: Error: Failed to write video frame: Invalid argument.' >&2; exit 1;; esac" : "")}}
            echo "[50.0%] 100 frames: 250.00 fps, 1000 kb/s, remain 0:00:01" >&2
            if [ $y4m = 1 ]; then exec "{{ffmpeg}}" -v error -y {{pace}} -f yuv4mpegpipe -i - -vf "{{piped}}" {{enc}} "$out"; fi
            {{(failNative ? "echo 'avhw: unsupported' >&2; exit 3" : "")}}
            vf="{{native}}"
            if [ -n "$trim" ]; then
              first="${trim%%:*}"; last="${trim##*:}"
              if [ "$last" = "0" ]; then vf="select=gte(n\\,$first),setpts=N/FRAME_RATE/TB"; else vf="select=between(n\\,$first\\,$last),setpts=N/FRAME_RATE/TB"; fi
            fi
            exec "{{ffmpeg}}" -v error -y {{pace}} -i "$in" -map 0:v:0 -vf "$vf" {{enc}} "$out"
            """.Replace("\r", ""));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Video_from_the_external_encoder_is_muxed_with_audio(bool failNative, bool trim)
    {
        if (fx.Tools is null || !OperatingSystem.IsLinux()) return;
        var src = Path.Combine(fx.Dir, "rigaya-src.mkv");
        if (!File.Exists(src))
        {
            var g = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=10",
                "-f", "lavfi", "-i", "sine=duration=10", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", src]);
            Assert.Equal(0, g.ExitCode);
        }
        var data = Path.Combine(fx.Dir, $"data-rigaya-{failNative}-{trim}");
        WriteFakeEncoder(data, fx.Tools.Ffmpeg, failNative);
        using var q = new QueueService(new SettingsStore(data), restoreQueue: false);
        q.Settings.HardwareDecoding = HardwareDecoding.Off;
        q.Settings.OutputDirectory = data;
        q.SaveSettings();
        var job = Assert.Single(q.AddPaths([src], new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc, TenBit = false, Resolution = 0,
            Subtitles = SubtitleMode.None, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya },
        }));
        if (trim) await q.SetEditAsync(job.Id, new JobEdit { TrimStart = 2, TrimEnd = 6 });
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        Assert.Contains(failNative ? "FFmpeg pipe" : "GPU reader", job.Log);   // a trim is done by the encoder too (--trim)
        if (trim && !failNative) Assert.Contains("--trim 50:149", job.Log);
        if (failNative) Assert.Contains("did not finish while reading the source itself", job.Log);
        var m = await new MediaProber(fx.Tools.Ffprobe).ProbeAsync(job.OutputPath!);
        Assert.Single(m.Audio);
        Assert.InRange(m.Duration.TotalSeconds, trim ? 3.8 : 9.8, trim ? 4.3 : 10.3);
        var frames = await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-count_frames", "-select_streams", "v:0",
            "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", job.OutputPath!]);
        Assert.Equal(trim ? 100 : 250, int.Parse(frames.StdOut.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>The check's videos through a stand-in for NVEncC, which writes the colours it is told and does not convert: right, or said.</summary>
public class RigayaSourceTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private const string Even = "setpts=N/30/TB";   // what VCEEncC made of a screen recording on a card

    [Theory]
    [InlineData("phone.mp4", "null", "null", true, JobStatus.Warning)]
    [InlineData("web.mp4", "null", "null", false, JobStatus.Done)]
    [InlineData("web.webm", "null", "null", true, JobStatus.Warning)]
    [InlineData("anime.mkv", "null", "null", false, JobStatus.Done)]
    [InlineData("screen.mp4", "null", "null", false, JobStatus.Done)]
    [InlineData("check.wmv", "null", "null", true, JobStatus.Warning)]
    // The times lost while reading: found out, and FFmpeg reads.
    [InlineData("screen.mp4", Even, "null", true, JobStatus.Done)]
    // Lost both ways: never in silence.
    [InlineData("screen.mp4", Even, "setpts=PTS/2", true, JobStatus.Warning)]
    public async Task What_comes_out_is_what_went_in(string file, string native, string piped, bool pipe, JobStatus status)
    {
        if (fx.Tools is null || !OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateTempSubdirectory("kna-rigaya-").FullName;
        try
        {
            var data = Path.Combine(dir, "data");
            RigayaRunTests.WriteFakeEncoder(data, fx.Tools.Ffmpeg, failNative: false, native: native, piped: piped);
            using var q = new QueueService(new SettingsStore(data), restoreQueue: false);
            q.Settings.HardwareDecoding = HardwareDecoding.Off;
            q.Settings.OutputDirectory = Path.Combine(dir, "out");
            q.SaveSettings();
            // After the queue, which clears the work folders of other runs when it starts.
            using var check = new HardwareCheck(new SettingsStore(data), dir, TextWriter.Null, null);
            var src = await check.SourceClipAsync(fx.Tools, HardwareCheck.SourceClips().Single(c => c.File == file), default);
            var job = Assert.Single(q.AddPaths([src], new JobSettings
            {
                Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Backend = EncoderBackend.Nvenc, TenBit = false, Resolution = 0,
                Subtitles = SubtitleMode.None, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya },
            }));
            var done = new TaskCompletionSource();
            q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
            q.Start();
            await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
            Assert.True(job.Status == status, job.Status + " " + job.Message + "\n" + job.Log);
            Assert.Equal(pipe, job.Log.Contains("FFmpeg pipe", StringComparison.Ordinal));
            Assert.Equal(native != "null", job.Log.Contains("s of video instead of", StringComparison.Ordinal));
            bool lost = piped != "null";
            Assert.Equal(lost, job.LostSomething);
            var prober = new MediaProber(fx.Tools.Ffprobe);
            var wrong = new List<string>();
            await check.CompareLookAsync(fx.Tools, wrong, await prober.ProbeAsync(src), await prober.ProbeAsync(job.OutputPath!), default);
            Assert.True(lost == wrong.Count > 0, $"{check.LastLook:0.0} {string.Join("; ", wrong)}\n{job.Log}");
            if (file == "check.wmv")
            {
                // 48 pictures, two frames each: the last one too.
                var n = await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-count_packets", "-select_streams", "v:0", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", job.OutputPath!]);
                Assert.InRange(int.Parse(n.StdOut.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture), 95, 97);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>An encoder without its card: its commands are read, and the ones that hang at the end neither hide a refusal nor are waited for one by one.</summary>
public class RigayaSyntaxTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    [FfmpegTheory]
    [InlineData("", CheckState.Ok)]
    [InlineData("echo 'Error: Invalid value' >&2; ", CheckState.Failed)]
    public async Task Hanging_commands_wait_together(string says, CheckState state)
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateTempSubdirectory("kna-syntax-").FullName;
        try
        {
            var data = Path.Combine(dir, "data");
            var exe = Path.Combine(AppPaths.Tools(data), "nvencc", "nvencc");
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, $$"""
                #!/bin/sh
                case "$*" in
                  *radius=none*) echo 'Error: Invalid value "none"' >&2; exit 1;;
                  *"-c av1"*) {{says}}exec sleep 60;;
                  *) echo "no device" >&2; exit 1;;
                esac
                """.Replace("\r", ""));
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var check = new HardwareCheck(new SettingsStore(data), dir, TextWriter.Null, null);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await check.SyntaxCheckAsync(fx.Tools! with { NvencC = exe }, EncoderBackend.Nvenc, "film.mkv", default);
            var r = Assert.Single(check.Results);
            Assert.True(r.State == state, r.Detail);
            Assert.Contains(state == CheckState.Ok ? "never ended" : "AV1", r.Detail);
            int hang = RigayaProfiles.For(EncoderBackend.Nvenc, VideoCodec.AV1).Count;
            Assert.True(hang > 2);
            Assert.InRange(sw.Elapsed.TotalSeconds, 4, hang * 5 - 1);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>The before/after frame of a GPU filter: FFmpeg cuts the frames, the encoder filters them.</summary>
public class RigayaFilterFrameTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private async Task<(QueueService Queue, QueueJob Job)> JobAsync(string name, string script)
    {
        // One keyframe, at the start, as in a short film: the encoder's own --seek finds none after it. Grey level = 20 + 2 per frame.
        var src = Path.Combine(fx.Dir, "one-key.mkv");
        if (!File.Exists(src))
        {
            var g = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "color=black:size=320x180:rate=25:duration=4",
                "-vf", "format=yuv420p,geq=lum='20+2*N':cb=128:cr=128", "-c:v", "libx264", "-g", "500", "-sc_threshold", "0", "-crf", "5", src]);
            Assert.True(g.ExitCode == 0, g.StdErr);
        }
        var data = Path.Combine(fx.Dir, "data-frame-" + name);
        var dir = Path.Combine(AppPaths.Tools(data), "nvencc");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "nvencc");
        File.WriteAllText(exe, script.Replace("\r", ""));
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var q = new QueueService(new SettingsStore(data), restoreQueue: false);
        return (q, Assert.Single(q.AddPaths([src], new JobSettings { Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc })));
    }

    private static readonly FilterPreviewRequest Unsharp = new() { Seconds = 3, Vpp = "--vpp-unsharp radius=4,weight=1" };

    [FfmpegFact]
    public async Task The_frame_is_the_one_asked_for_also_far_from_a_keyframe()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Stands in for the encoder: brighter by 40 when the filter is asked.
        var (q, job) = await JobAsync("ok", $$"""
            #!/bin/sh
            vf=null
            for a in "$@"; do
              case "$prev" in -o) out="$a";; -i) in="$a";; esac
              case "$a" in --seek) echo "failed to initialize file reader(s)." >&2; exit 1;; --vpp-unsharp) vf="lutyuv=y=val+40";; esac
              prev="$a"
            done
            exec "{{fx.Tools!.Ffmpeg}}" -v error -y -i "$in" -vf "$vf" -c:v libx264 -qp 1 "$out"
            """);
        using var _ = q;
        async Task<double> Grey(bool after)
        {
            var png = await q.Preview.FilterFrameAsync(job.Id, Unsharp, after);
            var raw = Path.Combine(fx.Dir, $"grey-{after}.yuv");
            var r = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-i", png, "-vf", "scale=out_range=tv,format=yuv420p,scale=16:16", "-frames:v", "1", "-f", "rawvideo", raw]);
            Assert.True(r.ExitCode == 0, r.StdErr);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(png)!, "*.y4m"));
            return File.ReadAllBytes(raw).Take(256).Average(b => b);
        }
        Assert.InRange(await Grey(false), 168, 172);   // frame 75: 20 + 2 * 75
        Assert.InRange(await Grey(true), 207, 213);
    }

    [FfmpegFact]
    public async Task A_failure_carries_the_command_and_all_the_encoder_said()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (q, job) = await JobAsync("ko", """
            #!/bin/sh
            echo "Failed to allocate a surface." >&2
            echo "some detail" >&2
            echo "Finished with error in NVEncC." >&2
            exit 1
            """);
        using var _ = q;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => q.Preview.FilterFrameAsync(job.Id, Unsharp, true));
        Assert.Equal("Failed to allocate a surface.", ex.Message);
        Assert.Contains("--vpp-unsharp", ex.ToString());
        Assert.Contains("some detail", ex.ToString());
    }

    [Fact]
    public void Only_a_deinterlacer_is_told_the_field_order()
    {
        var film = new VideoStream { Index = 0, Kind = "video", CodecName = "hevc", BitDepth = 10, FieldOrder = "bb" };
        var (cut, reader) = PreviewService.FilterFrameInput(film, ["--vpp-unsharp"], "x");
        Assert.Contains("yuv420p10le", cut);
        Assert.Equal(["--y4m", "-i", "x.y4m", "--interlace", "progressive"], reader);
        Assert.Equal("bff", PreviewService.FilterFrameInput(film, ["--vpp-yadif", "--vpp-unsharp"], "x").Reader[^1]);
        // NVDEC's deinterlacer lives in the GPU's decoder: it needs a coded file.
        (cut, reader) = PreviewService.FilterFrameInput(film, ["--vpp-deinterlace"], "x");
        Assert.Equal("--avhw", reader[0]);
        Assert.Equal(cut[^1], reader[2]);
    }
}

public class RigayaBFrameTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private static readonly VideoStream Hd = new() { Index = 0, Kind = "video", CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 24 };
    private static string? B(VideoCodec codec, EncoderOverrides o, EncoderBackend backend = EncoderBackend.Nvenc)
    {
        var a = RigayaEncoders.EncoderArgs(backend, codec, QualityLevel.Normal, false, o, 24, new HdrPlan(), Hd, false);
        return a.IndexOf("-b") is >= 0 and var i ? a[i + 1] : a.IndexOf("--bframes") is >= 0 and var j ? a[j + 1] : null;
    }

    /// <summary>NVEncC cannot write exactly one B-frame, which NVIDIA's quick H.264 presets choose.</summary>
    [Fact]
    public void Nvencc_never_gets_exactly_one_b_frame()
    {
        foreach (var speed in new[] { "P1", "P2", "P3" }) Assert.Equal("3", B(VideoCodec.H264, new() { Speed = speed }));
        Assert.Null(B(VideoCodec.H264, new() { Speed = "P4" }));
        Assert.Null(B(VideoCodec.HEVC, new() { Speed = "P3" }));
        Assert.Equal("0", B(VideoCodec.H264, new() { Speed = "P3", BFrames = 0 }));
        Assert.Equal("2", B(VideoCodec.H264, new() { BFrames = 1 }));
        Assert.Equal("2", B(VideoCodec.HEVC, new() { Extra = "--bframes 1" }));
        Assert.Equal("1", B(VideoCodec.AV1, new() { BFrames = 1 }));
        Assert.Equal("1", B(VideoCodec.HEVC, new() { BFrames = 1 }, EncoderBackend.Qsv));
        Assert.True(RigayaEncoders.AsksOneBFrame(EncoderBackend.Nvenc, VideoCodec.H264, new() { BFrames = 1 }));
        Assert.False(RigayaEncoders.AsksOneBFrame(EncoderBackend.Nvenc, VideoCodec.H264, new() { BFrames = 1, Extra = "-b 3" }));
        Assert.Equal(["--avhw", "-i", "a", "-b", "0", "-o", "v"], RigayaEncoders.WithoutBFrames(["--avhw", "-i", "a", "-b", "3", "-o", "v"]));
    }

    /// <summary>A driver whose preset leads there anyway: the job is finished without B-frames, by the same reader.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Frames_out_of_order_are_encoded_again_without_b_frames(bool pipe)
    {
        if (fx.Tools is null || !OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateDirectory(Path.Combine(fx.Dir, $"rigaya-order-{pipe}")).FullName;
        var src = Path.Combine(dir, "film.mkv");
        var g = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=3", "-c:v", "libx264", "-preset", "ultrafast", src]);
        Assert.True(g.ExitCode == 0, g.StdErr);
        RigayaRunTests.WriteFakeEncoder(dir, fx.Tools.Ffmpeg, failNative: pipe, refuseBFrames: true);
        using var q = new QueueService(new SettingsStore(dir), restoreQueue: false);
        q.Settings.HardwareDecoding = HardwareDecoding.Off;
        q.Settings.OutputDirectory = Path.Combine(dir, "out");
        q.SaveSettings();
        var job = Assert.Single(q.AddPaths([src], new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Backend = EncoderBackend.Nvenc, TenBit = false, Resolution = 0,
            Subtitles = SubtitleMode.None, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya, Speed = "P5" },
        }));
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        Assert.Contains("without them", job.Log);
        Assert.Equal(pipe, job.Log.Contains("FFmpeg pipe", StringComparison.Ordinal));
    }
}

/// <summary>An encode of NVEncC / QSVEncC / VCEEncC stopped halfway goes on after its last whole GOP.</summary>
public class RigayaResumeTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    [Fact]
    public void Only_what_is_whole_is_kept_of_an_interrupted_encode()
    {
        static List<(double, bool)> P(params (int Frame, bool Key)[] x) => [.. x.Select(f => (Math.Round(f.Frame / 24.0, 3), f.Key))];
        // File order I P B B | I P B: the second GOP is not whole.
        Assert.Equal(4, RigayaRunner.WholeFrames(P((0, true), (3, false), (1, false), (2, false), (4, true), (6, false), (5, false)), 24));
        // An open GOP: frame 3 is written after the keyframe and shown before it, so the encode goes back one keyframe more.
        Assert.Equal(2, RigayaRunner.WholeFrames(P((0, true), (1, false), (2, true), (4, true), (3, false), (5, false)), 24));
        Assert.Equal(0, RigayaRunner.WholeFrames(P((0, true), (1, false), (2, false)), 24));    // one GOP, unfinished
        Assert.Equal(0, RigayaRunner.WholeFrames([], 24));
        // Half the frames (inverse telecine, a filter of the user): the count says nothing about the source.
        Assert.Equal(-1, RigayaRunner.WholeFrames(P((0, true), (2, false), (4, true), (6, false)), 24));
        // Two hours of 23.976, times in whole milliseconds.
        double rate = 24000 / 1001.0;
        var film = Enumerable.Range(0, 172_700).Select(i => (Math.Round(i / rate, 3), i % 240 == 0)).ToList();
        Assert.Equal(172_560, RigayaRunner.WholeFrames(film, rate));
    }

    [Fact]
    public void The_encoder_skips_the_frames_already_encoded()
    {
        Assert.Equal(["--avhw", "-i", "a", "--trim", "500:0", "-o", "v"], RigayaEncoders.SkipFrames(["--avhw", "-i", "a", "-o", "v"], 500));
        Assert.Equal(["--trim", "740:999", "-o", "v"], RigayaEncoders.SkipFrames(["--trim", "240:999", "-o", "v"], 500));
        Assert.Equal(["--trim", "740:0", "-o", "v"], RigayaEncoders.SkipFrames(["--trim", "240:0", "-o", "v"], 500));
        Assert.Equal(["-i", "a", "-o", "v"], RigayaEncoders.SkipFrames(["-i", "a", "-o", "v"], 0));
    }

    /// <summary>Every frame of the source has a grey of its own among its neighbours: one lost, doubled or moved is seen.</summary>
    [Theory]
    [InlineData(false, false, ".mkv")]
    [InlineData(false, true, ".mp4")]
    [InlineData(true, false, ".mp4")]
    [InlineData(true, true, ".mkv")]
    public async Task A_stopped_encode_goes_on_with_every_frame_in_its_place(bool pipe, bool trim, string ext)
    {
        if (fx.Tools is null || !OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateDirectory(Path.Combine(fx.Dir, $"rigaya-stop-{pipe}-{trim}")).FullName;
        var src = Path.Combine(dir, "film" + ext);
        var g = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "color=size=64x64:rate=24000/1001,geq=lum='20+mod(N*37,200)':cb=128:cr=128",
            "-f", "lavfi", "-i", "sine", "-frames:v", "1440", "-t", "60.06", "-c:v", "libx264", "-preset", "ultrafast", "-g", "100", "-c:a", "aac", src]);
        Assert.True(g.ExitCode == 0, g.StdErr);
        RigayaRunTests.WriteFakeEncoder(dir, fx.Tools.Ffmpeg, failNative: pipe, times: 10);
        using var q = new QueueService(new SettingsStore(dir), restoreQueue: false);
        q.Settings.HardwareDecoding = HardwareDecoding.Off;
        q.Settings.OutputDirectory = Path.Combine(dir, "out");
        q.SaveSettings();
        var job = Assert.Single(q.AddPaths([src], new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Backend = EncoderBackend.Nvenc, TenBit = false, Resolution = 0,
            Subtitles = SubtitleMode.None, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya },
        }));
        const double fps = 24000 / 1001.0;
        const int cutFirst = 101, cutEnd = 1301;
        if (trim) await q.SetEditAsync(job.Id, new JobEdit { TrimStart = cutFirst / fps, TrimEnd = cutEnd / fps });
        // Stopped twice: the second run leaves a part of its own.
        for (int stop = 0; stop < 2; stop++)
        {
            q.Start();
            await Task.Delay(300);
            string Run() => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, $"run_{stop:00000}.mkv", SearchOption.AllDirectories).FirstOrDefault() ?? "" : "";
            for (int i = 0; i < 300 && (!File.Exists(Run()) || new FileInfo(Run()).Length < 2000); i++) await Task.Delay(50);
            Assert.True(q.IsRunning && File.Exists(Run()), job.Message + "\n" + job.Log);
            await Task.Delay(1800);
            await q.StopAsync();
            Assert.Equal(JobStatus.Stopped, job.Status);
        }
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        Assert.Contains("in 2 part(s)", job.Log);
        Assert.Contains(pipe ? "FFmpeg pipe" : "GPU reader", job.Log);

        async Task<byte[]> Greys(string f)
        {
            var raw = Path.Combine(dir, "greys.raw");
            var r = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-i", f, "-map", "0:v:0", "-fps_mode", "passthrough", "-vf", "scale=1:1:flags=area", "-pix_fmt", "gray", "-f", "rawvideo", raw]);
            Assert.True(r.ExitCode == 0, r.StdErr);
            return await File.ReadAllBytesAsync(raw);
        }
        var want = await Greys(src);
        Assert.Equal(1440, want.Length);
        if (trim) want = want[cutFirst..cutEnd];
        var got = await Greys(job.OutputPath!);
        Assert.True(want.Length == got.Length, $"{want.Length} / {got.Length}\n{job.Log}");
        for (int i = 0; i < want.Length; i++) Assert.True(Math.Abs(want[i] - got[i]) <= 6, $"frame {i}: {want[i]} / {got[i]}\n{job.Log}");
        // … and at its time: the joins neither stretch nor shorten the film.
        var times = (await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", job.OutputPath!]))
            .StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        for (int i = 0; i < times.Count; i++) Assert.True(Math.Abs(times[i] - times[0] - i / fps) < 0.003, $"frame {i} at {times[i]}\n{job.Log}");
        var m = await new MediaProber(fx.Tools.Ffprobe).ProbeAsync(job.OutputPath!);
        Assert.Single(m.Audio);
        Assert.Empty(Directory.EnumerateFiles(dir, "part_*.mkv", SearchOption.AllDirectories));
    }
}

public class GpuBenchmarkTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    [Fact]
    public async Task The_mini_benchmark_measures_every_profile_and_estimates_the_job()
    {
        if (fx.Tools is null || !OperatingSystem.IsLinux()) return;
        var data = Path.Combine(fx.Dir, "data-bench");
        RigayaRunTests.WriteFakeEncoder(data, fx.Tools.Ffmpeg, failNative: false);
        using var q = new QueueService(new SettingsStore(data), restoreQueue: false);
        var r = await GpuBenchmark.RunAsync(q, EncoderBackend.Nvenc, VideoCodec.HEVC);
        Assert.Equal(["best", "balanced", "fast"], r.Select(x => x.Profile));
        Assert.All(r, x => Assert.True(x.Fps1080 > 0));
        Assert.Equal(3, q.Settings.GpuBenchmarks.Count);

        var source = new MediaInfo
        {
            Path = "/m/f.mkv", Duration = TimeSpan.FromMinutes(45),
            Video = [new VideoStream { Index = 0, Kind = "video", CodecName = "h264", Width = 3840, Height = 2160, FrameRate = 24, FrameCount = 64800 }],
        };
        var s = new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Backend = EncoderBackend.Nvenc, Resolution = 1080, Encoder = new EncoderOverrides { Program = EncoderProgram.Rigaya } };
        var text = GpuBenchmark.EstimateFor(s, source, new JobEdit(), q.Settings.GpuBenchmarks);
        Assert.NotNull(text);
        Assert.Contains("Balanced", text);
        // A fixed set: 60 fps at 1080p → 45 min of 24 fps 4K → 1080p = 64800 frames / 60 = 18 min.
        var e = GpuBenchmark.Estimate([new GpuBenchmarkResult(EncoderBackend.Nvenc, VideoCodec.HEVC, "balanced", 60, DateTimeOffset.Now)],
            EncoderBackend.Nvenc, VideoCodec.HEVC, 1920, 1080, 24, TimeSpan.FromMinutes(45));
        Assert.Equal(18, Assert.Single(e).Time.TotalMinutes, 1);
        Assert.Equal("balanced", GpuBenchmark.Suggest(e, 24)!.Id);
    }
}

public class RigayaAssetTests
{
    [Fact]
    public void Deb_for_the_host_ubuntu_or_the_newest()
    {
        string[] names = ["NVEncC_8.05_x64.7z", "nvencc_8.05_Ubuntu22.04_amd64.deb", "nvencc_8.05_Ubuntu24.04_amd64.deb", "nvencc_8.05_Ubuntu24.04_arm64.deb"];
        Assert.Equal("nvencc_8.05_Ubuntu22.04_amd64.deb", ComponentManager.PickDeb(names, "nvencc", "22.04"));
        Assert.Equal("nvencc_8.05_Ubuntu24.04_amd64.deb", ComponentManager.PickDeb(names, "nvencc", null));
        Assert.Equal("qsvencc_7.9_amd64.deb", ComponentManager.PickDeb(["qsvencc_7.9_amd64.deb"], "qsvencc", "24.04"));
        Assert.Null(ComponentManager.PickDeb(names, "vceencc", null));
    }
}

public class SizeLimitTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    /// <summary>Noise: a picture that takes all the bitrate it is given.</summary>
    private async Task<string> NoiseAsync()
    {
        var src = Path.Combine(fx.Dir, "noise.mkv");
        if (File.Exists(src)) return src;
        var g = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25:duration=4,noise=alls=60:allf=t",
            "-f", "lavfi", "-i", "sine=duration=4", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", src]);
        Assert.Equal(0, g.ExitCode);
        return src;
    }

    private static async Task<QueueJob> RunAsync(QueueService q, string src, JobSettings s, JobEdit? edit = null)
    {
        q.Settings.HardwareDecoding = HardwareDecoding.Off;
        q.Settings.OutputDirectory = q.Store.DataDirectory;
        q.SaveSettings();
        var job = Assert.Single(q.AddPaths([src], s));
        if (edit is not null) await q.SetEditAsync(job.Id, edit);
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        return job;
    }

    private static JobSettings Limited(EncoderBackend backend, EncoderProgram program, string? extra = null) => new()
    {
        Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Backend = backend, TenBit = false, Resolution = 0, Subtitles = SubtitleMode.None,
        Encoder = new EncoderOverrides { Program = program, RateControl = RateControl.TargetSize, TargetSizeMB = 0.3, Extra = extra },
    };

    [FfmpegFact]
    public async Task A_file_over_its_limit_is_encoded_again_until_it_fits()
    {
        if (!OperatingSystem.IsLinux()) return;
        var data = Path.Combine(fx.Dir, "data-size-again");
        RigayaRunTests.WriteFakeEncoder(data, fx.Tools!.Ffmpeg, failNative: false, misses: 1.3);
        var src = await NoiseAsync();
        using var q = new QueueService(new SettingsStore(data), restoreQueue: false);
        var job = await RunAsync(q, src, Limited(EncoderBackend.Nvenc, EncoderProgram.Rigaya));
        Assert.True(job.Log.Contains("encoded again", StringComparison.Ordinal), job.Log);
        Assert.InRange(new FileInfo(job.OutputPath!).Length, 0.85 * 0.3 * 1048576, 0.3 * 1048576);   // inside, and the room is used
        Assert.DoesNotContain("over the limit", job.Message ?? "");
        Assert.Single(Directory.GetFiles(data, "*.mkv"));   // the first file is gone, and the name is the usual one
        Assert.NotNull(ChunkedEncoder.SizeFix(job));
        Assert.NotEqual(ChunkedEncoder.PlainKey(job), ChunkedEncoder.Key(job));   // its pieces are never taken for the first encode's

        // Kept with the queue: a stop in the middle of the second encode does not start again from the first.
        q.SaveQueue();
        using (var later = new QueueService(new SettingsStore(data)))
            Assert.Equal(job.SizeFix, Assert.Single(later.Jobs).SizeFix);
        job.Settings = job.Settings with { Encoder = job.Settings.Encoder with { TargetSizeMB = 2 } };
        Assert.Null(ChunkedEncoder.SizeFix(job));   // other settings: planned from the start
    }

    [FfmpegFact]
    public async Task An_encoder_deaf_to_a_small_cut_is_asked_for_a_larger_one()
    {
        if (!OperatingSystem.IsLinux()) return;
        var data = Path.Combine(fx.Dir, "data-size-steps");
        RigayaRunTests.WriteFakeEncoder(data, fx.Tools!.Ffmpeg, failNative: false, misses: 1, step: 180);
        var src = await NoiseAsync();
        using var q = new QueueService(new SettingsStore(data), restoreQueue: false);
        var job = await RunAsync(q, src, Limited(EncoderBackend.Nvenc, EncoderProgram.Rigaya));
        Assert.True(new FileInfo(job.OutputPath!).Length <= 0.3 * 1048576, job.Log);
        Assert.True(job.Log.Contains("Encoded 3 times to fit the size", StringComparison.Ordinal), job.Log);   // the first cut changed nothing
        Assert.DoesNotContain("over the limit", job.Message ?? "");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // kept parts joined: their files are made again too
    public async Task When_the_encoder_will_not_obey_the_file_is_kept_and_the_job_says_it(bool parts)
    {
        if (fx.Tools is null) return;
        var src = await NoiseAsync();
        using var q = new QueueService(new SettingsStore(Path.Combine(fx.Dir, "data-size-said-" + parts)), restoreQueue: false);
        var job = await RunAsync(q, src, Limited(EncoderBackend.Software, EncoderProgram.FFmpeg, "-b:v 1500k -maxrate 1500k -bufsize 1500k"),
            parts ? new JobEdit { Segments = [new(0, 1.5), new(2, 4)] } : null);
        Assert.Equal(JobStatus.Warning, job.Status);
        Assert.Contains("over the limit of 0.3 MB", job.Message);
        Assert.True(File.Exists(job.OutputPath));
        Assert.True(job.Log.Contains("Encoded 2 times", StringComparison.Ordinal), job.Log);   // deaf to a large cut: no more
    }

    [Fact]
    public void The_next_bitrate_leaves_room_for_the_rest_of_the_file()
    {
        // An 8 s clip, 3 MB asked: 3,118,000 bytes, 3,043,000 of them video at 2744 kb/s.
        int next = SizePlanner.Lower(2744, 3_118_000, 3_043_000, 3_000_000, 1)!.Value;
        Assert.InRange(next, 2550, 2600);
        Assert.True(3_043_000.0 * next / 2744 + 75_000 < 3_000_000);
        Assert.True(SizePlanner.Lower(2744, 3_118_000, 3_043_000, 3_000_000, 2) < next);
        // The report's own numbers: 2.3 % less gave the same file. A little over is still a cut that counts, then a larger one.
        Assert.InRange(SizePlanner.Lower(2712, 3_010_000, 2_921_000, 3_000_000, 1)!.Value, 2500, 2577);
        int bolder = SizePlanner.Lower(2649, 3_010_000, 2_921_000, 3_000_000, 2, (2_921_000, 2712))!.Value;
        Assert.InRange(bolder, 2200, 2252);
        // It moved, and is just over: no need for the large cut.
        Assert.InRange(SizePlanner.Lower(bolder, 3_005_000, 2_600_000, 3_000_000, 3, (2_921_000, 2649))!.Value, bolder * 0.9, bolder);
        Assert.Null(SizePlanner.Lower(1500, 3_010_000, 2_921_000, 3_000_000, 3, (2_921_000, 2252)));   // 33 % less changed nothing
        Assert.Null(SizePlanner.Lower(1500, 3_010_000, 2_921_000, 3_000_000, SizePlanner.MaxRetries + 1));
        Assert.Null(SizePlanner.Lower(2744, 2_900_000, 2_800_000, 3_000_000, 1));   // it fits
        Assert.Null(SizePlanner.Lower(SizePlanner.MinimumVideoKbps, 200, 100, 90, 1));   // nothing less to ask
        foreach (var mb in new[] { 3.0, 8, 10, 16, 20, 64 })
            Assert.True(SizePlanner.MiB(QuickMode.Build(new QuickChoice { Destination = "tv", MaxSizeMb = mb }, null).Settings.Encoder.TargetSizeMB!.Value) <= mb * 1e6);
    }
}
