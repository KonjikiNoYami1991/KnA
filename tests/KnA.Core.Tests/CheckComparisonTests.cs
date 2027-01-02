using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Tools;
using Xunit;

namespace KnA.Core.Tests;

/// <summary>What works with one card and not with the other, and whether the computer's parts are well. All names are made up.</summary>
public class CheckComparisonTests
{
    private static CheckResult R(CheckTopic topic, EncoderBackend? b, CheckState state = CheckState.Ok, VideoCodec? codec = null, int? bits = null, double? fps = null, bool uhd = false) =>
        new("area", "x", state, "", 1) { Topic = topic, Backend = b, Codec = codec, Bits = bits, Fps = fps, Uhd = uhd, Device = b switch { EncoderBackend.Nvenc => "Big Card", EncoderBackend.Amf => "Small Card", _ => null } };

    private static CheckCell Cell(CheckComparison c, string row, int column) => c.Rows.Single(r => r.Title == row).Cells[column];

    [Fact]
    public void Two_cards_and_the_processor_are_told_apart()
    {
        var c = CheckComparison.From([
            R(CheckTopic.Speed, EncoderBackend.Software, fps: 48),
            R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.H264, bits: 8), R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.HEVC, bits: 10),
            R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.AV1, bits: 10), R(CheckTopic.Hdr, EncoderBackend.Nvenc), R(CheckTopic.Filters, EncoderBackend.Nvenc),
            R(CheckTopic.Speed, EncoderBackend.Nvenc, fps: 480), R(CheckTopic.Speed, EncoderBackend.Nvenc, fps: 240, uhd: true),
            R(CheckTopic.Convert, EncoderBackend.Amf, CheckState.Failed, VideoCodec.H264, 8), R(CheckTopic.Convert, EncoderBackend.Amf, codec: VideoCodec.HEVC, bits: 8),
            R(CheckTopic.Technical, EncoderBackend.Amf, CheckState.Skipped, VideoCodec.HEVC, 10), R(CheckTopic.Convert, EncoderBackend.Amf, CheckState.Skipped, VideoCodec.AV1),
            R(CheckTopic.Speed, EncoderBackend.Amf, fps: 120),
            R(CheckTopic.Convert, EncoderBackend.Software, codec: VideoCodec.H264, bits: 8)])!;
        Assert.Equal(["Big Card", "Small Card", EncoderBackend.Software.Display()], c.Components.Select(x => x.Name));
        Assert.Equal(CheckCan.Failed, Cell(c, "H.264 / AVC", 1).Can);
        Assert.Equal(CheckCan.No, Cell(c, "H.265 / HEVC · 10 bit", 1).Can);
        Assert.Equal(CheckCan.No, Cell(c, "AV1", 1).Can);
        Assert.Equal((CheckCan.No, "no: it needs 10 bit"), (Cell(c, "HDR, HDR10+ and Dolby Vision", 1).Can, Cell(c, "HDR, HDR10+ and Dolby Vision", 1).Text));
        // Not tried is not "no".
        Assert.Equal(CheckCan.NotTried, Cell(c, "Filters and subtitles", 1).Can);
        Assert.Equal(CheckCan.NotTried, Cell(c, "AV1", 2).Can);
        Assert.Equal("6 min", Cell(c, "A two-hour film in Full HD, usual settings", 0).Text);
        Assert.Equal("12 min", Cell(c, "A two-hour film in 4K, usual settings", 0).Text);
        Assert.Equal("≈ 1 h 40 min", Cell(c, "A two-hour film in 4K, usual settings", 1).Text);
        Assert.Contains("AV1: yes with Big Card; no with Small Card.", c.Notes);
        Assert.Contains(c.Notes, n => n.StartsWith("H.264") && n.Contains("test failed with Small Card"));
        Assert.Contains("✕ AV1: no", c.Describe());
    }

    /// <summary>Same file size, different picture: said as file size, and only when the measure is sure.</summary>
    [Fact]
    public void The_pictures_are_compared_at_the_same_size()
    {
        CheckResult[] cards = [R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.HEVC, bits: 10), R(CheckTopic.Convert, EncoderBackend.Amf, codec: VideoCodec.HEVC, bits: 10),
            R(CheckTopic.Convert, EncoderBackend.Software, codec: VideoCodec.HEVC, bits: 10)];
        CheckResult Measured(EncoderBackend b, double better) => R(CheckTopic.Technical, b) with { Quality = EncoderQualityTests.Line(b, better) };
        const string row = "With the settings of “Best quality”, at the same file size (estimate)";
        Assert.DoesNotContain(CheckComparison.From([.. cards, Measured(EncoderBackend.Nvenc, 0)])!.Rows, r => r.Title == row);
        var c = CheckComparison.From([.. cards, Measured(EncoderBackend.Nvenc, 3), Measured(EncoderBackend.Amf, 0)])!;
        // With its own time: the rows above are about other, quicker settings.
        Assert.Equal("the best here; a two-hour film in about 2 h", Cell(c, row, 0).Text);
        // Three points are half a doubling there: 41 % more.
        Assert.Equal("about 40 % bigger files for the same quality; a two-hour film in about 2 h", Cell(c, row, 1).Text);
        Assert.Equal(CheckCan.NotTried, Cell(c, row, 2).Can);
        c = CheckComparison.From([.. cards, Measured(EncoderBackend.Nvenc, 0.4), Measured(EncoderBackend.Amf, 0)])!;
        Assert.Equal(["among the best here; a two-hour film in about 2 h", "among the best here; a two-hour film in about 2 h"], c.Rows.Single(r => r.Title == row).Cells.Take(2).Select(x => x.Text));
    }

    /// <summary>"Apple M1 (VideoToolbox) (Apple VideoToolbox)" was in a real report.</summary>
    [Fact]
    public void A_name_that_says_the_encoder_is_not_followed_by_it()
    {
        var c = CheckComparison.From([R(CheckTopic.Convert, EncoderBackend.VideoToolbox, codec: VideoCodec.HEVC) with { Device = "Apple M1 (VideoToolbox)" },
            R(CheckTopic.Convert, EncoderBackend.Software, codec: VideoCodec.HEVC) with { Device = "Apple M1 (processor)" }, R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.HEVC)])!;
        Assert.Equal(["", EncoderBackend.Nvenc.Display(), ""], c.Components.Select(x => x.Encoder));
        Assert.Contains("  Apple M1 (VideoToolbox)\n", c.Describe());
    }

    /// <summary>The card, not the system's version; and nothing of the screens, whose names and serial numbers are in there too.</summary>
    [Fact]
    public void The_graphics_card_of_a_mac_is_read_from_its_system_report()
    {
        const string one = """{"SPDisplaysDataType":[{"_name":"Apple M1","spdisplays_ndrvs":[{"_name":"My screen","_spdisplays_display-serial-number":"123"}],"sppci_cores":"8","sppci_model":"Apple M1"}]}""";
        Assert.Equal(["Apple M1 (8 cores)"], ComponentNames.MacCards(one));
        Assert.Equal(["Intel UHD Graphics 630", "AMD Radeon Pro 5500M"],
            ComponentNames.MacCards("""{"SPDisplaysDataType":[{"sppci_model":"Intel UHD Graphics 630"},{"sppci_model":"AMD Radeon Pro 5500M"}]}"""));
        Assert.Empty(ComponentNames.MacCards("""{"SPDisplaysDataType":[]}"""));
        Assert.Empty(ComponentNames.MacCards("no json"));
    }

    [Fact]
    public void A_card_that_does_not_answer_is_not_a_card_that_cannot()
    {
        var c = CheckComparison.From([R(CheckTopic.Hardware, EncoderBackend.Nvenc, CheckState.Skipped), R(CheckTopic.Convert, EncoderBackend.Software, codec: VideoCodec.H264, bits: 8)])!;
        Assert.All(c.Rows, r => Assert.Equal(CheckCan.Failed, r.Cells[0].Can));
        Assert.Null(CheckComparison.From([new CheckResult("Programs", "x", CheckState.Ok, "", 0)]));
    }

    [Fact]
    public void The_comparison_survives_the_trip_from_the_second_process()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(R(CheckTopic.Convert, EncoderBackend.Nvenc, codec: VideoCodec.HEVC, bits: 10) with { Advice = "do" }, CommandLine.EventJson);
        var back = System.Text.Json.JsonSerializer.Deserialize<CheckResult>(json, CommandLine.EventJson)!;
        Assert.Equal(("Big Card", 10, "do"), (back.Device, back.Bits, back.Advice));
    }

    /// <summary>On Apple's processors the card and the processor have one name: every line must say which of the two it is.</summary>
    [Fact]
    public void The_two_halves_of_an_apple_chip_have_different_names()
    {
        Assert.Equal("Apple M1 (VideoToolbox)", ComponentNames.Chip(EncoderBackend.VideoToolbox, "Apple M1"));
        Assert.Equal("Apple M1 (" + KnA.Core.Localization.L.T("Processor").ToLowerInvariant() + ")", ComponentNames.Chip(EncoderBackend.Software, "Apple M1"));
        Assert.Equal("Maker Fast 9", ComponentNames.Chip(EncoderBackend.Software, "Maker Fast 9"));
        Assert.Null(ComponentNames.Chip(EncoderBackend.VideoToolbox, "Maker i0"));   // a Mac with an Intel processor: its card has a name of its own
        Assert.Null(ComponentNames.Chip(EncoderBackend.Software, "?"));
    }

    /// <summary>
    /// Waiting for asynchronous work on the window's thread never ends: the work needs that same thread to go on. Where the
    /// code must wait, the work starts on another thread (Task.Run). Seen on a real Mac on 2027-01-02.
    /// </summary>
    [Fact]
    public void Nothing_waits_for_asynchronous_work_it_keeps_from_going_on()
    {
        var src = Path.Combine(AppContext.BaseDirectory, "../../../../../src");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(src, "KnA.Core"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (lines[i].Contains(".GetAwaiter().GetResult()"))
                    Assert.True(lines[Math.Max(0, i - 30)..(i + 1)].Any(l => l.Contains("Task.Run(")), $"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
        }
    }

    [Fact]
    public void Names_are_the_ones_on_the_box()
    {
        Assert.Equal("Maker Fast 9 9999X", ComponentNames.Tidy("Maker(R) Fast(TM) 9 9999X 8-Core Processor   "));
        Assert.Equal("Maker i0-0000", ComponentNames.Tidy("Maker(R) i0-0000 CPU @ 3.60GHz"));
        Assert.Equal(["AMD Sample Graphics"], ComponentNames.FromLines([@"AMD Sample(TM) Graphics|1.2.3|PCI\VEN_1002&DEV_0001", @"NVIDIA Sample|4.5|pci\ven_10de&dev_0002"], GpuMaker.Amd));
        string[] ids = ["# list", "1002  Advanced Micro Devices", "\t0001  Chipname [Sample 100]", "\t\t0001 0002  Board", "10de  NVIDIA Corporation", "\t0001  GX1"];
        Assert.Equal("AMD Sample 100", ComponentNames.FromPciIds(ids, "1002", "0001"));
        Assert.Equal("NVIDIA GX1", ComponentNames.FromPciIds(ids, "10de", "0001"));
        Assert.Null(ComponentNames.FromPciIds(ids, "1002", "0009"));
    }

    private static string Smi(string temperature, string width, string thermal) => $"""
        ==============NVSMI LOG==============
        Driver Version                            : 999.00
        Attached GPUs                             : 1
        GPU 00000000:01:00.0
            Product Name                          : NVIDIA Sample Card
            Serial Number                         : 123
            PCI
                GPU Link Info
                    PCIe Generation
                        Max                       : 4
                        Current                   : 1
                    Link Width
                        Max                       : 16x
                        Current                   : {width}
            Clocks Event Reasons
                SW Power Cap                      : Active
                HW Slowdown                       : Not Active
                    HW Thermal Slowdown           : {thermal}
                    HW Power Brake Slowdown       : Not Active
                SW Thermal Slowdown               : Not Active
            Temperature
                GPU Current Temp                  : {temperature}
                GPU Shutdown Temp                 : 98 C
        """;

    [Fact]
    public void An_nvidia_card_is_judged_while_it_works()
    {
        var rest = ComponentHealth.ParseNvidia(Smi("40 C", "1x", "Not Active")).Single();
        var work = ComponentHealth.ParseNvidia(Smi("61 C", "16x", "Not Active").Replace("\n", "\r\n")).Single();
        Assert.Equal(new NvidiaState("NVIDIA Sample Card", 61, 16, 16, false, false), work);
        // The narrow link of a card at rest is no fault, nor is the normal power limit.
        Assert.Equal(CheckState.Ok, HardwareCheck.NvidiaHealth([rest, work]).State);
        Assert.Contains("61 °C", HardwareCheck.NvidiaHealth([rest, work]).Detail);
        Assert.Equal(CheckState.Warning, HardwareCheck.NvidiaHealth([rest]).State);
        var hot = HardwareCheck.NvidiaHealth([work, ComponentHealth.ParseNvidia(Smi("90 C", "16x", "Active")).Single()]);
        Assert.Equal(CheckState.Warning, hot.State);
        Assert.NotNull(hot.Advice);
        // A card that tells nothing is not judged.
        Assert.Equal(CheckState.Skipped, HardwareCheck.NvidiaHealth([ComponentHealth.ParseNvidia(Smi("N/A", "N/A", "N/A")).Single()]).State);
    }

    [Fact]
    public void An_old_amd_driver_is_seen_from_vceenccs_log()
    {
        var (runtime, sdk) = ComponentHealth.ParseAmf("GPU:           AMD\nAMF:           Runtime 1.4.33 / SDK 1.5.0\n")!.Value;
        Assert.Equal(CheckState.Warning, HardwareCheck.AmfHealth(runtime, sdk).State);
        Assert.Equal(CheckState.Ok, HardwareCheck.AmfHealth(new Version(1, 5, 2), sdk).State);
        Assert.Null(ComponentHealth.ParseAmf("nothing"));
    }

    [Fact]
    public void Disks_are_judged_as_the_system_says()
    {
        var d = ComponentHealth.ParseWindowsDrives("0|4|Fast disk\r\n2|3|Old disk\r\n5|0|Stick\r\n\r\n");
        Assert.Equal([new("Fast disk", true, DriveHealth.Healthy), new("Old disk", false, DriveHealth.Failing), new DriveState("Stick", null, DriveHealth.Unknown)], d);
        Assert.Equal([CheckState.Ok, CheckState.Warning, CheckState.Skipped], d.Select(x => HardwareCheck.DriveVerdict(x).State));
        Assert.Equal(DriveHealth.Healthy, ComponentHealth.ParseDiskutil("   Device / Media Name:       SSD\n   SMART Status:              Verified\n   Solid State:               Yes\n").Single().Health);
        Assert.Empty(ComponentHealth.ParseDiskutil("Could not find disk"));
    }

    [Fact]
    public void Memory_is_judged_by_what_is_free_and_what_kna_may_use()
    {
        const long gb = 1L << 30;
        Assert.Equal(CheckState.Ok, HardwareCheck.MemoryHealth((8 * gb, 16 * gb), 16 * gb).State);
        Assert.Equal(CheckState.Warning, HardwareCheck.MemoryHealth((15 * gb, 16 * gb), 16 * gb).State);
        // A container with a limit of its own.
        Assert.Equal(CheckState.Warning, HardwareCheck.MemoryHealth((2 * gb, 16 * gb), gb).State);
        Assert.Equal(CheckState.Skipped, HardwareCheck.MemoryHealth(null, gb).State);
    }

    [Fact]
    public void The_processors_heat_is_unknown_when_the_system_does_not_count()
    {
        Assert.Equal(CheckState.Skipped, HardwareCheck.ProcessorHeat(null, null).State);
        Assert.Equal(CheckState.Ok, HardwareCheck.ProcessorHeat(7, 7).State);
        Assert.Equal(CheckState.Warning, HardwareCheck.ProcessorHeat(7, 9).State);
    }

    [Fact]
    public async Task The_disk_is_timed_and_nothing_stays_on_it()
    {
        var dir = Directory.CreateTempSubdirectory("kna-write-").FullName;
        Assert.True(await ComponentHealth.WriteSpeedAsync(dir, CancellationToken.None, megabytes: 8) > 0);
        Assert.Empty(Directory.GetFiles(dir));
        Directory.Delete(dir);
    }

    [Fact]
    public void A_warning_about_the_computer_comes_with_its_advice_and_does_not_say_that_kna_fails()
    {
        CheckResult[] results = [R(CheckTopic.Convert, EncoderBackend.Software, codec: VideoCodec.HEVC, bits: 10), new("Health", "Disk", CheckState.Warning, "failing", 0) { Topic = CheckTopic.Health, Advice = "Copy it" },
            new("Health", "Memory", CheckState.Warning, "failing", 0) { Topic = CheckTopic.Health, Advice = "Close it" }];
        Assert.Equal(CheckAnswer.Yes, CheckVerdict.From(results).Answer);
        Assert.Equal(["Copy it", "Close it"], CheckCause.From(results).Select(c => c.Advice));
        Assert.Contains("Copy it", CheckCause.Describe(CheckCause.From(results)));
    }
}
