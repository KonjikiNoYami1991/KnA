using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.Views;
using KnA.Core.Arr;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>Settings → Radarr, Sonarr, Lidarr on the desktop.</summary>
public class ArrPanelTests
{
    /// <summary>A host that keeps the apps in memory: the forms and what they save are what is tested here.</summary>
    private sealed class MemoryHost(ArrHost forms) : IArrHost
    {
        public List<ArrInstance> Instances = [];
        public async Task<ArrView> LoadAsync(CancellationToken ct) =>
            new([.. Instances.Select(i => new ArrCard(i, i.Display, true, new(DateTimeOffset.Now, "ok", false, ["log line"]), null, [new("p", "Night (1968)", ArrStage.Held, "a warning")]))], (await forms.LoadAsync(ct)).Kinds);
        public Task<ArrView> SaveAsync(ArrInstance i, CancellationToken ct)
        {
            var at = Instances.FindIndex(x => x.Id == i.Id);
            if (at < 0) Instances.Add(i); else Instances[at] = i;
            return LoadAsync(ct);
        }
        public Task<ArrView> DeleteAsync(string id, CancellationToken ct) { Instances.RemoveAll(i => i.Id == id); return LoadAsync(ct); }
        public Task<ArrCheck> TestAsync(string id, CancellationToken ct) => throw new ArrException("no answer");
        public Task<ArrView> CheckNowAsync(string id, CancellationToken ct) => LoadAsync(ct);
        public Task<IReadOnlyList<ArrProposal>> ProposeAsync(string id, CancellationToken ct) => Task.FromResult<IReadOnlyList<ArrProposal>>([new(new ArrRule { Name = "Proposed", Target = "quick:archive" }, "why")]);
        public Task<ArrTry> TryAsync(string id, CancellationToken ct) => Task.FromResult(new ArrTry(3, [], [new("Big", 2, 5_000_000_000)]));
        public Task<int> ApplyAsync(string id, int max, CancellationToken ct) => Task.FromResult(max);
        public Task ConnectAsync(string id, string address, CancellationToken ct) => Task.CompletedTask;
        public Task<ArrView> DecideAsync(string pendingId, bool replace, CancellationToken ct) => LoadAsync(ct);
    }

    private static async Task Pump(Func<bool> until, int timeoutMs = 10000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        do { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); } while (!until() && sw.ElapsedMilliseconds < timeoutMs);
        Dispatcher.UIThread.RunJobs();
        Assert.True(until());
    }

    private static Button? Find(Window w, string label) => w.GetVisualDescendants().OfType<Button>().LastOrDefault(b => b.Content as string == label && b.IsEffectivelyVisible);
    private static void Press(Window w, string label) => Find(w, label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static bool Shows(Window w, string text) => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text) == true);

    private static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task Rules_are_written_changed_and_proposed()
    {
        var queue = new QueueService(new SettingsStore(Directory.CreateTempSubdirectory("kna-arr-ui-").FullName), restoreQueue: false);
        var (service, local) = LocalArr.Create(queue, () => true, start: false);
        using var _ = service;
        var host = new MemoryHost(local);
        host.Instances.Add(new ArrInstance { Kind = ArrKind.Radarr, Name = "Films", Url = "http://nas:7878" });
        var w = new Window { Width = 900, Height = 1500 };
        w.Content = new ScrollViewer { Content = new ArrPanel(w, host, onServer: false) };
        w.Show();
        await Pump(() => Find(w, L.T("Add rule…")) is not null);
        Assert.True(Shows(w, "a warning"));

        Press(w, L.T("Add rule…"));
        await Pump(() => Shows(w, L.T("When all of these hold")));
        TextBox Box(string label) => w.GetVisualDescendants().OfType<TextBlock>().First(t => string.Equals(t.Text, label, StringComparison.OrdinalIgnoreCase)).GetVisualAncestors().OfType<StackPanel>().First().GetVisualDescendants().OfType<TextBox>().First();
        w.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible).Text = "Big";
        Box(L.T("Video codec")).Text = "h264, mpeg2";
        Box(L.T("Size from (GB)")).Text = "3,5";
        Dispatcher.UIThread.RunJobs();   // TextChanged is posted
        Shot(w, "arr-rule.png");
        Press(w, L.T("Save"));
        await Pump(() => host.Instances[0].Rules.Count == 1);
        var rule = host.Instances[0].Rules[0];
        Assert.Equal(("Big", 3.5, ArrFiles.Replace), (rule.Name, rule.MinGb, rule.Files));
        Assert.Equal(["h264", "mpeg2"], rule.VideoCodecs);
        Assert.NotNull(rule.Target);

        await Pump(() => Find(w, L.T("Propose rules")) is not null);
        Press(w, L.T("Propose rules"));
        await Pump(() => Find(w, L.T("Add, turned off")) is not null);
        Shot(w, "arr-panel.png");
        Press(w, L.T("Add, turned off"));
        await Pump(() => host.Instances[0].Rules.Count == 2);
        Assert.Equal(("Proposed", false), (host.Instances[0].Rules[1].Name, host.Instances[0].Rules[1].Enabled));
        Press(w, L.T("Test"));
        await Pump(() => Shows(w, "no answer"));
        w.Close();
    }

    /// <summary>Against a real server (KNA_TEST_SERVER=url|user|password) and a Radarr it reaches (KNA_TEST_ARR=url|key): what a desktop in client mode does.</summary>
    [Fact]
    public async Task A_servers_apps_are_managed_from_here()
    {
        if (Environment.GetEnvironmentVariable("KNA_TEST_SERVER")?.Split('|') is not [var url, var user, var password]
            || Environment.GetEnvironmentVariable("KNA_TEST_ARR")?.Split('|') is not [var arr, var key]) return;
        using var client = new KnaClient(url, user, password);
        var host = client.Arr;
        var i = new ArrInstance { Kind = ArrKind.Radarr, Name = "From the desktop", Url = arr, ApiKey = key };
        var card = (await host.SaveAsync(i)).Instances.Single(c => c.Instance.Id == i.Id);
        Assert.True(card.HasKey);
        Assert.Null(card.Instance.ApiKey);
        Assert.NotNull(card.Hook);
        Assert.True((await host.TestAsync(i.Id)).Looked > 0);
        var proposed = await host.ProposeAsync(i.Id);
        Assert.NotEmpty(proposed);
        Assert.Single((await host.SaveAsync(i with { ApiKey = null, Rules = [proposed[0].Rule] })).Instances.Single(c => c.Instance.Id == i.Id).Instance.Rules);
        Assert.True((await host.TryAsync(i.Id)).Total > 0);
        await host.ConnectAsync(i.Id, url);
        await host.CheckNowAsync(i.Id);
        Assert.DoesNotContain((await host.DeleteAsync(i.Id)).Instances, c => c.Instance.Id == i.Id);
    }
}
