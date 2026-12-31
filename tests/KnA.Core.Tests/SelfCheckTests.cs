using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>What KnA notices by itself: said once, with what to do, gone with its cause.</summary>
public sealed class SelfCheckTests : IDisposable
{
    private const string Card = @"Sample Radeon Card|1.0|PCI\VEN_1002&DEV_0001";
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-self-").FullName;
    private readonly QueueService _queue;
    private List<string> _gpus = [Card];
    private List<DriveState> _drives = [];
    private List<KnaProgram> _programs = [];
    private bool _busy, _full;

    public SelfCheckTests()
    {
        // Two files are enough to be "found": the programs that are started are the test's own.
        foreach (var n in new[] { "ffmpeg", "ffprobe" }) File.WriteAllText(Path.Combine(_dir, FfmpegLocator.ExeName(n)), "");
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        store.Save(new AppSettings { FfmpegPath = _dir });
        _queue = new QueueService(store, restoreQueue: false);
        Works(true);
    }

    public void Dispose() { _queue.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>Whether AMD's card encodes.</summary>
    private void Works(bool yes) => _queue.Settings.Capabilities = new FfmpegCapabilities("ffmpeg", [new EncoderCapability(VideoCodec.H264, EncoderBackend.Amf, "h264_amf", true, yes, false, yes ? null : "no answer")], true, DateTimeOffset.Now);

    private SelfCheck New() => new(_queue, () => _busy)
    {
        Programs = _ => _programs, Gpus = () => _gpus, Drives = _ => Task.FromResult<IReadOnlyList<DriveState>>(_drives), Container = () => false, Detect = () => Task.CompletedTask,
        Rooms = f => [new DiskRoom([.. f], _full ? 1L << 30 : 500L << 30, 1000L << 30)],
    };

    private string Script(string name, string body)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task A_healthy_computer_is_told_nothing()
    {
        _drives = [new("Sample SSD", true, DriveHealth.Healthy)];
        using var c = New();
        Assert.Null(c.Status.Checked);
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(c.Status.Checked);
        Assert.Empty(c.Status.Notices);
        Assert.Empty(c.Status.Unread);
        Assert.Empty(Directory.GetFiles(_queue.Store.DataDirectory, ".write-test*"));
    }

    [Fact]
    public async Task What_the_system_does_not_tell_is_said_not_judged()
    {
        using var c = New();
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(c.Status.Notices);
        Assert.Single(c.Status.Unread);
    }

    [Fact]
    public async Task A_missing_program_and_one_that_does_not_start()
    {
        if (OperatingSystem.IsWindows()) return;
        var tool = Script("tool", "echo 1.0");
        _programs = [new("good", tool, "--version", true), new("lost", null, "--version", true), new("optional", null, "--version", false),
            new("broken", Script("broken", "exit 3"), "--version", true), new("other card", null, "--version", true, GpuMaker.Nvidia)];
        using var c = New();
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Programs:start:broken", "Programs:missing:lost"], c.Status.Notices.Select(n => n.Key));
        Assert.All(c.Status.Notices, n => Assert.Contains("antivirus", n.Advice));
        // Not in every package, but it was here: its disappearing is noticed, also after a restart.
        _programs = [new("good", null, "--version", false)];
        using var again = New();
        await again.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Programs:missing:good", Assert.Single(again.Status.Notices).Key);
    }

    [Fact]
    public async Task While_a_conversion_runs_no_program_starts_and_nothing_is_forgotten()
    {
        if (OperatingSystem.IsWindows()) return;
        var ran = Path.Combine(_dir, "ran");
        _programs = [new("broken", Script("broken", $"echo x >> '{ran}'; exit 3"), "--version", true)];
        _drives = [new("Sample Disk", false, DriveHealth.Failing)];
        using var c = New();
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, c.Status.Notices.Count);
        File.Delete(ran);
        _busy = _full = true;
        _drives = [];
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.False(File.Exists(ran));
        Assert.Equal([SelfArea.Programs, SelfArea.Drives, SelfArea.Room], c.Status.Notices.Select(n => n.Area));
    }

