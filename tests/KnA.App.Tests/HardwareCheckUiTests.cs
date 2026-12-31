using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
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
        File.WriteAllText(script, $"echo '{Json(new CheckEvent("report", script))}'\necho '{Json(new CheckEvent("result", Result: new CheckResult("CPU", "HEVC", CheckState.Ok, "", 1)))}'\necho '{Json(new CheckEvent("result", Result: new CheckResult("Jobs", "Trim", CheckState.Failed, "broken pipe", 1)))}'\necho '{Json(new CheckEvent("done", Verdict: verdict))}'\n");
        using var host = new HardwareCheckHost(new SettingsStore(data), () => false) { Command = ("/bin/sh", [script]) };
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
        Assert.Equal(2, w.GetVisualDescendants().OfType<Expander>().Count());
        w.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "Only what did not go well").IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Single(w.GetVisualDescendants().OfType<Expander>());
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
