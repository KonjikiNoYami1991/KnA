using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>The audio converter in the desktop app: albums in the queue with their tracks, the Music window.</summary>
public class MusicUiTests
{
    private static async Task Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var dir = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
    }

    [AvaloniaFact]
    public async Task A_dropped_album_is_one_job_with_its_tracks_and_the_music_window_edits_it()
    {
        var root = Directory.CreateTempSubdirectory("kna-music-ui-").FullName;
        var album = Path.Combine(root, "Artist - Album");
        foreach (var f in new[] { "CD1/01 Intro.flac", "CD1/02 Song.flac", "CD2/01 Outro.flac" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(album, f))!);
            File.WriteAllBytes(Path.Combine(album, f), [1, 2, 3]);
        }
        var queue = new QueueService(new SettingsStore(Path.Combine(root, "data")), restoreQueue: false);
        var vm = new MainViewModel(queue) { IsPro = true };
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        await Pump(300);

        await vm.DropAsync([album]);
        await Pump(500);
        var job = Assert.Single(vm.Jobs);
        Assert.True(job.IsMusic);
        Assert.False(job.ProVideo);                       // no video editor for an album
        Assert.Equal(3, job.Tracks.Count);
        Assert.Contains(job.Chips, c => c.Text.StartsWith("♪ FLAC"));
        job.TracksOpen = true;
        await Pump(300);
        var names = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("CD1" + Path.DirectorySeparatorChar + "01 Intro.flac", names);
        Shot(w, "app-11-music-queue.png");

        var mw = new MusicWindow(vm, [job.Job]);
        mw.Show();
        await Pump(300);
        Assert.Contains(mw.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == L("FLAC compression level"));
        Shot(mw, "app-12-music-window.png");
        vm.UpdateMusic([job.Id], job.Job.Music!.Settings with { Format = MusicFormat.Mp3 });
        await Pump(300);
        Assert.Equal(MusicFormat.Mp3, job.Job.Music!.Settings.Format);
        Assert.Contains(job.Chips, c => c.Text.StartsWith("♪ MP3 V0"));
        mw.Close();
        w.Close();
        queue.Dispose();
    }

    private static string L(string text) => KnA.Core.Localization.L.T(text).ToUpper(System.Globalization.CultureInfo.CurrentCulture);
}