    [Fact]
    public async Task A_hidden_notice_stays_hidden_until_its_cause_goes_and_comes_back()
    {
        _full = true;
        using (var c = New())
        {
            await c.RunAsync(TestContext.Current.CancellationToken);
            c.Hide(Assert.Single(c.Status.Notices).Key);
            Assert.Empty(c.Status.Notices);
            Assert.Equal(1, c.Status.Hidden);
        }
        using var after = New();   // KnA started again
        var told = 0;
        after.Noticed += n => told += n.Count;
        await after.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(after.Status.Notices);
        Assert.Equal(0, told);
        _full = false;
        await after.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, after.Status.Hidden);
        _full = true;
        await after.RunAsync(TestContext.Current.CancellationToken);
        await after.RunAsync(TestContext.Current.CancellationToken);
        Assert.Single(after.Status.Notices);
        Assert.Equal(1, told);   // not at every look
        after.Hide(after.Status.Notices[0].Key);
        after.ShowHidden();
        Assert.Single(after.Status.Notices);
    }

    [Fact]
    public async Task A_new_driver_is_told_and_a_card_it_broke_is_a_problem()
    {
        using var c = New();
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(c.Status.Notices);
        _gpus = [Card.Replace("|1.0|", "|2.0|")];
        await c.RunAsync(TestContext.Current.CancellationToken);
        var news = Assert.Single(c.Status.Notices);
        Assert.Equal(CheckState.Ok, news.State);
        Assert.Contains("1.0 → 2.0", news.Detail);
        Works(false);
        await c.RunAsync(TestContext.Current.CancellationToken);
        var broken = Assert.Single(c.Status.Notices);   // one notice: the driver is in it
        Assert.Equal(CheckState.Warning, broken.State);
        Assert.Contains("1.0 → 2.0", broken.Detail);
        Assert.Contains("no answer", broken.Detail);
        _gpus = [];
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Card:gone:Sample Radeon Card", Assert.Single(c.Status.Notices).Key);
    }

    [Fact]
    public async Task A_second_card_that_never_encoded_is_no_problem()
    {
        _gpus = [Card, @"Intel(R) HD Graphics|9.0|PCI\VEN_8086&DEV_0001"];
        using var c = New();
        await c.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(c.Status.Notices);
        Works(false);
        _gpus.RemoveAt(0);
        using var alone = New();
        await alone.RunAsync(TestContext.Current.CancellationToken);
        Assert.Contains(alone.Status.Notices, n => n.Key == "Card:Intel:silent");
    }

    [Fact]
    public void Cards_and_drivers_are_read_from_the_systems_list()
    {
        var cards = MachineFingerprint.Cards([Card, @"Virtual Display|1|ROOT\X", "0x10de:0x2c05:nvidia:570.86", "NVRM version: NVIDIA UNIX  570.86", "/usr/lib/x/iHD_drv_video.so|1|2", "0x1a03:0x2000:ast:"]);
        Assert.Equal(new Dictionary<string, string> { ["Sample Radeon Card"] = "1.0", ["NVIDIA"] = "nvidia 570.86" }, cards);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_says_why()
    {
        Assert.Null(SelfCheck.WriteError(Path.Combine(_dir, "new")));
        File.WriteAllText(Path.Combine(_dir, "file"), "");
        Assert.NotNull(SelfCheck.WriteError(Path.Combine(_dir, "file")));
    }

    [Fact]
    public void Everything_it_says_is_translated()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "KnA.slnx"))) root = root.Parent;
        var text = File.ReadAllText(Path.Combine(root!.FullName, "src", "KnA.Core", "Queue", "SelfCheck.cs"));
        var keys = Regex.Matches(text, @"\bL\.T\(""([^""]+)""").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.True(L.ItalianTable.ContainsKey(k), "Italian missing: " + k));
    }
}
