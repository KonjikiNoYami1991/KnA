using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>Alone: the language of the interface belongs to the whole program.</summary>
[CollectionDefinition(nameof(WindowTour), DisableParallelization = true)]
public sealed class WindowTour;

/// <summary>
/// Every window and every tab opens and draws, in both languages and themes (a toolkit update breaks templates and
/// styles, which only fail when shown). With KNA_SCREENSHOTS the pictures are kept, to be looked at side by side.
/// </summary>
[Collection(nameof(WindowTour))]
public class WindowTourTests
{
    private static readonly string? Shots = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is { Length: > 0 } d ? d : null;

    private static async Task Settle(Func<bool>? until = null, int timeoutMs = 20000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int least = Shots is null ? 100 : 1200;   // pictures wait for what is read in the background
        while (sw.ElapsedMilliseconds < least || until?.Invoke() == false && sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Look(Window w, string name)
    {
        await Settle();
        using var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Shots is null) return;
        Directory.CreateDirectory(Shots);
        frame.Save(Path.Combine(Shots, $"tour-{L.Language}-{name}.png"), PngBitmapEncoderOptions.Default);
    }

    private static async Task Show(Window w, string name)
    {
        w.Show();
        await Look(w, name);
        w.Close();
    }

    private static async Task EachTab(Window w, string name)
    {
        w.Show();
        await Settle();
        TabControl Tabs() => w.GetVisualDescendants().OfType<TabControl>().First();
        var tags = Tabs().Items.OfType<TabItem>().Select(t => (string)t.Tag!).ToList();
        Assert.NotEmpty(tags);
        foreach (var tag in tags)
        {
            Tabs().SelectedItem = Tabs().Items.OfType<TabItem>().First(t => (string?)t.Tag == tag);
            await Look(w, $"{name}-{tag}");
        }
        w.Close();
    }

    [AvaloniaFfmpegFact]
    public async Task Every_window_and_tab_draws_in_both_languages()
    {
        var before = L.Override;
        var dir = Directory.CreateTempSubdirectory("kna-tour-").FullName;
        try
        {
            foreach (var (language, theme) in new[] { ("en", "Dark"), ("it", "Light") })
            {
                L.Override = language;
                App.ApplyTheme(theme);
                await Tour(Path.Combine(dir, language));
            }
        }
        finally
        {
            L.Override = before;
            App.ApplyTheme("Dark");
            Directory.Delete(dir, true);
        }
    }

    private static async Task Tour(string dir)
    {
        var data = Path.Combine(dir, "data");
        var album = Directory.CreateDirectory(Path.Combine(dir, "Album")).FullName;
        new SettingsStore(data).Save(new AppSettings { Language = L.Override, CheckUpdatesOnStart = false });
        using var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var film = Path.Combine(dir, "Film.mkv");
        var made = await ProcessRunner.RunAsync(queue.Tools!.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=24:d=4", "-f", "lavfi", "-i", "sine=d=4",
            "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-metadata:s:a:0", "language=ita", film]);
        Assert.True(File.Exists(film), made.StdErr);
        await ProcessRunner.RunAsync(queue.Tools.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=d=2", "-metadata", "title=One", "-metadata", "album=Album", Path.Combine(album, "01 One.flac")]);

        // no password is kept for this made-up user: the browser opens and says so, nothing is asked to a server
        queue.Settings.Subsonic.Add(new SubsonicAccount { Id = "acc", Name = "Home", Url = "127.0.0.1:9", User = "nobody-" + Guid.NewGuid().ToString("N") });

        var vm = new MainViewModel(queue);
        var main = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = main;
        main.Show();
        await Look(main, "main-empty");
        vm.AddPaths([film]);
        await Settle(() => vm.Jobs.Count > 0 && vm.Jobs.All(j => j.Job.Media is not null));
        var job = Assert.Single(vm.Jobs).Job;
        vm.IsPro = false;
        await Look(main, "main-quick");
        vm.IsPro = true;
        await Look(main, "main-pro");

        var engine = new LocalEditorEngine(queue);
        await EachTab(new JobEditorWindow(engine, job, "preset") { Width = 1280, Height = 1000 }, "editor");
        await Show(new JobEditorWindow(engine, job, JobEditorTabs.TrimOnly) { Width = 960, Height = 640 }, "trim");
        await EachTab(new SettingsWindow(queue, vm: vm) { Width = 900, Height = 1300 }, "settings");
        await Show(new PresetManagerWindow(queue, () => vm.FormSettings, () => []), "presets");
        await Show(new PresetWizardWindow(engine), "wizard");
        await Show(new AiAssistantWindow(engine, vm.FormSettings), "ai");
        await Show(new AiSetupWindow(queue), "ai-setup");
        await Show(new MusicWindow(vm, []), "music");
        await Show(new TaggerWindow(queue, album), "tagger");
        await Show(new SubsonicBrowserWindow(new LocalSubsonicSource(queue), new MusicSettings()), "subsonic");
        await Show(new HardwareCheckWindow(vm.HardwareCheck), "hardware");
        main.Close();
    }
}
