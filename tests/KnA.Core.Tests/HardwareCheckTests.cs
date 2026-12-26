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
    public void A_whole_job_that_loses_something_is_named_in_the_answer()
    {
        var v = CheckVerdict.From([Result(CheckTopic.Convert, b: EncoderBackend.Software, codec: VideoCodec.HEVC), Result(CheckTopic.Speed, b: EncoderBackend.Software, fps: 100),
            Result(CheckTopic.Flows), Result(CheckTopic.Flows, CheckState.Failed, name: "Remux to MKV")]);
        Assert.Equal(CheckAnswer.Partly, v.Answer);
        Assert.Contains("Remux to MKV", v.Points.Single(p => p.State == CheckState.Failed).Text);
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
        var (host, dir) = Host($"echo '{Json(new CheckEvent("report", "/x/report.txt"))}'\necho noise\necho '{Json(result)}'\necho '{Json(e)}'\necho \"$@\" > \"$(dirname \"$0\")/args\"\n");
        host.Start(full: false);
        await Until(() => !host.Status.Running);
        Assert.Equal("fine", host.Status.Verdict!.Title);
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

/// <summary>The whole jobs of the hardware check, with this machine's programs, on the processor (stop and continue: ResumeTests).</summary>
public class HardwareCheckFlowTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task Whole_jobs_give_back_what_the_film_had()
    {
        var dir = Directory.CreateTempSubdirectory("kna-flows-").FullName;
        try
        {
            using var check = new HardwareCheck(new KnA.Core.Settings.SettingsStore(Path.Combine(dir, "data")), dir, TextWriter.Null, null);
            if (!check.HasFfmpeg) return;
            await check.RunFlowsAsync("whatsapp");
            output.WriteLine(File.ReadAllText(check.ReportPath));
            Assert.InRange(check.Results.Count, 8, 9);   // VapourSynth only where it is installed
            Assert.All(check.Results, r => Assert.True(r.State == CheckState.Ok, $"{r.Name}: {r.Detail}\n{r.Log}"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
