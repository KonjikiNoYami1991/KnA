using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using KnA.Core.Arr;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.App.Views;

/// <summary>Radarr, Sonarr and Lidarr on this computer: the API keys in the system's keychain.</summary>
public static class LocalArr
{
    private static readonly ISecretStore Secrets = SecretStores.ForThisSystem();
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(100) };

    public static (ArrService Service, ArrHost Host) Create(QueueService queue, Func<bool> off, bool start = true)
    {
        var env = new ArrEnvironment(Http, () => queue.Settings.Arr, i => SubsonicKeychain.Read(i.KeychainKey), Roots, _ => true, _ => true);
        // in client mode this computer converts nothing: the server's own page has the server's apps
        var service = new ArrService(queue, env with { Instances = () => off() ? [] : queue.Settings.Arr }, start);
        return (service, new ArrHost(queue, service, env, webhooks: false, (i, key) =>
        {
            if (Secrets.Unavailable is { } why) throw new ArrException(why);
            try { if (key is null) Secrets.Delete(i.KeychainKey); else Secrets.Write(i.KeychainKey, key); }
            catch (Exception ex) when (ex is InvalidOperationException or RemoteException or DllNotFoundException or EntryPointNotFoundException) { throw new ArrException(ex.Message); }
        }));
    }

    /// <summary>Where a share of the NAS may be: the drives, or the usual mount folders.</summary>
    private static IReadOnlyList<string> Roots()
    {
        if (OperatingSystem.IsWindows())
            return [.. DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Network or DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.RootDirectory.FullName)];
        string[] places = OperatingSystem.IsMacOS() ? ["/Volumes"] : ["/mnt", "/media", "/media/" + Environment.UserName, "/run/media/" + Environment.UserName, "/srv"];
        return [.. places.Where(Directory.Exists)];
    }
}

/// <summary>
/// Settings → Radarr, Sonarr, Lidarr (same features as the web page's arr.js): the apps, their rules, a dry run on the library.
/// A rule's conditions come from <see cref="ArrForm"/>, one description for both.
/// </summary>
public sealed class ArrPanel : StackPanel
{
    private readonly Window _owner;
    private readonly IArrHost _host;
    private readonly bool _onServer;
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly ContentControl _form = new() { IsVisible = false };
    private readonly Dictionary<string, StackPanel> _out = [];
    private ArrView _view = new([], new Dictionary<string, ArrKindForm>());

    public ArrPanel(Window owner, IArrHost host, bool onServer, string? serverAddress = null)
    {
        _owner = owner;
        _host = host;
        _onServer = onServer;
        _serverAddress = serverAddress;
        Spacing = 12;
        Children.Add(Ui.Muted(L.T("KnA converts by itself what Radarr, Sonarr and Lidarr import, by rules you decide, puts the result in place of the original and tells the app. Nothing is done until you turn a rule on. Files still being seeded are never touched. Changes here are saved at once.")));
        Children.Add(Ui.Muted(onServer ? "🌐 " + L.T("These are the apps of the KnA server you are connected to: it converts even when this computer is off.")
            : L.T("On this computer KnA looks every 10 minutes while it is open; what was imported meanwhile is taken up at the next start. A KnA server also reacts at once, through a webhook.")));
        Children.Add(_list);
        Children.Add(Ui.Row(8, Ui.Button(L.T("Add an app…"), () => EditApp(null))));
        Children.Add(_form);
        _ = Guard(async () => Show(await _host.LoadAsync()), s => { _list.Children.Clear(); _list.Children.Add(Ui.Note(s, error: true)); });
    }

    private readonly string? _serverAddress;

    private static async Task Guard(Func<Task> work, Action<string> failed)
    {
        try { await work(); }
        catch (Exception ex) when (ex is ArrException or JsonException || ISubsonicSource.Explain(ex) is not null) { failed(ex.Message); }
    }

    private ArrCard? Of(string id) => _view.Instances.FirstOrDefault(c => c.Instance.Id == id);

    private void Say(string id, params Control[] what)
    {
        if (!_out.TryGetValue(id, out var box)) return;
        box.Children.Clear();
        foreach (var c in what) box.Children.Add(c);
    }

    private Task Do(string id, Func<Task> work, string? meanwhile = null)
    {
        if (meanwhile is not null) Say(id, Ui.Muted(meanwhile));
        return Guard(work, s => Say(id, Ui.Note(s, error: true)));
    }

