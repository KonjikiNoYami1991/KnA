using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

/// <summary>Watch folders whose results land in the watched folder itself, or next to one with a similar name.</summary>
public sealed class WatchFolderTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private static readonly JobSettings Light = new() { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Backend = EncoderBackend.Software, Quality = QualityLevel.Draft, Resolution = 240 };

    private (QueueService Queue, WatchFolderService Watch, string Folder) New(string name, Func<string, WatchFolder> make, string? template = null)
    {
        var root = Path.Combine(fx.Dir, "watching-" + name);
        var folder = Directory.CreateDirectory(Path.Combine(root, "in")).FullName;
        var queue = new QueueService(new SettingsStore(Path.Combine(root, "data")), restoreQueue: false);
        if (template is not null) queue.Settings.OutputNameTemplate = template;
        var watch = new WatchFolderService(queue);
        watch.Save([make(folder) with { Path = folder, Settings = Light, IntervalSeconds = 86400, SettleSeconds = 0 }]);
        return (queue, watch, folder);
    }

    /// <summary>Looks at the folder until <paramref name="done"/>: a file is taken the second time it is seen unchanged.</summary>
    private static async Task ScanAsync(WatchFolderService w, Func<bool> done, int seconds = 60)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !done() && DateTime.UtcNow < end; await Task.Delay(50)) w.ScanNow(w.Folders[0].Id);
        Assert.True(done());
    }

    private static async Task ScanAgainAsync(WatchFolderService w)
    {
        for (int i = 0; i < 6; i++) { w.ScanNow(w.Folders[0].Id); await Task.Delay(50); }
    }

    [FfmpegFact]
    public async Task A_result_in_the_watched_folder_is_not_converted_again_whatever_its_name()
    {
        // A name of the user's own, without KnA's "[…]": nothing in it says that KnA wrote the file.
        var (q, w, folder) = New("loop", _ => new WatchFolder(), template: "{name} {codec}");
        using (q)
        using (w)
        {
            File.Copy(fx.Black, Path.Combine(folder, "film.mkv"));
            await ScanAsync(w, () => q.Jobs.Any(j => j.Status is JobStatus.Done or JobStatus.Warning or JobStatus.Error) && !q.IsRunning);
            var job = q.Jobs[0];
            Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
            Assert.Equal(folder, Path.GetDirectoryName(job.OutputPath));
            await ScanAgainAsync(w);
            Assert.Single(q.Jobs);
            // Also once the job is no longer in the list, and after a restart.
            q.Remove([job.Id]);
            await ScanAgainAsync(w);
            Assert.Empty(q.Jobs);
        }
        using var q2 = new QueueService(new SettingsStore(q.Store.DataDirectory), restoreQueue: false);
        using var w2 = new WatchFolderService(q2);
        await ScanAgainAsync(w2);
        Assert.Empty(q2.Jobs);
    }

    [FfmpegFact]
    public async Task Only_what_is_inside_the_results_folder_is_left_out()
    {
        var (q, w, folder) = New("similar", f => new WatchFolder { OutputFolder = Path.Combine(f, "out"), AutoStart = false });
        using (q)
        using (w)
        {
            foreach (var d in new[] { "out", "out takes", "_done", "_done earlier" }) File.Copy(fx.Black, Path.Combine(Directory.CreateDirectory(Path.Combine(folder, d)).FullName, d + ".mkv"));
            await ScanAsync(w, () => q.Jobs.Count >= 2);
            await ScanAgainAsync(w);
            Assert.Equal(["_done earlier.mkv", "out takes.mkv"], q.Jobs.Select(j => j.FileName).Order(StringComparer.Ordinal));
        }
    }

    [FfmpegFact]
    public async Task Results_kept_in_the_watched_folder_do_not_switch_it_off()
    {
        var (q, w, folder) = New("same", f => new WatchFolder { OutputFolder = f, AutoStart = false });
        using (q)
        using (w)
        {
            File.Copy(fx.Black, Path.Combine(folder, "film.mkv"));
            await ScanAsync(w, () => q.Jobs.Count == 1, seconds: 10);
        }
    }
}
