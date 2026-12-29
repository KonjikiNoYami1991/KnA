using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KnA.Core.Files;
using KnA.Core.Localization;

namespace KnA.App.Views;

/// <summary>
/// KnA's file manager (this computer's disks, or a KnA server's folders in client mode), in the spirit of Windows
/// Explorer / Dolphin / Explorer++: places, address bar with history, details or icons with video thumbnails, sorting,
/// multiple selection, keyboard and context menu, rename, new folder, copy / cut / paste and drag & drop (in the
/// background, with progress), trash, search in the subfolders, properties with the media's streams, add to the queue.
/// Mirrors wwwroot/explorer.js.
/// </summary>
public sealed class FileExplorerWindow : Window
{
    private const string Trash = "trash:";
    private static readonly DataFormat<string> PathsFormat = DataFormat.CreateStringApplicationFormat("kna-paths");

    /// <summary>One line of the list.</summary>
    public sealed class Entry(FileItem item, string? trashId = null)
    {
        public FileItem Item { get; } = item;
        public string? TrashId { get; } = trashId;
        public string Glyph => Item.Kind switch { "dir" or "root" => "📁", "disc" => "💿", "video" => "🎞", "audio" => "🎵", "subtitle" => "💬", "font" => "🔤", "image" => "🖼", "archive" => "🗜", _ => "📄" };
    }

    private readonly IFileSystem _fs;
    private readonly Func<IReadOnlyList<string>, Task>? _addToQueue;
    private string? _path;
    private readonly Stack<string?> _back = new(), _fwd = new();
    private List<Entry> _entries = [];
    private List<Entry>? _results;
    private (string Key, int Dir) _sort = ("name", 1);
    private bool _hidden, _icons, _writable;
    private (List<string> Paths, bool Move)? _clip;
    private long? _free, _total;
    private IReadOnlyList<string> _roots = [];
    private readonly Dictionary<Guid, FileOpInfo> _ops = [];
    private static readonly List<string> Favorites = [], Recent = [];

