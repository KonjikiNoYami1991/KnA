using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Remote;

namespace KnA.App.Views;

/// <summary>The password or API key of a Subsonic library, from the system's keychain (null when none is saved).</summary>
public static class SubsonicKeychain
{
    private static readonly ISecretStore Secrets = SecretStores.ForThisSystem();
    private static readonly HttpClient Browse = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient Downloads = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static string? Secret(SubsonicAccount a)
    {
        if (Secrets.Unavailable is not null) return null;
        try { return Secrets.Read(a.KeychainKey); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { return null; }
    }

    /// <summary>A password of the keychain (null when none is saved or there is no keychain).</summary>
    public static string? Read(string key)
    {
        if (Secrets.Unavailable is not null) return null;
        try { return Secrets.Read(key); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { return null; }
    }

    /// <summary>The library's music folder for writing back: over SFTP / SMB with the keychain's password, or the local one.</summary>
    public static ISubsonicFolder? Folder(SubsonicAccount a) =>
        SubsonicFolders.Of(a.WriteFolder, a.Remote, a.Remote is { } r ? Read(r.KeychainKey) : null);

    /// <summary>A client of the library; <paramref name="download"/>: for long downloads (no timeout).</summary>
    public static SubsonicClient? Client(SubsonicAccount a, bool download = false) =>
        Secret(a) is { Length: > 0 } s ? new SubsonicClient(download ? Downloads : Browse, a.Url, a.Auth, a.User, s) : null;
}

/// <summary>
/// A Subsonic library (same features as the web dialog): artists → albums → songs, playlists, starred items, search.
/// What is ticked is converted with the music window's settings: the originals are downloaded (never a transcode) when
/// the job runs, one job per album or playlist (a playlist gets an .m3u8).
/// </summary>
public sealed class SubsonicBrowserWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly MusicSettings _settings;
    private readonly List<SubsonicAccount> _accounts;
    private SubsonicAccount _account;
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBlock _title = Ui.H2(""), _picked = Ui.Muted("");
    private readonly Button _back, _convert;
    private readonly ComboBox _delivery;
    private SubsonicDelivery _deliveryValue = SubsonicDelivery.Download;
    private readonly TextBox _query;
    private readonly List<(string View, string? Id, string Title)> _stack = [];
    private readonly Dictionary<string, (string Kind, string Id)> _chosen = [];

    /// <summary>True when something was queued.</summary>
    public bool Queued { get; private set; }

    public SubsonicBrowserWindow(MainViewModel vm, MusicSettings settings)
    {
        _vm = vm;
        _settings = settings;
        _accounts = vm.Queue.Settings.Subsonic.ToList();
        _account = _accounts.First();
        Title = L.T("Subsonic library");
        Width = 760; Height = 640; MinWidth = 520; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _delivery = Ui.Combo(new[]
        {
            (SubsonicDelivery.Download, L.T("Results: into the output folder")), (SubsonicDelivery.WriteBack, L.T("Results: next to the originals in the library")),
            (SubsonicDelivery.Both, L.T("Results: both")),
        }, SubsonicDelivery.Download, d => _deliveryValue = d);
        var library = Ui.Combo(_accounts.Select(a => (a, a.Display)), _account, a =>
        {
            _account = a; _chosen.Clear(); Count(); ShowDelivery();
            _ = Tab(_stack.FirstOrDefault().View ?? "artists");
        });
        _query = Ui.Text("", _ => { }, L.T("Artist, album or song"));
        _query.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) _ = Search(); };
        _back = Ui.Button(L.T("Back"), async () =>
        {
            _stack.RemoveAt(_stack.Count - 1);
            var (v, id, t) = _stack[^1];
            await Show(v, id, t, push: false);
        });
        _convert = Ui.Button(L.T("Convert selected"), ConvertAsync, primary: true);
        var tabs = Ui.Row(6,
            Ui.Button(L.T("Artists"), () => Tab("artists")), Ui.Button(L.T("Playlists"), () => Tab("playlists")),
            Ui.Button(L.T("Starred"), () => Tab("starred")), _query, Ui.Button(L.T("Search"), Search));
        _query.Width = 200;

