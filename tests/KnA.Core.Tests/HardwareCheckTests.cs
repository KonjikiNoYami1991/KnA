using KnA.Core.Encoding;
using KnA.Core.Queue;
using Xunit;

namespace KnA.Core.Tests;

/// <summary>The hardware check itself (it runs for real on the user's machines and on GitHub's Windows runners).</summary>
public class HardwareCheckTests
{
    [Fact]
    public void Report_has_no_folder_account_or_computer_name()
    {
        var text = HardwareCheck.Anonymous(@"-i C:\Users\Mario\kna\temp\hw\sdr.mkv ""C:\\Users\\Mario\\Film"" C:/Users/Mario/x on MARIO-PC, Marionette",
            @"C:\Users\Mario\kna\temp\hw", @"C:\Users\Mario\kna\", @"C:\Users\Mario", "Mario", "MARIO-PC");
        Assert.Equal(@"-i <work>\sdr.mkv ""<home>\\Film"" <home>/x on <pc>, Marionette", text);
    }

    [Fact]
    public void Where_a_stopped_encode_went_on_is_read_from_its_log()
    {
        Assert.Equal(80, HardwareCheck.ResumedAfter("KnA\nResuming: 1920 frames (80 s) already encoded in 1 part(s).\nx"));
        Assert.Equal(4.004, HardwareCheck.ResumedAfter("Resuming: 2 piece(s), 4.004 s already encoded, continuing at 4.004 s."));
        Assert.Null(HardwareCheck.ResumedAfter("Resuming: the video is already encoded."));
        Assert.Null(HardwareCheck.ResumedAfter("The part already encoded can't be continued"));
    }

    [Fact]
    public void Hdr10plus_averages_are_read_per_frame() =>
        Assert.Equal([1000, 1001], HardwareCheck.Averages("""{"SceneInfo":[{"LuminanceParameters":{"AverageRGB":1000}},{"LuminanceParameters":{"AverageRGB":1001}}]}"""));

    [Fact]
    public void A_failed_script_is_blamed_not_ffmpegs_empty_pipe()
    {
        Assert.Equal("[vspipe] knlm.KNLMeansCL: no compatible opencl platforms available! (Error)",
            JobRunner.LastError("[vspipe] knlm.KNLMeansCL: no compatible opencl platforms available! (Error)\n[in#0] Error opening input: x\nError opening input files: Invalid argument\n"));
        Assert.Equal("Error opening input files: Invalid argument", JobRunner.LastError("Error opening input files: Invalid argument"));
    }

    /// <summary>Help of NVEncC 9.44: with only the first bracket read, every filter with parameters was missing in the editor.</summary>
    [Fact]
    public void Gpu_filters_are_found_in_rigayas_help()
    {
        var o = KnA.Core.Tools.ToolHelp.ParseGnu("""
            VPP Options:
               --vpp-deinterlace <string> Hardware decoder deinterlacing; requires avhw input. (default: none)
               --vpp-nnedi [<param1>=<value>][,<param2>=<value>][...]
               --vpp-knn [<param1>=<value>][,<param2>=<value>][...]
               --vpp-gauss <string>     Gaussian smoothing mask. (default: disabled)
            """);
        Assert.Equal(["--vpp-knn", "--vpp-nnedi"], KnA.Core.Encoding.VppPresets.Available(o).Select(f => f.Option).Order());
        Assert.False(o.Single(x => x.Name == "--vpp-knn").IsFlag);
    }

    [Fact]
    public async Task Wrong_arguments_are_refused()
    {
        var w = new StringWriter();
        Assert.True(CommandLine.Handles(["--check-hardware"]));
        Assert.Equal(2, await CommandLine.RunAsync(["--check-hardware", "--gpu", "voodoo"], w));
        Assert.Contains("voodoo", w.ToString());
    }

    [Fact]
    public void Burned_text_in_the_films_own_font_is_a_solid_bar()
    {
        var band = new byte[40 * 10];
        for (int y = 2; y < 6; y++) for (int x = 5; x < 25; x++) band[y * 40 + x] = 235;
        Assert.Equal((80, 1), HardwareCheck.White(band, 40));
        // Another font: the same rectangle, mostly empty.
        for (int y = 2; y < 6; y++) for (int x = 6; x < 24; x++) if (x % 3 != 0) band[y * 40 + x] = 40;
        Assert.InRange(HardwareCheck.White(band, 40).Fill, 0.2, 0.6);
        Assert.Equal((0, 0), HardwareCheck.White(new byte[400], 40));
    }

    [Fact]
    public void Copied_data_is_compared_without_what_belongs_to_the_container()
    {
        const string hash = "aee521b5e04a9a48432e3a93172e167c";
        // FFmpeg 6.1, then 9.1 on the film and on its MP4 copy.
        Assert.Equal(hash, HardwareCheck.DataHashes("0,a,MD5=" + hash + "\n"));
        Assert.Equal(hash, HardwareCheck.DataHashes("#version: 2\r\n#tb 0: 1/1000\r\n0,      448000, " + hash + "\r\n"));
        Assert.Equal(hash, HardwareCheck.DataHashes("#tb 0: 1/90000\n0,      448000, " + hash + ", S=1,        4, f1d3ff8443297732862df21dc4e57262\n"));
    }

    private static CheckResult Result(CheckTopic topic, CheckState state = CheckState.Ok, EncoderBackend? b = null, VideoCodec? codec = null, double? fps = null, string name = "x") =>
        new("area", name, state, "", 1) { Topic = topic, Backend = b, Codec = codec, Fps = fps };

    [Fact]
    public void The_answer_is_yes_when_everything_a_person_uses_works()
    {
        var v = CheckVerdict.From([
            Result(CheckTopic.Programs), Result(CheckTopic.Hardware),
            Result(CheckTopic.Convert, b: EncoderBackend.Nvenc, codec: VideoCodec.HEVC), Result(CheckTopic.Convert, CheckState.Skipped, EncoderBackend.Nvenc, VideoCodec.AV1),
            Result(CheckTopic.Speed, b: EncoderBackend.Software, fps: 24), Result(CheckTopic.Speed, b: EncoderBackend.Nvenc, fps: 480),
            Result(CheckTopic.Hdr), Result(CheckTopic.Filters), Result(CheckTopic.Flows),
            // A detail for the developers is in the report, it does not change the answer.
            Result(CheckTopic.Technical, CheckState.Failed)]);
        Assert.Equal(CheckAnswer.Yes, v.Answer);
        Assert.All(v.Points, p => Assert.Equal(CheckState.Ok, p.State));
        var text = v.Describe();
        Assert.Contains("6 min", text);      // 172 800 frames at 480 fps
        Assert.Contains("24 min", text);     // 4K: four times the pixels
        Assert.DoesNotContain("AV1", text);
    }

    [Theory]
    [InlineData(CheckState.Ok, CheckState.Ok, 5, CheckAnswer.Partly)]        // it works, but a film takes a day
    [InlineData(CheckState.Ok, CheckState.Failed, 100, CheckAnswer.Partly)]  // Dolby Vision is lost
    [InlineData(CheckState.Failed, CheckState.Ok, 100, CheckAnswer.No)]      // nothing can be converted
    public void The_answer_says_what_does_not_work(CheckState convert, CheckState hdr, double fps, CheckAnswer expected)
    {
        var v = CheckVerdict.From([Result(CheckTopic.Convert, convert, EncoderBackend.Software, VideoCodec.HEVC),
            Result(CheckTopic.Speed, b: EncoderBackend.Software, fps: fps), Result(CheckTopic.Hdr, hdr, name: "HEVC HDR")]);
        Assert.Equal(expected, v.Answer);
        Assert.Equal(hdr == CheckState.Failed, v.Describe().Contains("HEVC HDR"));
    }

    [Fact]
    public void The_4k_time_is_the_measured_one_and_an_estimate_says_so()
    {
        CheckSpeed Speed(params CheckResult[] uhd) => CheckVerdict.From([Result(CheckTopic.Convert, b: EncoderBackend.Nvenc, codec: VideoCodec.HEVC),
            Result(CheckTopic.Speed, b: EncoderBackend.Nvenc, fps: 480), .. uhd]).Speeds.Single();
        Assert.Equal("≈ 24 min", Speed().Uhd);
        Assert.Equal("29 min", Speed(Result(CheckTopic.Speed, b: EncoderBackend.Nvenc, fps: 100) with { Uhd = true }).Uhd);
        Assert.Equal("–", Speed(Result(CheckTopic.Speed, CheckState.Failed, EncoderBackend.Nvenc) with { Uhd = true }).Uhd);
        // Another card's 4K is not this one's.
        Assert.Equal("≈ 24 min", Speed(Result(CheckTopic.Speed, b: EncoderBackend.Qsv, fps: 100) with { Uhd = true }).Uhd);
    }

    [Fact]
    public void A_whole_job_that_loses_something_is_named_in_the_answer()
    {
        var v = CheckVerdict.From([Result(CheckTopic.Convert, b: EncoderBackend.Software, codec: VideoCodec.HEVC), Result(CheckTopic.Speed, b: EncoderBackend.Software, fps: 100),
            Result(CheckTopic.Flows), Result(CheckTopic.Flows, CheckState.Failed, name: "Remux to MKV")]);
        Assert.Equal(CheckAnswer.Partly, v.Answer);
        Assert.Contains("Remux to MKV", v.Points.Single(p => p.State == CheckState.Failed).Text);
    }

    [Fact]
    public void Failures_are_told_by_cause_not_one_by_one()
    {
        static CheckResult Bad(string name, string detail, CheckState s = CheckState.Failed) => new("Jobs", name, s, detail, 1);
        var causes = CheckCause.From([
            Bad("a", "Conversion failed!"),
            Bad("trim", "[matroska @ 000000001a2eb5c0] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 167 >= 125"),
            // The same thing seen later, by the decode: another sentence, the same cause.
            Bad("resume", "hevc, 10 bit; expected: a clean decode ([null @ 0000000000751a00] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 194 >= 194)"),
            Bad("site", "h264 1280x720, 3.1 MB / 3 MB — " + KnA.Core.Localization.L.T("over the limit of {0} MB", "3")),
            Bad("e1", "device 0x00007ff812345678 lost at frame 12"), Bad("e2", "device 0x00007ff887654321 lost at frame 340"),
            Bad("w", "slow", CheckState.Warning), new CheckResult("Jobs", "fine", CheckState.Ok, "Conversion failed!", 1)]);
        Assert.Equal(["Jobs: trim", "Jobs: resume"], causes[0].Tests);
        Assert.NotNull(causes[0].Advice);
        Assert.Equal(["Jobs: e1", "Jobs: e2"], causes[1].Tests);
        Assert.Null(causes[1].Advice);   // an unknown message is quoted, not explained
        Assert.Equal(5, causes.Count);
        Assert.Contains(causes, c => c.Title == "Jobs: a" && c.Detail == "Conversion failed!");
        Assert.NotNull(causes.Single(c => c.Tests[0] == "Jobs: site").Advice);
        Assert.Equal(CheckState.Warning, causes[^1].State);
        Assert.Contains("Jobs: resume", CheckCause.Describe(causes));
        Assert.Equal("", CheckCause.Describe([]));
    }

    [Fact]
    public void What_is_tested_is_shown_before_and_counted_while_it_runs()
    {
        var before = CheckStatus.Idle;
        Assert.Equal(9, before.Tiles.Count);
        Assert.All(before.Tiles, t => Assert.Null(t.State));
        var s = before with { Results = [Result(CheckTopic.Hdr), Result(CheckTopic.Hdr, CheckState.Failed), Result(CheckTopic.Speed, CheckState.Skipped)] };
        var hdr = s.Tiles.Single(t => t.Topic == CheckTopic.Hdr);
        Assert.Equal((CheckState.Failed, 1, 2), (hdr.State, hdr.Passed, hdr.Tried));
        Assert.Equal(CheckState.Skipped, s.Tiles.Single(t => t.Topic == CheckTopic.Speed).State);
        var g = Assert.Single(s.Groups);
        Assert.Equal((CheckState.Failed, 1, 1, 1, 3.0), (g.State, g.Passed, g.Failed, g.Skipped, g.Seconds));
    }

    [Theory]
    [InlineData(480, "6 min")]
    [InlineData(24, "2 h")]
    [InlineData(14.9, "3 h 10 min")]
    [InlineData(100000, "1 min")]
    public void Times_are_said_as_a_person_would(double fps, string text) => Assert.Equal(text, CheckVerdict.About(fps));

    private static (HardwareCheckHost Host, string Dir) Host(string script, Func<bool>? busy = null)
    {
        var dir = Directory.CreateTempSubdirectory("kna-check-").FullName;
        var path = Path.Combine(dir, "fake.sh");
        File.WriteAllText(path, script.Replace("\r", ""));
        return (new HardwareCheckHost(new KnA.Core.Settings.SettingsStore(Path.Combine(dir, "data")), busy ?? (() => false)) { Command = ("/bin/sh", [path]) }, dir);
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    [Fact]
    public async Task The_button_follows_the_check_and_shows_its_answer()
    {
        if (OperatingSystem.IsWindows()) return;
        var e = new CheckEvent("done", Verdict: new CheckVerdict(CheckAnswer.Yes, "fine", [new CheckPoint(CheckState.Ok, "a", "b")]));
        var result = new CheckEvent("result", Result: Result(CheckTopic.Speed, b: EncoderBackend.Nvenc, fps: 100));
        string Json(CheckEvent x) => System.Text.Json.JsonSerializer.Serialize(x, CommandLine.EventJson);
        var (host, dir) = Host($"echo '{Json(new CheckEvent("report", "/x/report.txt"))}'\necho '{Json(new CheckEvent("stage", "Whole jobs") { Stage = 4, Stages = 5 })}'\necho noise\necho '{Json(result)}'\necho '{Json(e)}'\necho \"$@\" > \"$(dirname \"$0\")/args\"\n");
        host.Start(full: false);
        await Until(() => !host.Status.Running);
        Assert.Equal("fine", host.Status.Verdict!.Title);
        Assert.Equal((4, 5, "Whole jobs"), (host.Status.Stage, host.Status.Stages, host.Status.StageName));
        Assert.Equal(100, host.Status.Results.Single().Fps);
        Assert.Null(host.Status.Message);
        Assert.True(host.Status.HasReport);
        Assert.Equal("/x/report.txt", host.ReportPath);
        Assert.StartsWith("--check-hardware --json --report", File.ReadAllText(Path.Combine(dir, "args")));
        Assert.Contains("--quick", File.ReadAllText(Path.Combine(dir, "args")));
    }

    [Fact]
    public async Task A_check_that_crashes_or_is_stopped_says_so_and_a_running_queue_comes_first()
    {
        if (OperatingSystem.IsWindows()) return;
        var (crash, _) = Host("echo '{\"event\":\"step\",\"text\":\"NVENC\"}'\nexit 7\n");
        crash.Start(true);
        await Until(() => !crash.Status.Running);
        Assert.Contains("7", crash.Status.Message);
        Assert.Contains("NVENC", crash.Status.Message);

        var (slow, _) = Host("sleep 60\n");
        slow.Start(true);
        Assert.Throws<InvalidOperationException>(() => slow.Start(true));
        slow.Stop();
        await Until(() => !slow.Status.Running);
        Assert.NotNull(slow.Status.Message);

        var (busy, _) = Host("exit 0\n", () => true);
        Assert.Throws<InvalidOperationException>(() => busy.Start(true));
    }
}

/// <summary>The clip of "stopped, then continued" and the clean decode: a false alarm on a real card came from the two together.</summary>
public class HardwareCheckClipTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private async Task<string> Ffmpeg(params string[] args)
    {
        var r = await KnA.Core.Processing.ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        Assert.True(r.ExitCode == 0, r.StdErr);
        return r.StdErr.Trim();
    }

    [FfmpegFact]
    public async Task The_repeated_clip_has_evenly_spaced_frames()
    {
        string one = Path.Combine(fx.Dir, "one.mkv"), many = Path.Combine(fx.Dir, "many.mkv");
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=64x64:rate=24:duration=8", "-f", "lavfi", "-i", "sine=duration=8", "-c:v", "libx264", "-preset", "veryfast", "-g", "48", "-c:a", "aac", one);
        await HardwareCheck.RepeatAsync(fx.Tools!, one, 5, many, default);
        var r = await KnA.Core.Processing.ProcessRunner.RunAsync(fx.Tools!.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", many]);
        var packets = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(','))
            .Select(c => (double.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), c[1].Contains('K'))).ToList();
        Assert.Equal(5 * 192, packets.Count);
        Assert.True(RigayaRunner.WholeFrames(packets, 24) > 4 * 192);
        Assert.Equal([many, one], Directory.GetFiles(fx.Dir, "*.mkv").Where(f => Path.GetFileName(f) is var n && (n.StartsWith("one") || n.StartsWith("many"))).Order());
    }