    private readonly TextBox _address = new() { FontFamily = Ui.Mono, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { PlaceholderText = L.T("Filter · Enter = search in subfolders"), Width = 240 };
    private readonly ListBox _places = new() { Width = 210 };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Grid _header = new() { Margin = new Thickness(8, 0, 22, 4) };
    private readonly StackPanel _pane = new() { Spacing = 8, Margin = new Thickness(12) };
    private readonly ScrollViewer _paneScroll;
    private readonly TextBlock _status = new() { Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _opsPanel = new() { Spacing = 4, Margin = new Thickness(12, 0) };
    private readonly Button _backBtn, _fwdBtn, _upBtn, _newFolder, _queueBtn;
    private CancellationTokenSource? _paneCts;
    private (PointerPressedEventArgs Press, Point At)? _dragStart;

    public FileExplorerWindow(IFileSystem fs, Func<IReadOnlyList<string>, Task>? addToQueue = null, string? start = null)
    {
        _fs = fs;
        _addToQueue = addToQueue;
        Title = L.T("Files") + " — " + fs.Name + " — KnA";
        Width = 1280; Height = 820; MinWidth = 760; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Button Tool(string glyph, string tip, Func<Task> act)
        {
            var b = new Button { Content = glyph, Classes = { "ghost" }, MinWidth = 34, FontSize = 15 };
            ToolTip.SetTip(b, tip);
            b.Click += async (_, _) => await Safe(act);
            return b;
        }
        _backBtn = Tool("←", L.T("Back") + " (Alt+←)", GoBackAsync);
        _fwdBtn = Tool("→", L.T("Forward") + " (Alt+→)", GoForwardAsync);
        _upBtn = Tool("↑", L.T("Up") + " (Alt+↑)", GoUpAsync);
        var refresh = Tool("⟳", L.T("Refresh") + " (F5)", RefreshAsync);
        var view = Tool("▦", L.T("Details / icons"), () => { _icons = !_icons; RenderList(); return Task.CompletedTask; });
        var paneBtn = Tool("ⓘ", L.T("Properties pane"), () => { _paneScroll!.IsVisible = !_paneScroll.IsVisible; return RenderPaneAsync(); });
        var hidden = new CheckBox { Content = L.T("Hidden"), VerticalAlignment = VerticalAlignment.Center };
        hidden.IsCheckedChanged += async (_, _) => { _hidden = hidden.IsChecked == true; await Safe(RefreshAsync); };
        _address.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Safe(() => GoAsync(_address.Text?.Trim())); } };
        _search.TextChanged += (_, _) => { if (string.IsNullOrEmpty(_search.Text)) _results = null; RenderList(); };
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_search.Text)) { e.Handled = true; await Safe(SearchAsync); }
            if (e.Key == Key.Escape) { e.Handled = true; _search.Text = ""; _results = null; RenderList(); }
        };
        var tools = new DockPanel { Margin = new Thickness(10, 8), LastChildFill = true };
        var left = Ui.Row(2, _backBtn, _fwdBtn, _upBtn, refresh);
        var right = Ui.Row(6, _search, view, paneBtn, hidden);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        left.Margin = new Thickness(0, 0, 8, 0);
        right.Margin = new Thickness(8, 0, 0, 0);
        tools.Children.Add(left);
        tools.Children.Add(right);
        tools.Children.Add(_address);

        _newFolder = Ui.Button(L.T("New folder"), () => Safe(NewFolderAsync));
        _queueBtn = Ui.Button(L.T("Add to queue"), () => Safe(QueueAsync), primary: true);
        _queueBtn.IsVisible = addToQueue is not null;
        var foot = new DockPanel { Margin = new Thickness(12, 8) };
        var buttons = Ui.Row(8, _newFolder, _queueBtn);
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(_status);

        // Compact rows, like a file manager's details view.
        _list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(TemplatedControl.PaddingProperty, new Thickness(8, 1)), new Avalonia.Styling.Setter(Layoutable.MinHeightProperty, 0d) },
        });
        _list.ItemTemplate = new FuncDataTemplate<Entry>((e, _) => e is null ? new TextBlock() : _icons ? Tile(e) : Row(e));
        _list.SelectionChanged += async (_, _) => { RenderStatus(); await RenderPaneAsync(); };
        _list.DoubleTapped += async (_, _) => { if (_list.SelectedItem is Entry e) await Safe(() => OpenAsync(e)); };
        _list.ContextRequested += (_, e) => ContextMenuFor(e);
        _list.AddHandler(PointerPressedEvent, (_, e) => _dragStart = (e, e.GetPosition(_list)), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, async (_, e) => await DragOutAsync(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(_list, true);
        DragDrop.SetAllowDrop(_places, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DropTarget(e) is null ? DragDropEffects.None
            : e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? DragDropEffects.Copy : DragDropEffects.Move));
        AddHandler(DragDrop.DropEvent, async (_, e) => await Safe(() => DropAsync(e)));
        _places.SelectionChanged += async (_, _) =>
        {
            if (_places.SelectedItem is ListBoxItem { Tag: string p } && p != _path) await Safe(() => p == Trash ? OpenTrashAsync() : GoAsync(p.Length == 0 ? null : p));
        };

        var center = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        center.Children.Add(_header);
        center.Children.Add(_list);
        _paneScroll = new ScrollViewer { Width = 300, Content = _pane };
        var body = new DockPanel();
        var placesBorder = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 0, 1, 0), Opacity = 1, Child = _places };
        DockPanel.SetDock(placesBorder, Dock.Left);
        DockPanel.SetDock(_paneScroll, Dock.Right);
        body.Children.Add(placesBorder);
        body.Children.Add(_paneScroll);
        body.Children.Add(center);

        var root = new DockPanel();
        DockPanel.SetDock(tools, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        DockPanel.SetDock(_opsPanel, Dock.Bottom);
        root.Children.Add(tools);
        root.Children.Add(foot);
        root.Children.Add(_opsPanel);
        root.Children.Add(body);
        Content = root;

        KeyDown += async (_, e) => await Safe(() => KeysAsync(e));
        fs.OperationChanged += o => Dispatcher.UIThread.Post(() => OperationChanged(o));
        Opened += async (_, _) => await Safe(() => GoAsync(start ?? Recent.FirstOrDefault(), remember: false));
    }

    private async Task Safe(Func<Task> act)
    {
        try { await act(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or KnA.Core.Remote.RemoteException)
        {
            _status.Text = "✕ " + ex.Message;
        }
    }

    // ------------------------------------------------------------------ navigation

    private async Task GoAsync(string? path, bool remember = true)
    {
        var v = await _fs.BrowseAsync(string.IsNullOrWhiteSpace(path) ? null : path, _hidden);
        if (remember && _path != v.Path) { _back.Push(_path); _fwd.Clear(); }
        _path = v.Path;
        _roots = v.Roots;
        _writable = v.Writable;
        _free = v.FreeBytes; _total = v.TotalBytes;
        _entries = v.Items.Select(i => new Entry(i)).ToList();
        _results = null;
        _search.Text = "";
        if (v.Path is { } p) { Recent.Remove(p); Recent.Insert(0, p); if (Recent.Count > 8) Recent.RemoveAt(8); }
        _address.Text = v.Path ?? "";
        Render();
    }

    private async Task OpenTrashAsync(bool remember = true)
    {
        var items = await _fs.TrashItemsAsync();
        if (remember && _path != Trash) { _back.Push(_path); _fwd.Clear(); }
        _path = Trash;
        _writable = false;
        _results = null;
        _entries = items.Select(t => new Entry(new FileItem(t.Name, t.Original, t.IsDirectory, t.Size, t.IsDirectory ? "dir" : FileOperations.KindOf(t.Name, false), t.Deleted.UtcDateTime), t.Id)).ToList();
        _address.Text = L.T("Trash");
        Render();
    }

    private Task RefreshAsync() => _path == Trash ? OpenTrashAsync(false) : GoAsync(_path, false);
    private Task GoBackAsync() { if (_back.Count == 0) return Task.CompletedTask; _fwd.Push(_path); var p = _back.Pop(); return p == Trash ? OpenTrashAsync(false) : GoAsync(p, false); }
    private Task GoForwardAsync() { if (_fwd.Count == 0) return Task.CompletedTask; _back.Push(_path); var p = _fwd.Pop(); return p == Trash ? OpenTrashAsync(false) : GoAsync(p, false); }

    private Task GoUpAsync()
    {
        if (_path is null) return Task.CompletedTask;
        if (_path == Trash || _roots.Contains(_path)) return GoAsync(null);
        var parent = Path.GetDirectoryName(_path.TrimEnd('/', '\\'));
        return GoAsync(parent);
    }

    private async Task OpenAsync(Entry e)
    {
        if (e.TrashId is not null) return;
        if (e.Item.IsDirectory) await GoAsync(e.Item.Path);
        else if (e.Item.Kind is "video" or "disc" && _addToQueue is not null) await _addToQueue([e.Item.Path]);
    }

    // ------------------------------------------------------------------ rendering

    private void Render()
    {
        _backBtn.IsEnabled = _back.Count > 0;
        _fwdBtn.IsEnabled = _fwd.Count > 0;
        _upBtn.IsEnabled = _path is not null;
        _newFolder.IsEnabled = _writable && _path != Trash;
        RenderPlaces();
        RenderList();
    }

    private void RenderPlaces()
    {
        ListBoxItem Place(string label, string path, string glyph) => new() { Content = glyph + "  " + label, Tag = path, FontSize = 13 };
        ListBoxItem Group(string label) => new() { Content = label.ToUpperInvariant(), IsEnabled = false, FontSize = 11, Opacity = .7, Margin = new Thickness(0, 8, 0, 0) };
        var items = new List<ListBoxItem> { Group(_fs.Name) };
        items.AddRange(_roots.Select(r => Place(Path.GetFileName(r.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : r, r, "📁")));
        if (Favorites.Count > 0) { items.Add(Group(L.T("Favorites"))); items.AddRange(Favorites.Select(p => Place(Path.GetFileName(p.TrimEnd('/', '\\')), p, "⭐"))); }
        var recent = Recent.Where(p => !Favorites.Contains(p)).Take(5).ToList();
        if (recent.Count > 0) { items.Add(Group(L.T("Recent"))); items.AddRange(recent.Select(p => Place(Path.GetFileName(p.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : p, p, "🕘"))); }
        if (_fs.HasOwnTrash) { items.Add(Group("")); items.Add(Place(L.T("Trash"), Trash, "🗑")); }
        foreach (var i in items) ToolTip.SetTip(i, i.Tag as string);
        _places.ItemsSource = items;
        _places.SelectedItem = items.FirstOrDefault(i => (i.Tag as string) == _path);
    }

    private IEnumerable<Entry> Shown()
    {
        IEnumerable<Entry> list = _results ?? _entries;
        if (_results is null && _search.Text is { Length: > 0 } f) list = list.Where(e => e.Item.Name.Contains(f, StringComparison.OrdinalIgnoreCase));
        Func<Entry, IComparable> key = _sort.Key switch
        {
            "size" => e => e.Item.IsDirectory ? -1L : e.Item.Size,
            "modified" => e => e.Item.Modified ?? DateTime.MinValue,
            "type" => e => Kind(e.Item.Kind),
            _ => e => e.Item.Name.ToLowerInvariant(),
        };
        var dirs = list.OrderByDescending(e => e.Item.IsDirectory);
        return _sort.Dir > 0 ? dirs.ThenBy(key) : dirs.ThenByDescending(key);
    }

    private static string Kind(string k) => k switch
    {
        "dir" or "root" => L.T("Folder"), "disc" => L.T("Disc"), "video" => L.T("Video"), "audio" => L.T("Audio"), "subtitle" => L.T("Subtitles"),
        "font" => L.T("Font"), "image" => L.T("Image"), "text" => L.T("Text"), "archive" => L.T("Archive"), _ => L.T("File"),
    };

    private static string Size(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }

    private void RenderList()
    {
        _header.Children.Clear();
        _header.ColumnDefinitions = new ColumnDefinitions("*,100,110,150");
        _header.IsVisible = !_icons;
        int col = 0;
        foreach (var (k, label) in new[] { ("name", L.T("Name")), ("size", L.T("Size")), ("type", L.T("Type")), ("modified", _path == Trash ? L.T("Deleted") : L.T("Modified")) })
        {
            var b = new Button { Content = label + (_sort.Key == k ? (_sort.Dir > 0 ? " ▲" : " ▼") : ""), Classes = { "ghost" }, FontSize = 12, HorizontalAlignment = k == "size" ? HorizontalAlignment.Right : HorizontalAlignment.Left };
            b.Click += (_, _) => { _sort = (k, _sort.Key == k ? -_sort.Dir : 1); RenderList(); };
            Grid.SetColumn(b, col++);
            _header.Children.Add(b);
        }
        _list.ItemsPanel = _icons ? new FuncTemplate<Panel?>(() => new WrapPanel()) : new FuncTemplate<Panel?>(() => new StackPanel());
        var keep = _list.SelectedItems?.OfType<Entry>().Select(e => e.Item.Path).ToHashSet() ?? [];
        var shown = Shown().ToList();
        _list.ItemsSource = new ObservableCollection<Entry>(shown);
        foreach (var e in shown.Where(e => keep.Contains(e.Item.Path))) _list.SelectedItems?.Add(e);
        RenderStatus();
    }

    private Control Row(Entry e)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,100,110,150"), Height = 26, Tag = e };
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = e.Glyph, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = e.Item.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } };
        var size = new TextBlock { Text = e.Item.IsDirectory ? "" : Size(e.Item.Size), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
        var type = new TextBlock { Text = e.TrashId is not null ? Path.GetDirectoryName(e.Item.Path) : Kind(e.Item.Kind), Opacity = .7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var mod = new TextBlock { Text = e.Item.Modified?.ToLocalTime().ToString("g") ?? "", Opacity = .7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(size, 1); Grid.SetColumn(type, 2); Grid.SetColumn(mod, 3);
        g.Children.Add(name); g.Children.Add(size); g.Children.Add(type); g.Children.Add(mod);
        DragDrop.SetAllowDrop(g, e.Item.IsDirectory);
        return g;
    }

    private Control Tile(Entry e)
    {
        var img = new Image { Width = 124, Height = 80, Stretch = Stretch.UniformToFill };
        var glyph = new TextBlock { Text = e.Glyph, FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var thumb = new Border { Width = 124, Height = 80, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)), Child = new Panel { Children = { glyph, img } } };
        if (!e.Item.IsDirectory && e.TrashId is null && e.Item.Kind is "video" or "image")
            _ = Task.Run(async () =>
            {
                if (await _fs.ThumbnailAsync(e.Item.Path, 256) is { } file)
                    await Dispatcher.UIThread.InvokeAsync(() => { try { img.Source = new Bitmap(file); glyph.IsVisible = false; } catch (Exception) { } });
            });
        return new StackPanel
        {
            Width = 136, Spacing = 4, Margin = new Thickness(4), Tag = e,
            Children = { thumb, new TextBlock { Text = e.Item.Name, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextAlignment = TextAlignment.Center, FontSize = 12 },
                new TextBlock { Text = e.Item.IsDirectory ? "" : Size(e.Item.Size), FontSize = 11, Opacity = .6, HorizontalAlignment = HorizontalAlignment.Center } },
        };
    }

    private List<Entry> Selected => _list.SelectedItems?.OfType<Entry>().ToList() ?? [];

    private void RenderStatus()
    {
        var sel = Selected;
        var size = sel.Where(e => !e.Item.IsDirectory).Sum(e => e.Item.Size);
        _status.Text = string.Join(" · ", new[]
        {
            _results is not null ? L.T("{0} found", _results.Count) : L.T("{0} items", Shown().Count()),
            sel.Count > 0 ? L.T("{0} selected", sel.Count) + (size > 0 ? $" ({Size(size)})" : "") : "",
            _free is { } f && _total is { } t && _path is not null && _path != Trash ? L.T("{0} free of {1}", Size(f), Size(t)) : "",
            _clip is { } c ? (c.Move ? L.T("{0} cut, ready to paste", c.Paths.Count) : L.T("{0} copied, ready to paste", c.Paths.Count)) : "",
        }.Where(x => x.Length > 0));
        _queueBtn.IsEnabled = sel.Count > 0 && _path != Trash;
    }

    private async Task RenderPaneAsync()
    {
        if (!_paneScroll.IsVisible) return;
        _paneCts?.Cancel();
        var cts = _paneCts = new CancellationTokenSource();
        _pane.Children.Clear();
        var sel = Selected;
        if (sel.Count != 1 || _path == Trash)
        {
            _pane.Children.Add(Ui.Muted(sel.Count > 1 ? L.T("{0} selected", sel.Count) : _path == Trash ? L.T("Items stay in the trash for 30 days, then they are deleted.") : L.T("Select a file to see its properties.")));
            return;
        }
        var e = sel[0];
        var img = new Image { MaxHeight = 170, Stretch = Stretch.Uniform };
        _pane.Children.Add(img);
        _pane.Children.Add(new TextBlock { Text = e.Item.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        var info = Ui.Muted(L.T("Loading…"));
        _pane.Children.Add(info);
        try
        {
            if (e.Item.Kind is "video" or "image" && await _fs.ThumbnailAsync(e.Item.Path, 320, cts.Token) is { } thumb && !cts.IsCancellationRequested)
                img.Source = new Bitmap(thumb);
            var d = await _fs.DetailsAsync(e.Item.Path, cts.Token);
            if (cts.IsCancellationRequested) return;
            info.Text = string.Join("\n", new[]
            {
                $"{L.T("Type")}: {Kind(d.Item.Kind)}",
                $"{L.T("Size")}: " + (d.Item.IsDirectory ? (d.FolderSize is { } fs ? Size(fs) : L.T("big: not counted")) : Size(d.Item.Size)),
                $"{L.T("Modified")}: {d.Item.Modified?.ToLocalTime():g}", $"{L.T("Created")}: {d.Created?.ToLocalTime():g}",
                $"{L.T("Where")}: {Path.GetDirectoryName(d.Item.Path)}",
            });
            if (d.MediaSummary is { } m) _pane.Children.Add(new TextBlock { Text = m, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var s in d.Streams) _pane.Children.Add(new TextBlock { Text = "• " + s, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            if (d.MediaError is { } err) _pane.Children.Add(Ui.Muted(err));
            var copy = Ui.Button(L.T("Copy path"), async () => { if (Clipboard is { } cb) await cb.SetTextAsync(e.Item.Path); });
            _pane.Children.Add(Ui.Row(6, copy));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KnA.Core.Remote.RemoteException) { info.Text = ex.Message; }
    }

    // ------------------------------------------------------------------ operations

    private List<string> SelectedPaths => Selected.Select(e => e.Item.Path).ToList();

    private async Task<string?> AskAsync(string title, string label, string value)
    {
        string? result = null;
        var box = new TextBox { Text = value };
        var ok = Ui.Button(L.T("OK"), () => { }, primary: true);
        var win = new Window { Title = title, Width = 420, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { result = box.Text; win.Close(); } if (e.Key == Key.Escape) win.Close(); };
        win.Content = new StackPanel { Margin = new Thickness(16), Spacing = 10, Children = { new TextBlock { Text = label }, box, ok } };
        win.Opened += (_, _) => { box.Focus(); var dot = value.LastIndexOf('.'); box.SelectionStart = 0; box.SelectionEnd = dot > 0 ? dot : value.Length; };
        await win.ShowDialog(this);
        return result;
    }

    private async Task NewFolderAsync()
    {
        if (!_writable || _path is null || _path == Trash) return;
        if (await AskAsync(L.T("New folder"), L.T("Folder name"), L.T("New folder")) is not { Length: > 0 } name) return;
        var created = await _fs.CreateFolderAsync(_path, name);
        await GoAsync(_path, false);
        _list.SelectedItem = _list.ItemsSource?.OfType<Entry>().FirstOrDefault(x => x.Item.Path == created);
    }

    private async Task RenameAsync()
    {
        if (Selected is not [var e] || !_writable || _results is not null) return;
        if (await AskAsync(L.T("Rename"), L.T("New name"), e.Item.Name) is not { Length: > 0 } name || name == e.Item.Name) return;
        var to = await _fs.RenameAsync(e.Item.Path, name);
        await GoAsync(_path, false);
        _list.SelectedItem = _list.ItemsSource?.OfType<Entry>().FirstOrDefault(x => x.Item.Path == to);
    }

    private async Task TrashAsync()
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        if (_path == Trash) { await PurgeAsync(sel); return; }
        if (!await Ui.ConfirmAsync(this, L.T("Delete"), sel.Count == 1 ? L.T("Move \"{0}\" to the trash?", sel[0].Item.Name) : L.T("Move {0} items to the trash?", sel.Count))) return;
        var n = await _fs.TrashAsync(SelectedPaths);
        await GoAsync(_path, false);
        _status.Text = _fs.HasOwnTrash ? L.T("{0} item(s) in the trash: you can put them back for 30 days.", n) : L.T("{0} item(s) in the system's trash.", n);
    }

    private async Task PurgeAsync(List<Entry>? items)
    {
        if (!await Ui.ConfirmAsync(this, L.T("Trash"), items is null ? L.T("Empty the trash? Everything in it is deleted for good.") : L.T("Delete {0} item(s) for good? This can't be undone.", items.Count))) return;
        await _fs.EmptyTrashAsync(items?.Select(i => i.TrashId!).ToList());
    }

    private async Task RestoreAsync()
    {
        var back = await _fs.RestoreAsync(Selected.Select(e => e.TrashId).OfType<string>().ToList());
        _status.Text = L.T("{0} item(s) put back.", back.Count);
        await OpenTrashAsync(false);
    }

    private void Copy(bool move)
    {
        if (Selected.Count == 0 || _path == Trash || move && (!_writable || _results is not null)) return;
        _clip = (SelectedPaths, move);
        RenderStatus();
    }

    private async Task PasteAsync(string? into = null)
    {
        var dest = into ?? _path;
        if (_clip is not { } c || dest is null || dest == Trash) return;
        await _fs.TransferAsync(c.Paths, dest, c.Move);
        if (c.Move) _clip = null;
        RenderStatus();
    }

    private async Task QueueAsync()
    {
        if (_addToQueue is null || Selected.Count == 0) return;
        await _addToQueue(SelectedPaths);
        _status.Text = L.T("Added {0} file(s)", Selected.Count);
    }

    private async Task SearchAsync()
    {
        if (_path is null || _path == Trash) return;
        _status.Text = L.T("Searching…");
        _results = (await _fs.SearchAsync(_path, _search.Text!, _hidden)).Select(i => new Entry(i)).ToList();
        RenderList();
    }

    private void Favorite(string p)
    {
        if (!Favorites.Remove(p)) Favorites.Add(p);
        RenderPlaces();
    }

    private void OperationChanged(FileOpInfo o)
    {
        if (o.Finished && o.Error is null)
        {
            _ops.Remove(o.Id);
            _status.Text = L.T("Done: {0}", o.Title) + (o.Renamed.Count > 0 ? " — " + L.T("same names kept with a number: {0}", string.Join(", ", o.Renamed)) : "");
            _ = Safe(RefreshAsync);
        }
        else _ops[o.Id] = o;
        _opsPanel.Children.Clear();
        foreach (var op in _ops.Values)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = op.Percent, Width = 160, Height = 6, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = op.Title + (op.Current is { } c ? " · " + c : "") + (op.Error is { } er ? " — " + er : ""), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var act = op.Finished ? Ui.Button("✕", () => { _ops.Remove(op.Id); OperationChanged(op with { Finished = false }); _ops.Remove(op.Id); _opsPanel.Children.Clear(); })
                : Ui.Button(L.T("Stop"), () => _fs.CancelOperationAsync(op.Id));
            var row = new DockPanel();
            DockPanel.SetDock(act, Dock.Right); DockPanel.SetDock(bar, Dock.Right);
            bar.Margin = new Thickness(10, 0);
            row.Children.Add(act); row.Children.Add(bar); row.Children.Add(text);
            _opsPanel.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ keyboard and context menu

    private async Task KeysAsync(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool typing = FocusManager?.GetFocusedElement() is TextBox;
        if (ctrl && e.Key == Key.L) { e.Handled = true; _address.Focus(); _address.SelectAll(); return; }
        if (ctrl && e.Key == Key.F) { e.Handled = true; _search.Focus(); return; }
        if (e.Key == Key.F5) { e.Handled = true; await RefreshAsync(); return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Left) { e.Handled = true; await GoBackAsync(); return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Right) { e.Handled = true; await GoForwardAsync(); return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Up) { e.Handled = true; await GoUpAsync(); return; }
        if (typing) return;
        switch (e.Key)
        {
            case Key.C when ctrl: e.Handled = true; Copy(false); break;
            case Key.X when ctrl: e.Handled = true; Copy(true); break;
            case Key.V when ctrl: e.Handled = true; await PasteAsync(); break;
            case Key.N when ctrl && e.KeyModifiers.HasFlag(KeyModifiers.Shift): e.Handled = true; await NewFolderAsync(); break;
            case Key.F2: e.Handled = true; await RenameAsync(); break;
            case Key.Delete: e.Handled = true; await TrashAsync(); break;
            case Key.Back: e.Handled = true; await GoUpAsync(); break;
            case Key.Enter when _list.SelectedItem is Entry sel: e.Handled = true; await OpenAsync(sel); break;
        }
    }

    private void ContextMenuFor(ContextRequestedEventArgs e)
    {
        var src = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (src?.DataContext is Entry clicked && !Selected.Contains(clicked)) _list.SelectedItem = clicked;
        if (src is null) _list.SelectedItems?.Clear();
        var sel = Selected;
        var items = new List<Control>();
        void Add(string text, Func<Task> act, bool enabled = true, string? hint = null)
        {
            var mi = new MenuItem { Header = text, IsEnabled = enabled, InputGesture = hint is null ? null : KeyGesture.Parse(hint) };
            mi.Click += async (_, _) => await Safe(act);
            items.Add(mi);
        }
        void Line() { if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator()); }
        if (_path == Trash)
        {
            if (sel.Count > 0) { Add(L.T("Put back"), RestoreAsync); Add(L.T("Delete for good"), () => PurgeAsync(sel), hint: "Delete"); }
            Add(L.T("Empty the trash"), () => PurgeAsync(null));
        }
        else if (sel.Count > 0)
        {
            if (sel is [{ Item.IsDirectory: true } one]) Add(L.T("Open"), () => OpenAsync(one), hint: "Enter");
            if (_addToQueue is not null) Add(L.T("Add to queue"), QueueAsync);
            Line();
            Add(L.T("Cut"), () => { Copy(true); return Task.CompletedTask; }, _writable && _results is null, "Ctrl+X");
            Add(L.T("Copy"), () => { Copy(false); return Task.CompletedTask; }, hint: "Ctrl+C");
            if (sel is [{ Item.IsDirectory: true } dir]) Add(L.T("Paste into this folder"), () => PasteAsync(dir.Item.Path), _clip is not null);
            Line();
            Add(L.T("Rename"), RenameAsync, _writable && sel.Count == 1 && _results is null, "F2");
            Add(L.T("Move to the trash"), TrashAsync, _writable, "Delete");
            Line();
            if (sel is [{ Item.IsDirectory: true } fav]) Add(Favorites.Contains(fav.Item.Path) ? L.T("Remove from favorites") : L.T("Add to favorites"), () => { Favorite(fav.Item.Path); return Task.CompletedTask; });
            Add(L.T("Copy path"), async () => { if (Clipboard is { } cb) await cb.SetTextAsync(string.Join(Environment.NewLine, SelectedPaths)); });
            Add(L.T("Properties"), () => { _paneScroll.IsVisible = true; return RenderPaneAsync(); });
        }
        else if (_path is not null)
        {
            Add(L.T("New folder"), NewFolderAsync, _writable, "Ctrl+Shift+N");
            Add(L.T("Paste"), () => PasteAsync(), _clip is not null && _writable, "Ctrl+V");
            Line();
            Add(Favorites.Contains(_path) ? L.T("Remove from favorites") : L.T("Add to favorites"), () => { Favorite(_path); return Task.CompletedTask; });
            Add(L.T("Refresh"), RefreshAsync, hint: "F5");
        }
        if (items.Count == 0) return;
        var menu = new ContextMenu { ItemsSource = items };
        menu.Open(_list);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ drag & drop

    private async Task DragOutAsync(PointerEventArgs e)
    {
        if (_dragStart is not { } start || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || _path is null || _path == Trash) return;
        if (Point.Distance(start.At, e.GetPosition(_list)) < 8 || Selected.Count == 0) return;
        _dragStart = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PathsFormat, string.Join('\n', SelectedPaths)));
        await DragDrop.DoDragDropAsync(start.Press, data, DragDropEffects.Move | DragDropEffects.Copy);
    }

    /// <summary>The folder a drop lands in: a folder row, a place, or the folder shown.</summary>
    private string? DropTarget(DragEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item)
        {
            if (item.DataContext is Entry { Item.IsDirectory: true, TrashId: null } d) return d.Item.Path;
            if (item.Tag is string p && p.Length > 0 && p != Trash) return p;
        }
        return (e.Source as Control)?.FindAncestorOfType<ListBox>(includeSelf: true) == _list && _path is not null && _path != Trash ? _path : null;
    }

    private async Task DropAsync(DragEventArgs e)
    {
        if (DropTarget(e) is not { } dest) return;
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
            await _fs.ImportAsync(files, dest, new Progress<string>(t => _status.Text = t));
            await RefreshAsync();
            return;
        }
        if (e.DataTransfer.TryGetValue(PathsFormat) is not { } text) return;
        var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(p => p != dest).ToList();
        if (paths.Count == 0 || paths.All(p => Path.GetDirectoryName(p) == dest)) return;
        await _fs.TransferAsync(paths, dest, move: !e.KeyModifiers.HasFlag(KeyModifiers.Control));
    }
}

internal static class ControlTreeExtensions
{
    public static T? FindAncestorOfType<T>(this Control c, bool includeSelf = false) where T : class
    {
        for (Visual? v = includeSelf ? c : c.GetVisualParentCompat(); v is not null; v = v.GetVisualParentCompat())
            if (v is T t) return t;
        return null;
    }

    private static Visual? GetVisualParentCompat(this Visual v) => Avalonia.VisualTree.VisualExtensions.GetVisualParent(v);
}
