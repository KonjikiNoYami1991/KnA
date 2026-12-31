using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>A failed job of the main window's queue says why, in plain words.</summary>
public class JobExplanationUiTests
{
    [AvaloniaFact]
    public void The_queue_explains_what_it_knows_and_says_what_it_does_not()
    {
        var data = Directory.CreateTempSubdirectory("kna-why-ui-").FullName;
        using var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var files = new[] { "Holiday.mkv", "Concert.mkv", "Lesson.mkv", "Trailer.mkv" }.Select(n => Path.Combine(data, n)).ToList();
        foreach (var f in files) File.WriteAllText(f, "x");
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1280, Height = 1000 };
        w.Show();
        var jobs = queue.AddPaths(files, new KnA.Core.Encoding.JobSettings());
        void Set(int i, JobStatus status, string message)
        {
            jobs[i].Status = status;
            jobs[i].Message = message;
            jobs[i].Causes = KnownCauses.Of(status, message, "");
        }
        Set(0, JobStatus.Error, "[out#0/matroska @ 0x5] Error writing trailer: No space left on device");
        Set(1, JobStatus.Error, "[enc @ 0x5] something nobody has seen");
        Set(2, JobStatus.Warning, L.T("Subtitle track \"{0}\" ({1}) cannot be stored in {2}: skipped.", "Full", "PGS", "MP4"));
        Set(3, JobStatus.Error, L.T("The trim end must be after the start."));
        Dispatcher.UIThread.RunJobs();
        foreach (var j in vm.Jobs) j.Refresh();
        Dispatcher.UIThread.RunJobs();
        if (Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            w.CaptureRenderedFrame()?.Save(Path.Combine(dir, "app-62-why-it-failed.png"), PngBitmapEncoderOptions.Default);
        }
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        foreach (var t in new[] { "The disk is full", JobExplanation.UnknownTitle, "Some subtitles do not fit in this kind of file" }) Assert.Contains(L.T(t), texts);
        Assert.Contains(jobs[0].Message, texts);   // the original stays below
        Assert.Single(texts, jobs[3].Message);     // KnA's own plain sentence: once, with nothing added
        Assert.Equal(3, w.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible && b.Content as string == L.T("Open the log")));
        // In client mode the disk is the server's.
        jobs[0].ExplainedAs(new JobExplanation([new CauseNote("The disk is full", "x", true)], null));
        vm.Jobs[0].Refresh();
        Assert.Equal(L.T("On the server: {0}", L.T("The disk is full")), vm.Jobs[0].Causes[0].Title);
        Assert.Null(vm.Jobs[0].Message);
        w.Close();
    }
}