        var top = new StackPanel { Spacing = 10, Children = { Ui.Field("Library", library), tabs, Ui.Row(8, _back, _title) } };
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var right = Ui.Row(8, _delivery, Ui.Muted(L.T("Converted as set in the music panel.")), _convert);
        ShowDelivery();
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        footer.Children.Add(_picked);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _list, Margin = new Thickness(0, 10, 0, 0) });
        Content = root;
        Count();
        Opened += async (_, _) => await Tab("artists");
    }

    /// <summary>Written back only for a library whose folder is set.</summary>
    private void ShowDelivery()
    {
        _delivery.IsVisible = _account.CanWriteBack;
        if (!_delivery.IsVisible) { _deliveryValue = SubsonicDelivery.Download; _delivery.SelectedIndex = 0; }
    }

    private Task Tab(string view)
    {
        _stack.Clear();
        return Show(view, null, "");
    }

    private Task Search()
    {
        var q = (_query.Text ?? "").Trim();
        _stack.Clear();
        _stack.Add(("search", null, ""));
        return Show("search", q, q.Length > 0 ? $"“{q}”" : "", push: false);
    }

    private void Count()
    {
        _picked.Text = _chosen.Count > 0 ? L.T("{0} selected", _chosen.Count) : L.T("Tick albums, playlists or songs to convert.");
        _convert.IsEnabled = _chosen.Count > 0;
    }

    private async Task Show(string view, string? id, string title, bool push = true)
    {
        if (push) _stack.Add((view, id, title));
        _back.IsVisible = _stack.Count > 1;
        _title.Text = title;
        _list.Children.Clear();
        _list.Children.Add(Ui.Muted(L.T("Loading…")));
        if (SubsonicKeychain.Client(_account) is not { } c)
        {
            Say("✕ " + L.T("No password is saved for this library: edit it and enter it again."));
            return;
        }
        try
        {
            var rows = new List<Control>();
            switch (view)
            {
                case "artists": rows.AddRange((await c.ArtistsAsync()).Select(ArtistRow)); break;
                case "artist": rows.AddRange((await c.ArtistAsync(id!)).Albums.Select(AlbumRow)); break;
                case "album": rows.AddRange((await c.AlbumAsync(id!)).Songs.Select(SongRow)); break;
                case "playlists": rows.AddRange((await c.PlaylistsAsync()).Select(PlaylistRow)); break;
                case "playlist": rows.AddRange((await c.PlaylistAsync(id!)).Songs.Select(SongRow)); break;
                default:
                    var f = view == "starred" ? await c.StarredAsync() : await c.SearchAsync(id ?? "");
                    Section(rows, L.T("Artists"), f.Artists.Select(ArtistRow));
                    Section(rows, L.T("Albums"), f.Albums.Select(AlbumRow));
                    Section(rows, L.T("Songs"), f.Songs.Select(SongRow));
                    break;
            }
            _list.Children.Clear();
            if (rows.Count == 0) _list.Children.Add(Ui.Muted(L.T("Nothing here.")));
            _list.Children.AddRange(rows);
        }
        catch (SubsonicException ex) { Say("✕ " + ex.Message); }
    }

    private void Say(string text)
    {
        _list.Children.Clear();
        _list.Children.Add(Ui.Muted(text, 13));
    }

    private static void Section(List<Control> rows, string title, IEnumerable<Control> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        rows.Add(new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        rows.AddRange(list);
    }

    /// <summary>A row: a tick box (not for artists), the name (a link when it opens), what it is.</summary>
    private Control Row(string kind, string id, string name, string detail, string? opens)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1) };
        if (kind != "artist")
        {
            var key = kind + ":" + id;
            var box = new CheckBox { IsChecked = _chosen.ContainsKey(key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked == true) _chosen[key] = (kind, id); else _chosen.Remove(key);
                Count();
            };
            DockPanel.SetDock(box, Dock.Left);
            row.Children.Add(box);
        }
        var info = Ui.Muted(detail);
        info.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(info, Dock.Right);
        row.Children.Add(info);
        if (opens is not null)
        {
            var link = new Button { Content = name, Classes = { "link" }, Padding = new Thickness(2), Background = Avalonia.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
            link.Click += async (_, _) => await Show(opens, id, name);
            row.Children.Add(link);
        }
        else row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        return row;
    }

    private Control ArtistRow(SubsonicArtist a) => Row("artist", a.Id, a.Name, a.AlbumCount > 0 ? L.T("{0} albums", a.AlbumCount) : "", "artist");
    private Control AlbumRow(SubsonicAlbum a) => Row("album", a.Id, a.Name,
        string.Join(" · ", new[] { a.Artist, a.Year?.ToString(), a.SongCount > 0 ? L.T("{0} tracks", a.SongCount) : null }.Where(x => !string.IsNullOrEmpty(x))), "album");
    private Control PlaylistRow(SubsonicPlaylist p) => Row("playlist", p.Id, p.Name,
        string.Join(" · ", new[] { p.Owner, L.T("{0} tracks", p.SongCount) }.Where(x => !string.IsNullOrEmpty(x))), "playlist");
    private Control SongRow(SubsonicSong s) => Row("song", s.Id, (s.Track is { } n ? n.ToString("00") + " " : "") + s.Title,
        string.Join(" · ", new[] { s.Artist, s.Summary, s.DurationSeconds > 0 ? TimeSpan.FromSeconds(s.DurationSeconds).ToString(@"m\:ss") : null }.Where(x => !string.IsNullOrEmpty(x))), null);

    private async Task ConvertAsync()
    {
        if (SubsonicKeychain.Client(_account) is not { } c) return;
        _convert.IsEnabled = false;
        try
        {
            if (SubsonicImport.DeliveryProblem(_account, _deliveryValue) is { } why) { _picked.Text = "✕ " + why; return; }
            var staging = SubsonicImport.StagingRoot(_vm.Queue.Store.DataDirectory);
            var jobs = new List<MusicJob>();
            foreach (var g in _chosen.Values.GroupBy(x => x.Kind))
                jobs.AddRange(await SubsonicImport.JobsAsync(c, staging, _account, g.Key, g.Select(x => x.Id).ToList(), _settings, default, _deliveryValue));
            var added = _vm.Queue.AddSubsonic(jobs);
            Queued = added.Count > 0;
            if (Queued) { Close(); return; }
            _picked.Text = L.T("No music files found");
        }
        catch (SubsonicException ex) { _picked.Text = "✕ " + ex.Message; }
        finally { Count(); }
    }
}
