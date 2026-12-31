using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Platform;
using KnA.Core.Queue;

namespace KnA.Core.Tests;

/// <summary>The figures of the web page's overview.</summary>
public sealed class ServerOverviewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-overview-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Write(string name, int bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private QueueJob Job(string name, JobStatus status, int minutesAgo, ProfileKind profile = ProfileKind.UniversalMkv) => new()
    {
        SourcePath = Write(name, 1000), OutputPath = Write(name + ".out", 250), Status = status,
        FinishedAt = DateTimeOffset.Now.AddMinutes(-minutesAgo), Settings = new JobSettings { Profile = profile },
    };

    [Fact]
    public void Latest_results_come_first_with_their_sizes()
    {
        var recent = ServerOverview.Recent([Job("a.mkv", JobStatus.Done, 9), Job("b.mkv", JobStatus.Error, 1), Job("c.mkv", JobStatus.Warning, 2), Job("d.mkv", JobStatus.Ready, 0)], 5);
        Assert.Equal(["c.mkv", "a.mkv"], recent.Select(r => r.Name));
        Assert.All(recent, r => Assert.True(r is { SourceBytes: 1000, OutputBytes: 250, Comparable: true, Downloadable: true }));
        Assert.Single(ServerOverview.Recent([Job("e.mkv", JobStatus.Done, 9), Job("f.mkv", JobStatus.Done, 1)], 1));
    }

    [Fact]
    public void A_saving_is_said_only_for_the_whole_film()
    {
        var trimmed = Job("a.mkv", JobStatus.Done, 1);
        trimmed.Edit = new JobEdit { TrimStart = 5 };
        var lost = Job("b.mkv", JobStatus.Warning, 2);
        lost.LostSomething = true;
        var moved = Job("c.mkv", JobStatus.Done, 3);
        File.Delete(moved.SourcePath);
        var gone = Job("d.mkv", JobStatus.Done, 4);
        File.Delete(gone.OutputPath!);
        var pictures = Job("e.mkv", JobStatus.Done, 5, ProfileKind.Images);
        var recent = ServerOverview.Recent([trimmed, lost, moved, gone, pictures], 9);
        Assert.All(recent, r => Assert.False(r.Comparable));
        Assert.Equal([true, true, true, false, true], recent.Select(r => r.Downloadable));
    }

    [Fact]
    public void Folders_of_one_disk_are_one_disk()
    {
        var sub = Directory.CreateDirectory(Path.Combine(_dir, "sub")).FullName;
        var disk = Assert.Single(ServerOverview.Disks([_dir, sub, _dir]));
        Assert.Equal([_dir, sub], disk.Folders);
        Assert.InRange(disk.Free, 0, disk.Total);
        Assert.Empty(ServerOverview.Disks([]));
    }

    [Fact]
    public void The_deepest_mount_holds_the_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        string[] mounts = ["/", "/media", "/media/films"];
        Assert.Equal("/media/films", ServerOverview.MountOf("/media/films", mounts));
        Assert.Equal("/media", ServerOverview.MountOf("/media/films-old/x", mounts));
        Assert.Equal("/", ServerOverview.MountOf("/mediathek", mounts));
    }

    [Theory]
    [InlineData(100, 4, true)]       // 4 GB of 100
    [InlineData(100, 20, false)]
    [InlineData(8000, 300, true)]    // under 5% of 8 TB
    [InlineData(16, 6, false)]       // a small disk with a good third free
    public void Almost_full(long totalGb, long freeGb, bool low) => Assert.Equal(low, new DiskRoom([], freeGb << 30, totalGb << 30).Low);

    [Fact]
    public void The_load_is_read_from_proc()
    {
        Assert.Equal((150ul, 1000ul), MachineLoad.ParseStat("cpu  100 0 40 800 50 0 10 0 70 0"));
        Assert.Equal((3L << 20, 8L << 20), MachineLoad.ParseMeminfo(["MemTotal:  8192 kB", "MemFree: 1 kB", "MemAvailable:   5120 kB"]));
        Assert.Null(MachineLoad.ParseMeminfo(["MemTotal: 8192 kB"]));
    }

    /// <summary>On whatever system the tests run: a missing figure is allowed, a wrong one is not.</summary>
    [Fact]
    public void This_machine_says_how_busy_it_is()
    {
        var s = new MachineLoad().Read();
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            Assert.InRange(Assert.NotNull(s.Processor), 0, 100);
            Assert.InRange(Assert.NotNull(s.MemoryUsed), 1, Assert.NotNull(s.MemoryTotal));
        }
    }

    [Fact]
    public void The_overview_is_translated()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "KnA.slnx"))) root = root.Parent;
        var text = File.ReadAllText(Path.Combine(root!.FullName, "src", "KnA.Server", "wwwroot", "home.js"));
        var keys = Regex.Matches(text, @"\bt\(""([^""]+)""").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.True(L.ItalianTable.ContainsKey(k), "Italian missing: " + k));
    }
}
