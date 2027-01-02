using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>"Does KnA suit this computer?": the button of the main window and the answer in the window.</summary>
public class HardwareCheckUiTests
{
    private static async Task Pump(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task The_answer_is_shown_in_plain_words()
    {
        if (OperatingSystem.IsWindows()) return;
        var data = Directory.CreateTempSubdirectory("kna-check-ui-").FullName;
        var verdict = new CheckVerdict(CheckAnswer.Yes, "KnA suits this device",
            [new CheckPoint(CheckState.Ok, "Converting videos", "H.264, HEVC"), new CheckPoint(CheckState.Skipped, "Graphics card", "None")]) { Speeds = [new CheckSpeed("Processor", 55, "53 min", "≈ 3 h 30 min")] };
        string Json(CheckEvent e) => System.Text.Json.JsonSerializer.Serialize(e, CommandLine.EventJson);
        var script = Path.Combine(data, "fake.sh");
        // Two made-up cards and the processor: the comparison is built from their results.
        CheckResult Card(EncoderBackend? b, string device, VideoCodec codec, CheckState state = CheckState.Ok, int bits = 10) =>
            new("Cards", $"{device} {codec}", state, "", 1) { Topic = CheckTopic.Convert, Backend = b, Device = device, Codec = codec, Bits = bits };
        CheckResult Fast(EncoderBackend b, string device, double fps) => new("Cards", device + " speed", CheckState.Ok, "", 1) { Topic = CheckTopic.Speed, Backend = b, Device = device, Fps = fps };
        CheckResult[] cards =
        [
            Card(EncoderBackend.Nvenc, "Sample Big Card", VideoCodec.H264, bits: 8), Card(EncoderBackend.Nvenc, "Sample Big Card", VideoCodec.HEVC), Card(EncoderBackend.Nvenc, "Sample Big Card", VideoCodec.AV1),
            Fast(EncoderBackend.Nvenc, "Sample Big Card", 480), Card(EncoderBackend.Amf, "Sample Integrated Graphics", VideoCodec.H264, bits: 8), Card(EncoderBackend.Amf, "Sample Integrated Graphics", VideoCodec.HEVC, bits: 8),
            Card(EncoderBackend.Amf, "Sample Integrated Graphics", VideoCodec.AV1, CheckState.Skipped), Fast(EncoderBackend.Amf, "Sample Integrated Graphics", 170),
            Card(EncoderBackend.Software, "Sample Processor 9", VideoCodec.H264, bits: 8), Card(EncoderBackend.Software, "Sample Processor 9", VideoCodec.HEVC), Fast(EncoderBackend.Software, "Sample Processor 9", 50),
            .. new[] { ("fast", 127.0), ("balanced", 126.0), ("best", 116.0) }.Select(p => new CheckResult("Cards", "Profile " + p.Item1, CheckState.Ok, "", 1) { Backend = EncoderBackend.Software, Profile = p.Item1, Fps = p.Item2 }),
            // The integrated one makes a better picture at the same size (six points for a doubling: three are worth 30 %).
            .. new[] { (EncoderBackend.Nvenc, 0.0), (EncoderBackend.Amf, 3.0), (EncoderBackend.Software, 6.0) }.Select(q => new CheckResult("Quality", q.Item1.Display(), CheckState.Ok, "", 1)
            {
                Backend = q.Item1, Quality = new ProfileQuality(q.Item1, QualityClip.Version, [.. from s in Enumerable.Range(0, 3) from d in Enumerable.Range(0, 4) select new QualityPoint(s, 1000 << d, 70 + 6 * d + q.Item2)], 11),
            }),
            new("Health", "Memory", CheckState.Warning, "1.2 GB free of 16 GB", 0) { Topic = CheckTopic.Health, Advice = "Close other programs." },
        ];
        var lines = string.Concat(cards.Select(c => $"echo '{Json(new CheckEvent("result", Result: c))}'\n"));
        File.WriteAllText(script, lines + $"echo '{Json(new CheckEvent("report", script))}'\necho '{Json(new CheckEvent("result", Result: new CheckResult("CPU", "HEVC", CheckState.Ok, "", 1)))}'\necho '{Json(new CheckEvent("result", Result: new CheckResult("Jobs", "Trim", CheckState.Failed, "broken pipe", 1)))}'\necho '{Json(new CheckEvent("done", Verdict: verdict))}'\n");
        using var host = new HardwareCheckHost(new SettingsStore(data), () => false) { Command = ("/bin/sh", [script]) };
        IReadOnlyList<CheckResult>? ended = null;
        host.Ended += r => ended = r;
        var w = new HardwareCheckWindow(host);
        w.Show();
        // Before the test: what it looks at.
        Assert.Contains("HDR, HDR10+ and Dolby Vision", w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Videos of every kind", w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Shot(w, "app-59-hardware-check-before.png");
        Button Named(string text) => w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
        var start = Named("Start the test");
        start.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Pump(() => host.Status is { Running: false, Verdict: not null } && start.Content as string == "Test again");
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("KnA suits this device", texts);
        Assert.Contains("Graphics card", texts);
        Assert.Contains("53 min", texts);
        Assert.Contains(texts, t => t?.Contains("≈: 4K worked out from Full HD") == true);
        Assert.Contains("What did not work, and why", texts);
        Assert.Contains("broken pipe", texts);
        Assert.Contains("Component by component", texts);
        Assert.Contains("Sample Integrated Graphics", texts);
        Assert.Contains(texts, t => t?.Contains("AV1: yes with Sample Big Card; no with Sample Integrated Graphics.") == true);
        Assert.Contains("Close other programs.", texts);
        Assert.Contains("With the settings of “Best quality”, at the same file size (estimate)", texts);
        Assert.Contains(texts, x => x?.StartsWith("the best here; a two-hour film in about ") == true);
        Assert.Contains(texts, x => x?.StartsWith("about 100 % bigger files for the same quality; a two-hour film in about ") == true);
        // The quality profiles, fitted to what was just timed, and the same results handed to the queue.
        Assert.Contains("Quality profiles for this computer", texts);
        Assert.Contains("This computer — Best quality", texts);
        Assert.Contains(ended!, r => r.Profile == "best");
        Assert.Equal(5, w.GetVisualDescendants().OfType<Expander>().Count());
        w.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "Only what did not go well").IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, w.GetVisualDescendants().OfType<Expander>().Count());
        Assert.True(Named("Save the report…").IsVisible);
        Shot(w, "app-60-hardware-check.png");
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_main_window_offers_the_test()
    {
        var queue = new QueueService(new SettingsStore(Directory.CreateTempSubdirectory("kna-check-main-").FullName), restoreQueue: false);
        var w = new MainWindow { DataContext = new MainViewModel(queue), Width = 1440, Height = 900 };
        w.Show();
        await Pump(() => w.FindControl<Button>("TestComputer") is { IsVisible: true });
        Assert.True(w.FindControl<Button>("TestComputer")!.IsEnabled);
        Assert.True(w.FindControl<Button>("TestComputerEmpty")!.IsVisible);
        Shot(w, "app-61-main-check.png");
        w.Close();
    }
}
