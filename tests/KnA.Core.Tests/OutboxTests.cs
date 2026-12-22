using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

/// <summary>The server's outbox: results of the desktop apps in client mode, kept for a set time / up to a quota.</summary>
public sealed class OutboxTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-outbox-").FullName;
    private static readonly Guid Alice = Guid.NewGuid(), Bob = Guid.NewGuid();
    private readonly List<string> _log = [];

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Uploads => Path.Combine(_dir, "uploads");
    private string Data => Path.Combine(_dir, "data");

    private QueueService NewQueue(bool restore = false) => new(new SettingsStore(Data), restoreQueue: restore);

    private Outbox NewOutbox(QueueService q) => new(q, Uploads, _ => true, _log.Add, sweepByItself: false);

    private static string Write(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    /// <summary>An uploaded source, encoded and waiting for its desktop app.</summary>
    private QueueJob Finished(QueueService q, string name, Guid owner, DateTimeOffset at, int bytes = 1000, bool forClient = true, string? folder = null)
    {
        var src = Write(Path.Combine(folder ?? Uploads, name + ".mkv"), 10);
        var j = q.AddPaths([src], new JobSettings(), null, null, owner, forClient).Single();
        j.OutputPath = Write(Path.Combine(folder ?? Uploads, name + " [out].mp4"), bytes);
        j.Status = JobStatus.Done;
        j.FinishedAt = at;
        return j;
    }

    [Fact]
    public void A_collected_album_takes_its_uploaded_folder_and_result_with_it()
    {
        using var q = NewQueue();
        var batch = Path.Combine(Uploads, "kna-music-abc");
        var album = Path.Combine(batch, "Album");
        var tracks = new[] { Write(Path.Combine(album, "01.flac"), 10), Write(Path.Combine(album, "CD2", "01.flac"), 10) };
        Write(Path.Combine(Uploads, "other.mkv"), 10);   // someone else's upload stays
        var j = Assert.Single(q.AddMusic(tracks, new KnA.Core.Music.MusicSettings(), Alice, forClient: true));
        j.OutputPath = Path.Combine(batch, "Album [FLAC]");
        Write(Path.Combine(j.OutputPath, "01.flac"), 5);
        j.Status = JobStatus.Done;
        using var box = NewOutbox(q);

        box.Forget(j);

        Assert.False(Directory.Exists(batch));
        Assert.True(Directory.Exists(Uploads));
        Assert.True(File.Exists(Path.Combine(Uploads, "other.mkv")));
        Assert.Empty(q.Jobs);
    }

    [Fact]
    public void A_subsonic_album_converted_for_a_desktop_app_is_deleted_once_home()
    {
        using var q = NewQueue();
        var batch = Path.Combine(Uploads, "kna-music-abc");
        KnA.Core.Music.MusicJob Music(string? client) => new()
        {
            Root = Path.Combine(Data, "subsonic", Guid.NewGuid().ToString("N"), "Album"),
            Subsonic = new KnA.Core.Music.MusicSubsonicSource("acc", "Home") { ClientFolder = client },
            Tracks = [new() { Source = "x.flac", Relative = "x.flac" }],
        };
        var added = q.AddSubsonic([Music(batch), Music(null)], Alice);
        Assert.Equal([true, false], added.Select(j => j.ForClient));   // the web page's own stays out of the outbox
        var output = Path.Combine(batch, "Album");
        Write(Path.Combine(output, "01.flac"), 500);
        added[0].OutputPath = output;
        added[0].Status = JobStatus.Done;
        added[0].FinishedAt = DateTimeOffset.Now;
        using var box = NewOutbox(q);
        var item = Assert.Single(box.View(_ => true, _ => null).Items);
        Assert.True(item.Uploaded);
        Assert.Equal(500, item.Bytes);

        box.Forget(added[0]);

        Assert.False(Directory.Exists(batch));
        Assert.True(Directory.Exists(Uploads));
        Assert.Equal([added[1].Id], q.Jobs.Select(j => j.Id));
    }

    [Fact]
    public void Ids_finish_times_and_the_client_flag_survive_a_restart_of_the_server()
    {
        Guid id;
        var at = DateTimeOffset.Now.AddDays(-2);
        using (var q = NewQueue())
        {
            id = Finished(q, "film", Alice, at).Id;
            q.SaveQueue();
        }
        using var again = NewQueue(restore: true);
        var j = Assert.Single(again.Jobs);
        Assert.Equal(id, j.Id);                    // the desktop app finds its result again
        Assert.True(j.ForClient);
        Assert.Equal(at.ToUnixTimeSeconds(), j.FinishedAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void Results_waiting_too_long_are_deleted_and_remembered_for_the_desktop_app()
    {
        using var q = NewQueue();
        q.Settings.OutboxDays = 7;
        var now = DateTimeOffset.Now;
        var old = Finished(q, "old", Alice, now.AddDays(-8));
        var fresh = Finished(q, "fresh", Alice, now.AddDays(-1));
        var mine = Finished(q, "server's own", Alice, now.AddDays(-30), forClient: false);   // queued in the web page: not an outbox result
        using var box = NewOutbox(q);

        Assert.Equal(now.AddDays(6).Date, box.Deadline(fresh)!.Value.Date);
        var removed = box.Sweep(now);

        Assert.Equal([old.Id], removed);
        Assert.False(File.Exists(old.OutputPath) || File.Exists(old.SourcePath));
        Assert.True(File.Exists(fresh.OutputPath));
        Assert.Contains(q.Jobs, j => j.Id == mine.Id);
        var view = box.View(j => j.Owner == Alice, _ => "alice");
        Assert.Equal([fresh.Id], view.Items.Select(i => i.Id));
        var expired = Assert.Single(view.Expired);
        Assert.Equal(old.Id, expired.Id);
        Assert.Equal((OutboxExpired.TooOld, 7), (expired.Reason, expired.Limit));
        Assert.Contains("7", expired.Text());
        // Told to the desktop app once: then forgotten; Bob never sees Alice's.
        Assert.Empty(box.View(j => j.Owner == Bob, _ => null).Expired);
        box.Acknowledge([old.Id], e => e.Owner == Bob);
        Assert.Single(box.View(j => j.Owner == Alice, _ => null).Expired);
        box.Acknowledge([old.Id], e => e.Owner == Alice);
        Assert.Empty(box.View(j => j.Owner == Alice, _ => null).Expired);
    }

    [Fact]
    public void Over_the_quota_the_oldest_results_of_that_account_go_first_and_the_newest_stays()
    {
        using var q = NewQueue();
        q.Settings.OutboxDays = 0;            // no time limit: only the quota
        q.Settings.OutboxQuotaGb = 1;
        var now = DateTimeOffset.Now;
        const int big = 600 << 20;            // 600 MB each
        var a1 = Finished(q, "a1", Alice, now.AddHours(-3), big);
        var a2 = Finished(q, "a2", Alice, now.AddHours(-2), big);
        var a3 = Finished(q, "a3", Alice, now.AddHours(-1), big);
        var b1 = Finished(q, "b1", Bob, now.AddHours(-5), big);
        using var box = NewOutbox(q);

        var removed = box.Sweep(now);

        Assert.Equal([a1.Id, a2.Id], removed);              // 1.8 GB → 0.6 GB; Bob's 0.6 GB is under his own quota
        Assert.Contains(q.Jobs, j => j.Id == a3.Id);
        Assert.Contains(q.Jobs, j => j.Id == b1.Id);
        Assert.Null(box.Deadline(a3));                      // no time limit

        // A single result bigger than the quota stays: deleting it would only waste the encode.
        q.Settings.OutboxQuotaGb = 0;
        var huge = Finished(q, "huge", Bob, now, big);
        q.Settings.OutboxQuotaGb = 1;
        Assert.Equal([b1.Id], box.Sweep(now));
        Assert.Contains(q.Jobs, j => j.Id == huge.Id);
    }

    [Fact]
    public void A_result_in_a_shared_folder_is_never_deleted_only_the_job_is_forgotten()
    {
        using var q = NewQueue();
        q.Settings.OutboxDays = 3;
        var share = Path.Combine(_dir, "nas");
        var j = Finished(q, "home video", Alice, DateTimeOffset.Now.AddDays(-10), folder: share);
        using var box = NewOutbox(q);

        var item = Assert.Single(box.View(_ => true, _ => null).Items);
        Assert.False(item.Uploaded);
        Assert.Equal(0, item.Bytes);                          // takes no outbox space
        Assert.Equal([j.Id], box.Sweep());
        Assert.True(File.Exists(j.OutputPath));
        Assert.True(File.Exists(j.SourcePath));
    }

    [Fact]
    public void Collected_deletes_what_the_server_kept_for_the_client()
    {
        using var q = NewQueue();
        var j = Finished(q, "trip", Alice, DateTimeOffset.Now);
        var sub = Write(Path.Combine(Uploads, "trip.srt"), 5);
        j.Edit = j.Edit with { ExternalFiles = [sub] };
        using var box = NewOutbox(q);

        box.Forget(j);

        Assert.Empty(q.Jobs);
        Assert.False(File.Exists(j.OutputPath) || File.Exists(j.SourcePath) || File.Exists(sub));
    }

    [Fact]
    public void Unfinished_jobs_are_not_in_the_outbox()
    {
        using var q = NewQueue();
        q.Settings.OutboxDays = 1;
        var j = Finished(q, "running", Alice, DateTimeOffset.Now.AddDays(-5));
        j.Status = JobStatus.Error;
        using var box = NewOutbox(q);
        Assert.Empty(box.View(_ => true, _ => null).Items);
        Assert.Empty(box.Sweep());
        Assert.Null(box.Deadline(j));
    }

    [Fact]
    public void The_policy_is_said_in_one_sentence()
    {
        var v = new OutboxView(14, 200, 3L << 30, [], []);
        var text = v.Describe();
        Assert.Contains("14", text);
        Assert.Contains("200", text);
        Assert.Contains("3 GB", text);
    }

    [Fact]
    public async Task Sweeps_started_together_delete_and_report_a_result_once()
    {
        using var q = NewQueue();
        q.Settings.OutboxDays = 1;
        for (int i = 0; i < 5; i++) Finished(q, "old" + i, Alice, DateTimeOffset.Now.AddDays(-3));
        using var box = NewOutbox(q);
        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => box.Sweep())));
        Assert.Equal(5, all.Sum(r => r.Count));
        Assert.Equal(5, box.View(_ => true, _ => null).Expired.Count);
    }

    [Fact]
    public void Two_encodes_of_one_upload_each_lose_only_their_own_result()
    {
        using var q = NewQueue();
        var first = Finished(q, "same", Alice, DateTimeOffset.Now);
        var second = q.AddPaths([first.SourcePath], new JobSettings(), null, null, Alice, forClient: true).Single();
        second.OutputPath = Write(Path.Combine(Uploads, "same [av1].mkv"), 10);
        second.Status = JobStatus.Done;
        using var box = NewOutbox(q);

        box.Forget(first);
        Assert.False(File.Exists(first.OutputPath));
        Assert.True(File.Exists(first.SourcePath));          // the second encode still needs it
        Assert.True(File.Exists(second.OutputPath));
        box.Forget(second);
        Assert.False(File.Exists(second.OutputPath) || File.Exists(first.SourcePath));
    }
}
