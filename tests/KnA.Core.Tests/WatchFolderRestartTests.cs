using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

/// <summary>KnA closed, killed or started again while a watch folder's files are at work: nothing forgotten, nothing done twice.</summary>
public sealed class WatchFolderRestartTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private static readonly JobSettings Quick = new() { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Backend = EncoderBackend.Software, Quality = QualityLevel.Draft, Resolution = 240 };
    /// <summary>Slow enough to be interrupted.</summary>
    private static readonly JobSettings Slow = Quick with { Quality = QualityLevel.High, Resolution = 480 };

    /// <summary>One start of KnA on a data folder.</summary>
    private sealed class Run : IDisposable
    {
        public QueueService Queue { get; }
        public WatchFolderService Watch { get; }
        public Run(string data)
        {
            Queue = new QueueService(new SettingsStore(data));
            Watch = new WatchFolderService(Queue);
        }

        public void Scan() { foreach (var f in Watch.Folders) Watch.ScanNow(f.Id); }

        public async Task Until(Func<bool> done, string what, int seconds = 180)
        {
            for (var end = DateTime.UtcNow.AddSeconds(seconds); !done() && DateTime.UtcNow < end; await Task.Delay(50)) Scan();
            Assert.True(done(), what + "\n" + string.Join("\n", Queue.Jobs.Select(j => $"{j.Status} {j.SourcePath} {j.Message}\n{j.Log}")));
        }

        public async Task ScanAgain() { for (int i = 0; i < 6; i++) { Scan(); await Task.Delay(50); } }

        public void Dispose() { Watch.Dispose(); Queue.Dispose(); }
    }

    private static bool Finished(QueueJob j) => j.Status is JobStatus.Done or JobStatus.Warning;

    private (string Data, string Folder, string Results) Folders(string name)
    {
        var root = Path.Combine(fx.Dir, "restart-" + name);
        return (Path.Combine(root, "data"), Directory.CreateDirectory(Path.Combine(root, "in")).FullName, Path.Combine(root, "out"));
    }

    private static WatchFolder Entry(string folder, string results, JobSettings s, WatchAfterSuccess after = WatchAfterSuccess.MoveToDoneFolder, bool start = true) =>
        new() { Path = folder, OutputFolder = results, Settings = s, AfterSuccess = after, AutoStart = start, IntervalSeconds = 86400, SettleSeconds = 0 };

    private static string Away(string folder, string name) => Path.Combine(folder, WatchFolderService.DoneFolderName, name);

    private static void CopyFolder(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target, true);
        }
    }

    private async Task<string> LongFilmAsync()
    {
        var film = Path.Combine(fx.Dir, "long.mkv");
        if (File.Exists(film)) return film;
        var r = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25:duration=15", "-c:v", "libx264", "-preset", "ultrafast", film]);
        Assert.True(r.ExitCode == 0, r.StdErr);
        return film;
    }

    /// <summary>Closed properly, or killed (the data folder as it was at that moment): the film is finished without a Start, then put away.</summary>
    [FfmpegFact]
    public Task A_film_interrupted_by_closing_KnA_is_finished_and_put_away() => InterruptedAsync(killed: false);

    [FfmpegFact]
    public Task A_film_interrupted_by_a_crash_is_finished_and_put_away() => InterruptedAsync(killed: true);

    private async Task InterruptedAsync(bool killed)
    {
        var (data, folder, results) = Folders("middle" + killed);
        var film = Path.Combine(folder, "film.mkv");
        var next = data;
        using (var run = new Run(data))
        {
            run.Watch.Save([Entry(folder, results, Slow)]);
            File.Copy(await LongFilmAsync(), film);
            await run.Until(() => run.Queue.CurrentJob?.Progress is not null, "not started");
            if (killed)
            {
                run.Queue.SaveQueue();
                CopyFolder(data, next = data + "-killed");
            }
            await run.Queue.StopAsync(closing: true);
        }
        Assert.True(File.Exists(film));
        using var again = new Run(next);
        await again.Until(() => File.Exists(Away(folder, "film.mkv")), "not finished and put away");
        Assert.True(Finished(Assert.Single(again.Queue.Jobs)));
        Assert.False(File.Exists(film));
        Assert.Single(Directory.GetFiles(results));
        await again.ScanAgain();
        Assert.Single(again.Queue.Jobs);
    }

    /// <summary>What the person stopped stays stopped.</summary>
    [FfmpegFact]
    public async Task A_queue_stopped_by_hand_waits_after_a_restart()
    {
        var (data, folder, results) = Folders("stopped");
        using (var run = new Run(data))
        {
            run.Watch.Save([Entry(folder, results, Slow)]);
            foreach (var n in new[] { "a.mkv", "b.mkv" }) File.Copy(await LongFilmAsync(), Path.Combine(folder, n));
            await run.Until(() => run.Queue.IsRunning && run.Queue.Jobs.Count == 2, "not started");
            await run.Queue.StopAsync();
        }
        using var again = new Run(data);
        await again.ScanAgain();
        Assert.False(again.Queue.IsRunning);
        Assert.Equal(2, again.Queue.Jobs.Count);
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    /// <summary>Quick mode and "split" make several jobs of one film: it goes away after the last, never while a part still needs it.</summary>
    [FfmpegFact]
    public async Task A_film_cut_into_parts_is_deleted_after_the_last_part()
    {
        var (data, folder, results) = Folders("parts");
        var film = Path.Combine(folder, "film.mkv");
        using var run = new Run(data);
        run.Watch.Save([Entry(folder, results, Quick, WatchAfterSuccess.Delete, start: false)]);
        File.Copy(fx.Black, film);
        await run.Until(() => run.Queue.Jobs.Count == 1 && run.Queue.Jobs[0].Media is not null, "not taken");
        await run.Queue.SetEditAsync(run.Queue.Jobs[0].Id, new JobEdit { OutputFolder = results, Segments = [new(0, 5), new(5, 10), new(10, 20)] });
        Assert.Equal(3, run.Queue.SplitSegments(run.Queue.Jobs[0].Id).Count);
        run.Queue.Start();
        await run.Until(() => !run.Queue.IsRunning, "not finished");
        Assert.All(run.Queue.Jobs, j => Assert.True(Finished(j), j.Message + "\n" + j.Log));
        Assert.Equal(3, Directory.GetFiles(results).Length);
        Assert.False(File.Exists(film));
    }

    /// <summary>A part taken out of the list is only in the original.</summary>
    [FfmpegFact]
    public async Task A_film_with_a_part_not_converted_is_not_deleted()
    {
        var (data, folder, results) = Folders("part-removed");
        var film = Path.Combine(folder, "film.mkv");
        using var run = new Run(data);
        run.Watch.Save([Entry(folder, results, Quick, WatchAfterSuccess.Delete, start: false)]);
        File.Copy(fx.Black, film);
        await run.Until(() => run.Queue.Jobs.Count == 1 && run.Queue.Jobs[0].Media is not null, "not taken");
        await run.Queue.SetEditAsync(run.Queue.Jobs[0].Id, new JobEdit { OutputFolder = results, Segments = [new(0, 5), new(5, 20)] });
        run.Queue.Remove([run.Queue.SplitSegments(run.Queue.Jobs[0].Id)[1].Id]);
        run.Queue.Start();
        await run.Until(() => !run.Queue.IsRunning && Finished(run.Queue.Jobs[0]), "not finished");
        await run.ScanAgain();
        Assert.True(File.Exists(film));
    }

    /// <summary>
    /// A film converted but not put away when KnA was closed (here: a film of that name was there already), and what the
    /// next start finds.
    /// </summary>
    private async Task<(Run Next, string Film, string Result, string Folder)> NotPutAwayAsync(string name, WatchAfterSuccess after, Action<string, string> meanwhile)
    {
        var (data, folder, results) = Folders(name);
        string film = Path.Combine(folder, "film.mkv"), taken = Away(folder, "film.mkv"), result;
        using (var run = new Run(data))
        {
            run.Watch.Save([Entry(folder, results, Quick)]);
            Directory.CreateDirectory(Path.GetDirectoryName(taken)!);
            File.WriteAllText(taken, "another film");
            File.Copy(fx.Black, film);
            await run.Until(() => run.Queue.Jobs.Any(Finished) && !run.Queue.IsRunning, "not converted");
            var job = Assert.Single(run.Queue.Jobs);
            Assert.True(File.Exists(film));
            Assert.Contains(L.T("The original stays in the watch folder: {0}", ""), job.Message);
            Assert.Equal("another film", File.ReadAllText(taken));
            result = job.OutputPath!;
            run.Queue.Settings.WatchFolders = [run.Watch.Folders[0] with { AfterSuccess = after }];
            run.Queue.SaveSettings();
        }
        File.Delete(taken);
        meanwhile(film, result);
        return (new Run(data), film, result, folder);
    }

    [FfmpegFact]
    public async Task A_converted_film_still_there_is_put_away_at_the_next_start()
    {
        var (run, film, _, folder) = await NotPutAwayAsync("pending", WatchAfterSuccess.MoveToDoneFolder, (_, _) => { });
        using (run)
        {
            await run.Until(() => File.Exists(Away(folder, "film.mkv")), "not put away");
            Assert.False(File.Exists(film));
            Assert.Single(run.Queue.Jobs);
        }
    }

    [FfmpegFact]
    public async Task An_original_is_never_deleted_without_its_whole_result()
    {
        var cases = new (string Name, Action<string, string> Meanwhile)[]
        {
            ("no-result", (_, result) => File.Delete(result)),
            ("empty-result", (_, result) => File.WriteAllBytes(result, [])),
            ("broken-result", (_, result) => File.WriteAllBytes(result, File.ReadAllBytes(result)[..2000])),
            ("short-result", (_, result) => File.Copy(fx.Ts, result, true)),
        };
        foreach (var (name, meanwhile) in cases)
        {
            var (run, film, _, _) = await NotPutAwayAsync(name, WatchAfterSuccess.Delete, meanwhile);
            using (run)
            {
                await run.ScanAgain();
                Assert.True(File.Exists(film), name);
                Assert.Null(Assert.Single(run.Queue.Jobs).Watched);
            }
        }
    }

    /// <summary>Another film saved under the same name is a new film, not the one that was converted.</summary>
    [FfmpegFact]
    public async Task A_film_replaced_meanwhile_is_not_deleted_but_converted()
    {
        var (run, film, _, _) = await NotPutAwayAsync("replaced", WatchAfterSuccess.Delete, (film, _) => File.Copy(fx.Ts, film, true));
        using (run)
        {
            await run.Until(() => run.Queue.Jobs.Count == 2 && !File.Exists(film), "the new film was not taken");
            Assert.All(run.Queue.Jobs, j => Assert.True(Finished(j)));
            Assert.NotEqual(run.Queue.Jobs[0].OutputPath, run.Queue.Jobs[1].OutputPath);
        }
    }

    /// <summary>Cut off after the file was queued and before the folder remembered it.</summary>
    [FfmpegFact]
    public async Task A_queued_file_not_yet_remembered_is_not_queued_twice()
    {
        var (data, folder, results) = Folders("unremembered");
        using (var run = new Run(data))
        {
            run.Watch.Save([Entry(folder, results, Quick, start: false)]);
            File.Copy(fx.Black, Path.Combine(folder, "film.mkv"));
            await run.Until(() => run.Queue.Jobs.Count == 1, "not taken");
        }
        File.WriteAllText(Path.Combine(data, "watch-state.json"), "[]");
        using var again = new Run(data);
        await again.ScanAgain();
        Assert.Single(again.Queue.Jobs);
    }

    /// <summary>The computer starts before its share: what waited there is converted when it is back, what was done is not done again.</summary>
    [FfmpegFact]
    public async Task A_share_that_is_not_there_at_the_start_loses_nothing()
    {
        var (data, folder, results) = Folders("share");
        using (var run = new Run(data))
        {
            File.Copy(fx.Black, Path.Combine(folder, "old.mkv"));
            run.Watch.Save([Entry(folder, results, Quick, start: false)]);
            File.Copy(fx.Black, Path.Combine(folder, "film.mkv"));
            await run.Until(() => run.Queue.Jobs.Count == 1, "not taken");
        }
        Directory.Move(folder, folder + "-unmounted");
        Directory.CreateDirectory(folder);
        using (var without = new Run(data))
        {
            await without.ScanAgain();
            Assert.Empty(without.Queue.Jobs);
            without.Watch.Save(without.Watch.Folders);
        }
        Directory.Delete(folder);
        Directory.Move(folder + "-unmounted", folder);
        using var again = new Run(data);
        await again.Until(() => again.Queue.Jobs.Count > 0, "forgotten");
        await again.ScanAgain();
        Assert.Equal("film.mkv", Assert.Single(again.Queue.Jobs).FileName);
    }

    /// <summary>A warning about something lost keeps the original; a mere note does not.</summary>
    [FfmpegFact]
    public async Task An_original_stays_when_its_result_lost_something()
    {
        var (data, folder, results) = Folders("loss");
        string hdr = Path.Combine(folder, "hdr.mkv"), pcm = Path.Combine(folder, "pcm.mkv");
        using var run = new Run(data);
        // HDR asked for and not possible in H.264: SDR. Uncompressed audio MP4 cannot hold: converted, as said.
        run.Watch.Save([Entry(folder, results, Quick with { Hdr = HdrMode.Preserve, Container = "mp4", AudioCodec = AudioCodec.Copy }, WatchAfterSuccess.Delete)]);
        File.Copy(fx.Hdr, hdr);
        var made = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-i", fx.Ts, "-c:v", "copy", "-c:a", "pcm_s16le", Path.Combine(fx.Dir, "pcm.mkv")]);
        Assert.True(made.ExitCode == 0, made.StdErr);
        File.Move(Path.Combine(fx.Dir, "pcm.mkv"), pcm);
        await run.Until(() => run.Queue.Jobs.Count == 2 && run.Queue.Jobs.All(Finished) && !run.Queue.IsRunning, "not converted");
        QueueJob Of(string f) => run.Queue.Jobs.Single(j => j.SourcePath == f);
        Assert.True(File.Exists(hdr));
        Assert.True(Of(hdr).LostSomething);
        Assert.Contains(L.T("something of it was lost in the conversion"), Of(hdr).Message);
        Assert.Equal(JobStatus.Warning, Of(pcm).Status);
        Assert.False(File.Exists(pcm), Of(pcm).Message);
    }
}