    private void Show(ArrView view)
    {
        _view = view;
        _list.Children.Clear();
        _out.Clear();
        if (view.Instances.Count == 0) _list.Children.Add(Ui.Muted(L.T("No app yet.")));
        foreach (var c in view.Instances) _list.Children.Add(Card(c));
    }

    private Task SaveRules(ArrInstance i, List<ArrRule> rules) => Do(i.Id, async () => Show(await _host.SaveAsync(i with { Rules = rules })));

    private static string RuleName(ArrRule r) => r.Name.Length > 0 ? r.Name : L.T("Untitled rule");

    private static JsonObject Json(ArrRule r) => JsonSerializer.SerializeToNode(r, SettingsStore.Json)!.AsObject();

    private static bool Same(ArrOption o, JsonNode? v) => o.Value.Equals(v?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a rule asks and does, in one line.</summary>
    private string Summary(ArrRule r, ArrKind kind)
    {
        var form = _view.Kinds[kind.ToString()];
        var json = Json(r);
        var asked = form.Fields.Select(f => json[f.Key] switch
        {
            JsonArray a => a.Count == 0 ? null : f.Label + ": " + string.Join(", ", a.Select(x => x?.ToString())),
            null => null,
            var v when v.ToString() is "0" or "Any" or "false" => null,
            var v => f.Label + ": " + (f.Options?.FirstOrDefault(o => Same(o, v))?.Label ?? v.ToString()),
        }).OfType<string>().ToList();
        var then = r.Action == ArrAction.Leave ? L.T("left as it is")
            : (form.Targets.FirstOrDefault(o => o.Value == (r.Target ?? ""))?.Label ?? "?") + (r.Files == ArrFiles.Replace ? "" : " · " + form.Files.First(o => o.Value == r.Files.ToString()).Label);
        return (asked.Count > 0 ? string.Join(" · ", asked) : L.T("everything")) + " → " + then;
    }

    private Control Card(ArrCard c)
    {
        var i = c.Instance;
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Ui.Row(8, new TextBlock { Text = c.Display, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            Ui.Muted(i.Kind.ToString()), Ui.Muted(i.Enabled ? "● " + L.T("on") : "○ " + L.T("off"))));
        box.Children.Add(Ui.Muted(!c.HasKey ? L.T("No API key.")
            : c.State?.LastMessage is { } m ? (c.State.LastFailed ? "✕ " : "") + m + (c.State.LastCheck is { } looked ? $" · {looked.LocalDateTime:g}" : "")
            : i.Rules.Any(r => r.Enabled) ? L.T("Not looked at yet.") : L.T("No rule is on: nothing is converted.")));
        box.Children.Add(Ui.Row(6,
            Ui.Button(L.T("Test"), () => TestAsync(i.Id)),
            Ui.Button(L.T("Check now"), () => Do(i.Id, async () => Show(await _host.CheckNowAsync(i.Id)), L.T("Connecting…"))),
            Ui.Button(L.T("Edit"), () => EditApp(i)),
            Ui.Button(L.T("Remove"), async () =>
            {
                if (await Ui.ConfirmAsync(_owner, L.T("Remove"), L.T("Remove {0} from KnA? Files already converted stay.", c.Display)))
                    await Do(i.Id, async () => Show(await _host.DeleteAsync(i.Id)));
            })));
        foreach (var p in c.Pending)
        {
            box.Children.Add(Ui.Muted(p.Title + ": " + p.Stage switch
            {
                ArrStage.Held => L.T("converted with a warning, the original is still there: {0}", p.Message ?? ""),
                ArrStage.Telling => L.T("in place, {0} is being told", c.Display),
                _ => L.T("being converted"),
            }));
            if (p.Stage == ArrStage.Held)
                box.Children.Add(Ui.Row(6, Ui.Button(L.T("Replace anyway"), () => Do(i.Id, async () => Show(await _host.DecideAsync(p.Id, true)))),
                    Ui.Button(L.T("Keep the original"), () => Do(i.Id, async () => Show(await _host.DecideAsync(p.Id, false))))));
        }
        box.Children.Add(Ui.H2(L.T("Rules")));
        box.Children.Add(Ui.Muted(L.T("The first one that is on and matches decides; when none does, nothing happens.")));
        for (var n = 0; n < i.Rules.Count; n++)
        {
            var (at, r) = (n, i.Rules[n]);
            Task Change(Action<List<ArrRule>> change) { var rules = i.Rules.ToList(); change(rules); return SaveRules(i, rules); }
            Task Move(int to) => to < 0 || to >= i.Rules.Count ? Task.CompletedTask : Change(l => { l.RemoveAt(at); l.Insert(to, r); });
            var line = new DockPanel();
            var actions = Ui.Row(4, Ui.Button("↑", () => Move(at - 1)), Ui.Button("↓", () => Move(at + 1)), Ui.Button(L.T("Edit"), () => EditRule(i, at)),
                Ui.Button(L.T("Remove"), () => Change(l => l.RemoveAt(at))));
            DockPanel.SetDock(actions, Dock.Right);
            line.Children.Add(actions);
            line.Children.Add(new StackPanel { Children = { Ui.Check(RuleName(r), r.Enabled, on => _ = Change(l => l[at] = r with { Enabled = on })), Ui.Muted(Summary(r, i.Kind)) } });
            box.Children.Add(line);
        }
        var buttons = new WrapPanel();
        foreach (var b in new List<Button?>
        {
            Ui.Button(L.T("Propose rules"), () => { Say(i.Id); return ProposeAsync(i.Id); }), Ui.Button(L.T("Add rule…"), () => EditRule(i, -1)),
            Ui.Button(L.T("Try on the library"), () => TryAsync(i.Id)), Ui.Button(L.T("Convert the library…"), () => AskApply(i.Id)),
            c.Hook is null ? null : Ui.Button(L.T("Webhook…"), () => ShowHook(c)),
            Ui.Button(L.T("Log"), () => Say(i.Id, new TextBlock { Text = c.State?.Log is { Count: > 0 } log ? string.Join("\n", log) : L.T("Nothing yet."), FontFamily = Ui.Mono, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap })),
        }.OfType<Button>()) { b.Margin = new Avalonia.Thickness(0, 0, 6, 6); buttons.Children.Add(b); }
        box.Children.Add(buttons);
        box.Children.Add(_out[i.Id] = new StackPanel { Spacing = 6 });
        return Ui.Card(box);
    }

    // ---------------------------------------------------------------- actions

    private Task TestAsync(string id) => Do(id, async () =>
    {
        var r = await _host.TestAsync(id);
        Show(await _host.LoadAsync());
        Say(id, Ui.Note($"✓ {Of(id)?.Instance.Kind} {r.Version} · " + (r.Looked == 0 ? L.T("its library has no files yet") : r.Seen == r.Looked ? L.T("KnA sees its files")
            : L.T("KnA does not see {0}: share its folder with KnA, or write it under Folders.", r.Missing ?? "")), error: r.Seen < r.Looked));
    }, L.T("Connecting…"));

    private Task ProposeAsync(string id) => Guard(async () =>
    {
        if (Of(id)?.Instance is not { } i) return;
        var reading = Ui.Muted(L.T("Reading the library…"));
        _out[id].Children.Add(reading);
        IReadOnlyList<ArrProposal> list;
        try { list = (await _host.ProposeAsync(id)).Where(p => i.Rules.All(r => r.Name != p.Rule.Name)).ToList(); }
        finally { _out[id].Children.Remove(reading); }
        if (list.Count == 0) { _out[id].Children.Add(Ui.Muted(L.T("The proposed rules are there already."))); return; }
        var chosen = list.ToHashSet();
        _out[id].Children.Add(Ui.H2(L.T("Proposed rules")));
        foreach (var p in list)
        {
            _out[id].Children.Add(Ui.Check(p.Rule.Name, true, on => { if (on) chosen.Add(p); else chosen.Remove(p); }));
            _out[id].Children.Add(Ui.Muted(p.About + " · " + Summary(p.Rule, i.Kind)));
        }
        Task Use(bool on) => SaveRules(i, [.. i.Rules, .. list.Where(chosen.Contains).Select(p => p.Rule with { Enabled = on })]);
        _out[id].Children.Add(Ui.Row(8, Ui.Button(L.T("Add and turn on"), () => Use(true), primary: true), Ui.Button(L.T("Add, turned off"), () => Use(false))));
    }, s => Say(id, Ui.Note(s, error: true)));

    private Task TryAsync(string id) => Do(id, async () =>
    {
        var r = await _host.TryAsync(id);
        var lines = new List<Control> { Ui.Muted(L.T("In the library: {0}. What each rule here would do if it were on (nothing is changed now):", r.Total)) };
        lines.AddRange(r.Rules.Select(g => Ui.Muted($"• {g.Rule}: {g.Count} ({SizeEstimate.Format(g.Size)})", 13)));
        lines.Add(new Expander
        {
            Header = L.T("Details"),
            Content = Ui.Muted(string.Join("\n", r.Items.Select(l => $"{(l.Convert ? "→" : "·")} {l.Title} ({SizeEstimate.Format(l.Size)}): {(l.Rule is { } n ? n + ": " : "")}{l.Why}"))),
        });
        Say(id, [.. lines]);
    }, L.T("Reading the library…"));

    private void AskApply(string id)
    {
        double max = 25;
        Say(id, Ui.Muted(L.T("Convert files already in the library, by the rules that are on, the largest first. At most:")),
            Ui.Row(8, Ui.Number(max, 1, 500, 5, v => max = v, "0"), Ui.Button(L.T("Start"), () => Do(id, async () =>
            {
                var n = await _host.ApplyAsync(id, (int)max);
                Show(await _host.LoadAsync());
                Say(id, Ui.Note(L.T("{0} queued", n)));
            }, L.T("Reading the library…")))));
    }

    /// <summary>The server's webhook (client mode).</summary>
    private void ShowHook(ArrCard c)
    {
        var id = c.Instance.Id;
        var hook = Ui.Text("", _ => { }, mono: true);
        hook.IsReadOnly = true;
        void Fill(string at) => hook.Text = at.TrimEnd('/') + c.Hook;
        var address = Ui.Text(_serverAddress, Fill, mono: true);
        Fill(_serverAddress ?? "");
        Say(id, Ui.Muted(L.T("With the webhook KnA reacts at once; without it, it looks every 10 minutes.")),
            Ui.Field(L.T("KnA's address, as {0} reaches it", c.Instance.Kind), address),
            Ui.Row(8, Ui.Button(L.T("Add it to {0}", c.Instance.Kind), () => Do(id, async () =>
            {
                await _host.ConnectAsync(id, address.Text ?? "");
                Say(id, Ui.Note("✓ " + L.T("{0} now calls KnA at every import.", c.Instance.Kind)));
            }))),
            Ui.Field(L.T("Or paste this in {0}: Settings → Connect → Webhook (method POST)", c.Instance.Kind), hook),
            Ui.Row(8, Ui.Button(L.T("Copy"), async () => { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(hook.Text ?? ""); })));
    }

    // ---------------------------------------------------------------- forms

    private void Open(Control form) { _form.Content = Ui.Card(form); _form.IsVisible = true; _form.BringIntoView(); }
    private void CloseForm() { _form.IsVisible = false; _form.Content = null; }

    private void EditApp(ArrInstance? known)
    {
        var i = known ?? new ArrInstance();
        var kind = i.Kind;
        var name = Ui.Text(i.Name, _ => { });
        var url = Ui.Text(i.Url, _ => { }, mono: true);
        void Hint() => url.PlaceholderText = "http://192.168.1.10:" + kind switch { ArrKind.Radarr => 7878, ArrKind.Sonarr => 8989, _ => 8686 };
        Hint();
        var kinds = Ui.Combo(Enum.GetValues<ArrKind>().Select(k => (k, k.ToString())), kind, k => { kind = k; Hint(); });
        kinds.IsEnabled = known is null;
        var key = Ui.Text("", _ => { }, known is null ? null : L.T("unchanged"));
        key.PasswordChar = '•';
        var paths = Ui.Text(string.Join("\n", i.Paths.Select(p => $"{p.Remote} = {p.Local}")), _ => { }, mono: true, multiline: true);
        var on = new CheckBox { Content = L.T("Follow this app"), IsChecked = i.Enabled };
        var said = Ui.Muted("", 13);
        Open(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Columns(Ui.Field("App", kinds), Ui.Field("Name", name)),
                Ui.Columns(Ui.Field("Address", url), Ui.Field("API key", key, _onServer ? L.T("In the app: Settings → General → Security. It stays on this server.") : L.T("In the app: Settings → General → Security. It is kept in the system's keychain."))),
                Ui.Field("Folders", paths, L.T("Usually empty: KnA finds by itself where the app's folders are. Otherwise one per line: folder in the app = the same folder in KnA.")),
                on, said,
                Ui.Row(8, Ui.Button(L.T("Cancel"), CloseForm), Ui.Button(L.T("Save and test"), () => Guard(async () =>
                {
                    var typed = (paths.Text ?? "").Split('\n').Select(l => l.Split('=', 2, StringSplitOptions.TrimEntries)).Where(l => l is [{ Length: > 0 }, { Length: > 0 }]).Select(l => new ArrPath(l[0], l[1])).ToList();
                    Show(await _host.SaveAsync(i with { Kind = kind, Name = (name.Text ?? "").Trim(), Url = (url.Text ?? "").Trim(), ApiKey = key.Text, Enabled = on.IsChecked == true, Paths = typed }));
                    CloseForm();
                    await TestAsync(i.Id);
                    if (known is null) await ProposeAsync(i.Id);
                }, s => said.Text = "✕ " + s), primary: true)),
            },
        });
    }

    private void EditRule(ArrInstance i, int at)
    {
        var form = _view.Kinds[i.Kind.ToString()];
        var r = at >= 0 ? i.Rules[at] : new ArrRule { Target = form.Targets.FirstOrDefault()?.Value };
        var json = Json(r);
        var body = new StackPanel { Spacing = 10 };
        var name = Ui.Text(r.Name, _ => { });
        body.Children.Add(Ui.Field("Name", name));
        body.Children.Add(Ui.H2(L.T("When all of these hold")));
        var fields = new List<Control>();
        foreach (var f in form.Fields)
        {
            Control input;
            if (f.Type == "choice")
                input = Ui.Combo(f.Options!.Select(o => (o.Value, o.Label)), (f.Options!.FirstOrDefault(o => Same(o, json[f.Key])) ?? f.Options![0]).Value,
                    v => json[f.Key] = v is "True" or "False" ? v == "True" : int.TryParse(v, out var number) ? number : v);
            else if (f.Type == "number")
            {
                var score = f.Key == "minFormatScore";   // zero is a score: empty is "any"
                var box = Ui.Text(json[f.Key]?.ToString() is { } v && (score || v != "0") ? v : "", t =>
                    json[f.Key] = double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? score ? (int)d : d : score ? null : 0, L.T("Any"));
                input = box;
            }
            else
                input = Ui.Text(string.Join(", ", json[f.Key]!.AsArray().Select(x => x!.ToString())), t =>
                    json[f.Key] = new JsonArray([.. t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)x)]), f.Hint ?? L.T("Any"));
            fields.Add(Ui.Field(f.Label, input));
        }
        for (var n = 0; n < fields.Count; n += 2) body.Children.Add(Ui.Columns(fields[n], n + 1 < fields.Count ? fields[n + 1] : new Panel()));
        body.Children.Add(Ui.H2(L.T("Then")));
        var (action, target, files) = (r.Action, r.Target ?? "", r.Files);
        var folder = Ui.Text(r.OutputFolder, _ => { }, mono: true);
        var first = new CheckBox { Content = L.T("Before the jobs already waiting"), IsChecked = r.First };
        var on = new CheckBox { Content = L.T("Rule on"), IsChecked = r.Enabled };
        var elsewhere = Ui.Field("Output folder", folder);
        var how = new StackPanel { Spacing = 10 };
        void Fit() { how.IsVisible = action == ArrAction.Convert; elsewhere.IsVisible = files == ArrFiles.Elsewhere; }
        how.Children.Add(Ui.Columns(Ui.Field("With", Ui.Combo(form.Targets.Select(o => (o.Value, o.Label)), target, v => target = v)),
            Ui.Field("The converted file", Ui.Combo(form.Files.Select(o => (Enum.Parse<ArrFiles>(o.Value), o.Label)), files, v => { files = v; Fit(); }))));
        how.Children.Add(elsewhere);
        how.Children.Add(first);
        body.Children.Add(Ui.Field("What to do", Ui.Combo([(ArrAction.Convert, L.T("Convert")), (ArrAction.Leave, L.T("Leave it as it is"))], action, v => { action = v; Fit(); })));
        body.Children.Add(how);
        Fit();
        body.Children.Add(on);
        var said = Ui.Muted("", 13);
        body.Children.Add(said);
        body.Children.Add(Ui.Row(8, Ui.Button(L.T("Cancel"), CloseForm), Ui.Button(L.T("Save"), () => Guard(async () =>
        {
            var rule = json.Deserialize<ArrRule>(SettingsStore.Json)! with
            {
                Name = (name.Text ?? "").Trim(), Action = action, Target = target.Length > 0 ? target : null, Files = files,
                OutputFolder = string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim(), First = first.IsChecked == true, Enabled = on.IsChecked == true,
            };
            var rules = i.Rules.ToList();
            if (at >= 0) rules[at] = rule; else rules.Add(rule);
            Show(await _host.SaveAsync(i with { Rules = rules }));
            CloseForm();
        }, s => said.Text = "✕ " + s), primary: true)));
        Open(body);
    }
}
