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
}
