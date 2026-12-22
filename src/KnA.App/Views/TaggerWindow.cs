using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Remote;

namespace KnA.App.Views;

/// <summary>
/// Fix the tags (Autotagger, point 7; same features as the web dialog): an album folder looked up on MusicBrainz, the
/// releases that fit with their score, the chosen one side by side with the files' tags, editable, then written. What
/// the files had before is kept, so a write can be undone from the list below.
/// </summary>
public sealed class TaggerWindow : Window
{
    private static readonly MusicBrainzClient Mb = new(new HttpClient { Timeout = TimeSpan.FromSeconds(20) });
    private static readonly CoverArtClient Covers = new(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
    private readonly CheckBox _cover = new() { IsChecked = true, Content = L.T("Add the cover from MusicBrainz where there is none (cover.jpg and in the files)") };
    private readonly TagUndoStore _undo;
    private readonly TextBox _folder = Ui.Text("", _ => { }, L.T("An album folder"), mono: true);
    private readonly TextBlock _status = Ui.Muted(""), _note = Ui.Muted("");
    private readonly StackPanel _candidates = new() { Spacing = 6 }, _rows = new() { Spacing = 4 }, _undoList = new() { Spacing = 6 };
    private readonly StackPanel _review = new() { Spacing = 10, IsVisible = false };
    private readonly TextBox _album = Ui.Text("", _ => { }), _albumArtist = Ui.Text("", _ => { }), _date = Ui.Text("", _ => { }, "1959-08-17");
    private readonly Button _write;
    private readonly Expander _undoBox;
    private IReadOnlyList<TagCandidate> _found = [];
    private TagCandidate? _chosen;
    private readonly Dictionary<string, TextBox> _titles = [];

    private const string UserKeyName = "acoustid-user";
    private static readonly HttpClient AcoustIdHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly QueueService _queue;
    private readonly ISecretStore _secrets = SecretStores.ForThisSystem();
    private readonly TextBlock _aidStatus = Ui.Muted(""), _aidCode = Ui.Muted("");
    private readonly TextBox _aidKey = Ui.Text("", _ => { }, L.T("AcoustID application key (optional)"), mono: true);
    private Button? _link, _unlink;
    private TextBlock? _aidHint;

    public TaggerWindow(QueueService queue, string? folder = null)
    {
        _queue = queue;
        _undo = new TagUndoStore(queue.Store.DataDirectory);
        Title = L.T("Fix the tags");
        Width = 860; Height = 700; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _folder.IsReadOnly = true;
        _folder.Text = folder ?? "";
        _write = Ui.Button(L.T("Write the tags"), WriteAsync, primary: true);
        _write.IsEnabled = false;
        var pick = Ui.Button(L.T("Change…"), PickAsync);
        var lookup = Ui.Button(L.T("Look up"), LookupAsync);
        var folderRow = new DockPanel();
        var buttons = Ui.Row(6, pick, lookup);
        buttons.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(buttons, Dock.Right);
        folderRow.Children.Add(buttons);
        folderRow.Children.Add(_folder);
        _review.Children.Add(Ui.Columns(Ui.Field("Album", _album), Ui.Field("Album artist", _albumArtist), Ui.Field("Date", _date)));
        _review.Children.Add(_cover);
        _review.Children.Add(_rows);
        _undoBox = new Expander { Header = L.T("Undo a previous write"), Content = _undoList, HorizontalAlignment = HorizontalAlignment.Stretch };
        _aidHint = Ui.Muted(L.T("Free application key: register KnA at acoustid.org/new-application (any name and version) and paste the key here. It stays on this machine."));
        _link = Ui.Button(L.T("Link my AcoustID account"), LinkAsync);
        _unlink = Ui.Button(L.T("Unlink"), () => { SetUserKey(null); ShowAcoustId(); });
        var aid = new Expander
        {
            Header = L.T("Acoustic fingerprints (AcoustID)"), HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Ui.Muted(L.T("When the tags say nothing useful, KnA can recognise the music by its sound with AcoustID (free for non-commercial use). From 2027 AcoustID asks each person to link their own free account once.")),
                    _aidStatus, _aidHint,
                    Ui.Row(8, _aidKey, Ui.Button(L.T("Save"), () =>
                    {
                        _queue.Settings.AcoustIdClientKey = string.IsNullOrWhiteSpace(_aidKey.Text) ? null : _aidKey.Text.Trim();
                        _queue.SaveSettings();
                        _aidKey.Text = "";
                        ShowAcoustId();
                    })),
                    Ui.Row(8, _link, _unlink), _aidCode,
                },
            },
        };
        _aidKey.Width = 320;

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Muted(L.T("KnA looks the album up on MusicBrainz by its tags and the tracks' lengths, then shows the releases that fit, the best first. Pick one, change what you like, then write: what the files had before is kept, so it can be undone.")),
                folderRow, _status, _candidates, _review, aid, _undoBox,
            },
        };
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(_write, Dock.Right);
        footer.Children.Add(_write);
        footer.Children.Add(_note);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = body });
        Content = root;
        RenderUndo();
        ShowAcoustId();
        Opened += async (_, _) => { if (_folder.Text is { Length: > 0 }) await LookupAsync(); };
    }

    private async Task PickAsync()
    {
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Fix the tags") });
        if (r.FirstOrDefault()?.TryGetLocalPath() is not { } p) return;
        _folder.Text = p;
        await LookupAsync();
    }

    private async Task LookupAsync()
    {
        var folder = _folder.Text ?? "";
        if (!Directory.Exists(folder)) return;
        _candidates.Children.Clear();
        _review.IsVisible = false;
        _write.IsEnabled = false;
        _status.Text = L.T("Looking up on MusicBrainz (one request a second)…");
        var problems = new List<string>();
        var tracks = await AutoTagger.ReadAsync(await Task.Run(() => AutoTagger.FilesOf(folder)), problems, Foobar());
        if (tracks.Count == 0) { _status.Text = "✕ " + L.T("No music files found") + (problems.Count > 0 ? " · " + string.Join("; ", problems) : ""); return; }
        try { _found = await AutoTagger.LookupAsync(Mb, tracks, fingerprints: Fingerprints(), problems: problems); }
        catch (MusicBrainzException ex) { _status.Text = "✕ " + ex.Message; return; }
        var (album, artist) = AutoTagger.Query(tracks);
        _status.Text = L.T("{0} files · searched for {1}", tracks.Count, string.Join(" · ", new[] { album, artist }.OfType<string>()))
            + (problems.Count > 0 ? " · ⚠ " + string.Join("; ", problems) : "");
        if (_found.Count == 0) { _candidates.Children.Add(Ui.Muted(L.T("MusicBrainz has nothing that fits."))); return; }
        foreach (var c in _found)
        {
            var r = c.Release;
            var radio = new RadioButton
            {
                GroupName = "tagger",
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = $"{r.Title} — {r.Artist}   {Math.Round(c.Score * 100)}%{(c.Certain ? " ✓" : "")}", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        Ui.Muted(string.Join(" · ", new[] { r.Date, r.Country, r.Formats, L.T("{0} tracks", r.Tracks.Count()), r.Label, r.CatalogNumber, r.Disambiguation, r.HasFront ? "🖼 " + L.T("cover") : null }.Where(x => !string.IsNullOrEmpty(x)))),
                        Ui.Muted(c.Notes.Count > 0 ? "⚠ " + string.Join(" · ", c.Notes) : ""),
                    },
                },
            };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) Choose(c); };
            _candidates.Children.Add(radio);
        }
        ((RadioButton)_candidates.Children[0]).IsChecked = true;
    }

    // ------------------------------------------------------------------ AcoustID

    private string? UserKey()
    {
        if (_secrets.Unavailable is not null) return null;
        try { return _secrets.Read(UserKeyName); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { return null; }
    }

    private void SetUserKey(string? key)
    {
        if (_secrets.Unavailable is not null) return;
        try { if (key is null) _secrets.Delete(UserKeyName); else _secrets.Write(UserKeyName, key); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { _aidCode.Text = "⚠ " + ex.Message; }
    }

    private string? Fpcalc() => KnA.Core.Tools.FfmpegLocator.LocateFpcalc(_queue.Store.DataDirectory);

    private FingerprintSource? Fingerprints() =>
        AcoustIdClient.ClientKey(_queue.Settings.AcoustIdClientKey) is { } client && (Fpcalc() is not null || _queue.Tools is not null)
            ? new(new AcoustIdClient(AcoustIdHttp, client, UserKey()), Fpcalc(), _queue.Tools?.Ffmpeg) : null;

    private void ShowAcoustId()
    {
        var app = AcoustIdClient.ClientKey(_queue.Settings.AcoustIdClientKey) is not null;
        var linked = UserKey() is { Length: > 0 };
        _aidStatus.Text = string.Join(" · ",
            app ? L.T("Application key: set") : L.T("Application key: missing"),
            linked ? L.T("Your account: linked") : L.T("Your account: not linked"),
            Fpcalc() is not null ? "fpcalc ✓" : _queue.Tools is not null ? L.T("Fingerprints with FFmpeg (when it has Chromaprint)") : L.T("No fingerprinter found"));
        if (_aidHint is not null) _aidHint.IsVisible = !app;
        if (_link is not null) _link.IsVisible = app && !linked;
        if (_unlink is not null) _unlink.IsVisible = linked;
    }

    private async Task LinkAsync()
    {
        if (AcoustIdClient.ClientKey(_queue.Settings.AcoustIdClientKey) is not { } client) return;
        var aid = new AcoustIdClient(AcoustIdHttp, client);
        try
        {
            var link = await aid.RequestLinkAsync("KnA " + Environment.MachineName);
            _aidCode.Text = L.T("Open the link and approve the code:") + $" {link.Url} · {link.Code}";
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.Url) { UseShellExecute = true }); } catch (Exception) { }
            var until = link.Expires ?? DateTimeOffset.Now.AddMinutes(15);
            while (DateTimeOffset.Now < until && IsVisible)
            {
                await Task.Delay(4000);
                var state = await aid.LinkStatusAsync(link.UserKey);
                if (state == "pending") continue;
                if (state == "approved") SetUserKey(link.UserKey);
                _aidCode.Text = state == "approved" ? "✓ " + L.T("AcoustID account linked.") : "✕ " + L.T("The link was not approved ({0}).", state);
                break;
            }
        }
        catch (AcoustIdException ex) { _aidCode.Text = "✕ " + ex.Message; }
        ShowAcoustId();
    }

    private void Choose(TagCandidate c)
    {
        _chosen = c;
        _album.Text = c.Release.Title;
        _albumArtist.Text = c.Release.Artist;
        _date.Text = c.Release.Date ?? "";
        _cover.IsVisible = c.Release.HasFront;
        _rows.Children.Clear();
        _titles.Clear();
        _rows.Children.Add(Ui.Columns(Ui.Label("File"), Ui.Label("Now"), Ui.Label("Becomes")));
        foreach (var p in c.Pairs)
        {
            var now = (p.Local.Title ?? "") + (p.Local.Seconds > 0 ? $"  {TimeSpan.FromSeconds(p.Local.Seconds):m\\:ss}" : "");
            Control becomes;
            if (p.Track is { } t)
            {
                var box = Ui.Text(t.Title, _ => { });
                _titles[p.Local.Path] = box;
                var diff = p.LengthDifference is { } d ? $" ±{d:0.0} s" : "";
                becomes = new StackPanel { Spacing = 2, Children = { box, Ui.Muted((t.Disc > 1 ? t.Disc + "-" : "") + t.Number + diff + (p.LengthDifference > 5 ? " ⚠" : "")) } };
            }
            else becomes = Ui.Muted(L.T("no track for this file"));
            _rows.Children.Add(Ui.Columns(Ui.Muted(Path.GetFileName(p.Local.Path)), Ui.Muted(now), becomes));
        }
        _review.IsVisible = true;
        _write.IsEnabled = true;
        _note.Text = c.Certain ? L.T("A sure match.") : L.T("Not sure: check the tracks before writing.");
    }

    /// <summary>The user's foobar2000 for the formats only it reads, or for all when asked in Settings → foobar2000.</summary>
    private FoobarTags Foobar() => new(_queue.Settings.Foobar2000Path, _queue.Settings.Foobar2000Tags);

    private async Task WriteAsync()
    {
        if (_chosen is not { } c) return;
        _write.IsEnabled = false;
        try
        {
            var plan = AutoTagger.Plan(c);
            AutoTagger.Edit(plan, new TagEdits(_album.Text, _albumArtist.Text, _date.Text, _titles.ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? "")));
            byte[]? cover = null;
            string? coverProblem = null;
            if (_cover.IsChecked == true && c.Release.HasFront)
                try { cover = await Covers.FrontAsync(c.Release.Id); }
                catch (MusicBrainzException ex) { coverProblem = ex.Message; }
            var foobar = Foobar();
            var problems = await AutoTagger.WriteAsync(plan, _undo, $"{c.Release.Artist} - {_album.Text}", default, cover, foobar);
            var written = plan.Count - problems.Count;
            if (coverProblem is not null) problems.Add(coverProblem);
            if (foobar.Note is { } note) problems.Add(note);
            _note.Text = L.T("Tags written to {0} files", written) + (problems.Count > 0 ? " · ⚠ " + string.Join("; ", problems) : "");
            RenderUndo();
        }
        finally { _write.IsEnabled = true; }
    }

    private void RenderUndo()
    {
        _undoList.Children.Clear();
        var list = _undo.List();
        _undoBox.IsVisible = list.Count > 0;
        foreach (var e in list)
            _undoList.Children.Add(Ui.Row(8,
                new TextBlock { Text = e.Label, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                Ui.Muted(L.T("{0} files", e.Files.Count) + " · " + e.When.LocalDateTime.ToString("g")),
                Ui.Button(L.T("Undo"), async () =>
                {
                    var problems = await _undo.UndoAsync(e.Id, Foobar());
                    _note.Text = problems.Count > 0 ? "⚠ " + string.Join("; ", problems) : L.T("Tags put back");
                    RenderUndo();
                })));
    }
}
