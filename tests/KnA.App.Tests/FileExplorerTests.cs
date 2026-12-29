using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.Views;
using KnA.Core.Files;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

public class FileExplorerTests
{
    private static async Task Pump(Func<bool> until, int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!until() && sw.ElapsedMilliseconds < timeoutMs) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var dir = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task The_file_manager_browses_sorts_and_changes_this_computers_folders()
    {
        var root = Directory.CreateTempSubdirectory("kna-fm-").FullName;
        var data = Directory.CreateTempSubdirectory("kna-fm-data-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "Anime"));
        File.WriteAllBytes(Path.Combine(root, "b.mkv"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(root, "a.srt"), new byte[10]);
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        if (queue.Tools is not null)
        {
            await KnA.Core.Processing.ProcessRunner.RunAsync(queue.Tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc=s=320x180:d=3", "-c:v", "libx264", Path.Combine(root, "clip.mkv")]);
        }
        var queued = new List<string>();
        var fs = new LocalFileSystem(() => queue.Tools, data);
        var w = new FileExplorerWindow(fs, p => { queued.AddRange(p); return Task.CompletedTask; }, root) { Width = 1300, Height = 800 };
        w.Show();
        var list = w.GetVisualDescendants().OfType<ListBox>().First(l => l.SelectionMode == SelectionMode.Multiple);
        await Pump(() => list.ItemsSource?.Cast<object>().Count() >= 3);
        var names = list.ItemsSource!.Cast<FileExplorerWindow.Entry>().Select(e => e.Item.Name).ToList();
        Assert.Equal("Anime", names[0]);                       // folders first
        Assert.Contains("b.mkv", names);

        // Select the video: the properties pane reads it.
        var clip = list.ItemsSource!.Cast<FileExplorerWindow.Entry>().FirstOrDefault(e => e.Item.Name == "clip.mkv") ?? list.ItemsSource!.Cast<FileExplorerWindow.Entry>().First(e => e.Item.Name == "b.mkv");
        list.SelectedItem = clip;
        await Pump(() => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Size") == true || t.Text?.Contains("Dimensione") == true), 10000);
        await Pump(() => false, 1500);
        Shot(w, "explorer-details.png");

        // Copy the subtitle into the folder (background operation), then move the copy to the system's trash path is not
        // checked here (desktop trash differs by system); rename and new folder are.
        await fs.TransferAsync([Path.Combine(root, "a.srt")], Path.Combine(root, "Anime"), move: false);
        await Pump(() => File.Exists(Path.Combine(root, "Anime", "a.srt")));
        Assert.True(File.Exists(Path.Combine(root, "Anime", "a.srt")));
        var renamed = await fs.RenameAsync(Path.Combine(root, "b.mkv"), "c.mkv");
        Assert.True(File.Exists(renamed));
        await fs.CreateFolderAsync(root, "Nuova");
        Assert.True(Directory.Exists(Path.Combine(root, "Nuova")));
        var found = await fs.SearchAsync(root, "a.srt", false);
        Assert.Equal(2, found.Count);

        // The icon view with a video thumbnail.
        var view = w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "▦");
        view.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Pump(() => false, 3000);
        Shot(w, "explorer-icons.png");
        w.Close();
    }
}
