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

    [Fact]
    public async Task Wrong_arguments_are_refused()
    {
        var w = new StringWriter();
        Assert.True(CommandLine.Handles(["--check-hardware"]));
        Assert.Equal(2, await CommandLine.RunAsync(["--check-hardware", "--gpu", "voodoo"], w));
        Assert.Contains("voodoo", w.ToString());
    }
}