    [FfmpegFact]
    public async Task Only_a_time_really_doubled_fails_the_clean_decode()
    {
        string flat = Path.Combine(fx.Dir, "flat.mkv"), gaps = Path.Combine(fx.Dir, "gaps.mkv"), twice = Path.Combine(fx.Dir, "twice.mkv");
        await Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=64x64:rate=24:duration=24", "-c:v", "libx264", "-preset", "ultrafast", "-bf", "0", flat);
        // Every 8 seconds a gap of 22 ms, times in quarters of a frame as NVEncC keeps them: all different, two round to frame 194.
        await Ffmpeg("-i", flat, "-c", "copy", "-bsf:v", "setts=ts=round(round((N/24+floor(N/192)*0.0222)*96)/96*1000)", gaps);
        await Ffmpeg("-i", flat, "-c", "copy", "-bsf:v", "setts=ts=round((N-eq(N\\,100))/24*1000)", twice);
        async Task<string> Decode(string file) => await Ffmpeg(["-i", file, "-map", "0:v:0", .. HardwareCheck.OwnTimes, "-f", "null", "-"]);
        Assert.Equal("", await Decode(gaps));
        Assert.Contains("non monotonically increasing dts", await Decode(twice));
    }
}

/// <summary>The whole jobs of the hardware check, with this machine's programs, on the processor (stop and continue: ResumeTests).</summary>
public class HardwareCheckFlowTests(ITestOutputHelper output)
{
    [FfmpegFact]
    public async Task Whole_jobs_give_back_what_the_film_had()
    {
        var dir = Directory.CreateTempSubdirectory("kna-flows-").FullName;
        try
        {
            using var check = new HardwareCheck(new KnA.Core.Settings.SettingsStore(Path.Combine(dir, "data")), dir, TextWriter.Null, null);
            await check.RunFlowsAsync("whatsapp");
            output.WriteLine(File.ReadAllText(check.ReportPath));
            Assert.InRange(check.Results.Count, 13, 14);   // VapourSynth only where it is installed
            Assert.All(check.Results, r => Assert.True(r.State == CheckState.Ok, $"{r.Name}: {r.Detail}\n{r.Log}"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>The hardware check's videos of every kind: KnA converts them rightly here, and the comparison sees what would be wrong.</summary>
public class HardwareCheckSourceTests(ITestOutputHelper output)
{
    private static HardwareCheck Check(string dir) => new(new KnA.Core.Settings.SettingsStore(Path.Combine(dir, "data")), dir, TextWriter.Null, null);

    [FfmpegFact]
    public async Task Every_kind_of_video_comes_out_right()
    {
        var dir = Directory.CreateTempSubdirectory("kna-sources-").FullName;
        try
        {
            using var check = Check(dir);
            await check.RunSourcesAsync();
            output.WriteLine(File.ReadAllText(check.ReportPath));
            Assert.Equal(8, check.Results.Count);
            // An FFmpeg without one of the encoders cannot make that clip, and says so.
            Assert.All(check.Results, r => Assert.True(r.State is CheckState.Ok or CheckState.Skipped, $"{r.Name}: {r.Detail}\n{r.Log}"));
            Assert.Contains(check.Results, r => r.State == CheckState.Ok && r.Detail.StartsWith("vc1 "));
        }
        finally { Directory.Delete(dir, true); }
    }

    [FfmpegFact]
    public async Task What_a_wrong_result_looks_like_is_seen()
    {
        (string What, bool Right, string[] Args)[] results =
        [
            ("copied", true, ["-c", "copy"]),
            ("a light encode", true, ["-crf", "23"]),
            ("a frame late", true, ["-vf", "tpad=start=1:start_mode=clone", "-t", "3"]),
            ("lying on its side", false, ["-vf", "transpose=1"]),
            ("upside down", false, ["-vf", "hflip,vflip"]),
            ("squeezed", false, ["-vf", "scale=960:720,setsar=1"]),
            ("red and blue swapped", false, ["-vf", "swapuv"]),
            ("taken for full range", false, ["-vf", "setparams=range=pc"]),
            ("taken for BT.601", false, ["-vf", "setparams=colorspace=bt470bg"]),
            ("black", false, ["-vf", "eq=brightness=-1"]),
            ("half a second late", false, ["-vf", "tpad=start_duration=0.5:start_mode=clone", "-t", "3"]),
            ("too fast", false, ["-vf", "setpts=PTS*0.8"]),
        ];
        var dir = Directory.CreateTempSubdirectory("kna-look-").FullName;
        try
        {
            using var check = Check(dir);
            var tools = KnA.Core.Tools.FfmpegLocator.Locate(null, dir)!;
            var prober = new KnA.Core.Media.MediaProber(tools.Ffprobe);
            var source = await prober.ProbeAsync(await check.SourceClipAsync(tools, HardwareCheck.SourceClips().Single(c => c.File == "anime.mkv"), default));
            foreach (var (what, right, args) in results)
            {
                var result = Path.Combine(dir, "result.mkv");
                string[] codec = args.Contains("-c") ? [] : ["-c:v", "libx264", "-preset", "ultrafast"];
                var r = await KnA.Core.Processing.ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", source.Path, "-map", "0:v", .. codec, .. args, result]);
                Assert.True(r.ExitCode == 0, r.StdErr);
                var wrong = new List<string>();
                await check.CompareLookAsync(tools, wrong, source, await prober.ProbeAsync(result), default);
                output.WriteLine($"{what}: {check.LastLook:0.0} {string.Join("; ", wrong)}");
                Assert.True(right == (wrong.Count == 0), $"{what}: {string.Join("; ", wrong)}");
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
