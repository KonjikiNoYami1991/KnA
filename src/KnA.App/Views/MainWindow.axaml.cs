using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using KnA.App.ViewModels;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Views;

public partial class MainWindow : Window, IDialogService
{
    public MainWindow()
    {
        InitializeComponent();
        SideTabs.SelectionChanged += (_, _) =>
        {
            if (_fillingTabs || SideTabs.SelectedItem is not TabStripItem { Tag: string tag } || DataContext is not MainViewModel vm) return;
            if (!vm.IsPro) _quickTab = tag; else if (vm.MusicColumn) _musicTab = tag; else _proTab = tag;
            _showTab?.Invoke(tag);
            SideScroll.Offset = default;
        };
        // Smart drag & drop: overlay while dragging, a job under the pointer receives subtitles/audio/fonts.
        AddHandler(DragDrop.DragEnterEvent, (_, e) => DropOverlay.IsVisible = e.DataTransfer.Contains(DataFormat.File));
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            DropHint.Text = JobUnder(e.Source) is { } j
                ? L.T("Drop on \"{0}\": subtitles, audio and fonts are attached to it.", j.FileName)
                : L.T("Videos, discs and folders are queued, subtitles / audio / fonts join their video, presets are imported.");
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            DropOverlay.IsVisible = false;
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 } && DataContext is MainViewModel vm) await vm.DropAsync(paths, JobUnder(e.Source)?.Id);
        });
        KeyDown += async (_, e) =>
        {
            // Ctrl+V / Cmd+V: paste files copied in Explorer / Finder.
            if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                await PasteAsync();
        };
        Opened += async (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                Width = Math.Max(MinWidth, vm.Queue.Settings.WindowWidth);
                Height = Math.Max(MinHeight, vm.Queue.Settings.WindowHeight);
                BuildQuickPanel(vm);
                vm.FormReloaded += () => BuildQuickPanel(vm);
                await vm.CheckUpdatesOnStartAsync();
                // KnA left open for days (queue on a server-like PC): the daily check keeps running
                var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
                timer.Tick += async (_, _) => await vm.CheckUpdatesOnStartAsync();
                timer.Start();
            }
        };
        Closing += async (_, e) =>
        {
            if (DataContext is not MainViewModel vm) return;
            if (!_closeConfirmed && vm.Queue.IsRunning && vm.Queue.Settings.ConfirmOnClose)
            {
                e.Cancel = true;
                if (!await ConfirmAsync("KnA", L.T("Encoding is in progress. Stop it and close KnA? Segmented encodes resume from the last finished segment."))) return;
                _closeConfirmed = true;
                Close();
                return;
            }
            // Streaming mode: the server reads files from here; closing makes its encodes wait (they resume when
            // KnA is opened again, or stop after a while and resume from the last finished segment).
            if (!_closeConfirmed && vm.Remote is { Streaming: > 0 } streaming)
            {
                e.Cancel = true;
                if (!await ConfirmAsync("KnA", L.T("The KnA server is still reading {0} file(s) from this computer while it encodes. If KnA is closed, those encodes wait for it (they go on when KnA is opened again). Close anyway?", streaming.Streaming))) return;
                _closeConfirmed = true;
                Close();
                return;
            }
            if (WindowState == WindowState.Normal)
            {
                vm.Queue.Settings.WindowWidth = Width;
                vm.Queue.Settings.WindowHeight = Height;
                vm.Queue.SaveSettings();
            }
        };
    }

    private bool _closeConfirmed;

    // ------------------------------------------------------------------ side column: tabs

    private string _proTab = "preset", _quickTab = "dest", _musicTab = nameof(MusicTab.Preset);
    private bool _fillingTabs;
    private Action<string>? _showTab;

    /// <summary>A tab's name with its gold dot, shown when something in it was changed (beside the name: no tab moves).</summary>
    private static Panel TabHeader(string text)
    {
        var dot = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, -8, 0), IsVisible = false };
        dot.Bind(Shape.FillProperty, dot.GetResourceObservable("ChangedDot"));
        return new Panel { Children = { new TextBlock { Text = text }, dot } };
    }

    /// <summary>Under every tab: what KnA will do, and what was changed from the preset or the defaults.</summary>
    private void ShowSummary(string sentence, ChangedSettings changed)
    {
        foreach (var tab in SideTabs.Items.OfType<TabStripItem>())
        {
            var what = changed.On(((string)tab.Tag!).ToLowerInvariant());
            var (text, dot) = ((TextBlock)((Panel)tab.Content!).Children[0], ((Panel)tab.Content!).Children[1]);
            dot.IsVisible = what.Count > 0;
            var tip = what.Count > 0 ? L.T("Changed: {0}", string.Join(", ", what)) : null;
            ToolTip.SetTip(tab, tip);
            Avalonia.Automation.AutomationProperties.SetName(tab, tip is null ? text.Text! : text.Text + ". " + tip);
        }
        var lines = new StackPanel { Spacing = 6, Children = { new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Text = sentence } } };
        if (changed.Note is { } note)
        {
            var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 8, 0) };
            dot.Bind(Shape.FillProperty, dot.GetResourceObservable("ChangedDot"));
            var row = new DockPanel { Name = "ChangedNote" };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(Ui.Muted(note));
            lines.Children.Add(row);
        }
        SideSummary.Content = new Border
        {
            Child = lines, Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.Parse("#1AF5C242")), BorderBrush = new SolidColorBrush(Color.Parse("#4DF5C242")),
        };
    }

    /// <summary>Fills the side column's tabs (the chosen one is kept, the first one takes its place when it is gone) and shows it.</summary>
    private void SetSideTabs(IReadOnlyList<(string Tag, string Text)> tabs, string current, Action<string> show)
    {
        _showTab = show;
        if (tabs.All(t => t.Tag != current)) current = tabs[0].Tag;
        _fillingTabs = true;
        try
        {
            // The same tabs are left alone: rebuilding them would take the keyboard focus away.
            if (!SideTabs.Items.OfType<TabStripItem>().Select(t => (string)t.Tag!).SequenceEqual(tabs.Select(t => t.Tag)))
            {
                SideTabs.Items.Clear();
                foreach (var (tag, text) in tabs) SideTabs.Items.Add(new TabStripItem { Content = TabHeader(text), Tag = tag });
            }
            SideTabs.SelectedItem = SideTabs.Items.OfType<TabStripItem>().First(t => (string)t.Tag! == current);
        }
        finally { _fillingTabs = false; }
        show(current);
    }

    private static JobViewModel? JobUnder(object? source)
    {
        for (var c = source as Control; c is not null; c = c.Parent as Control)
            if (c.DataContext is JobViewModel j) return j;
        return null;
    }

    /// <summary>
    /// Quick mode's side panel: where the file goes, the account (the app's limit), an optional maximum size, and a
    /// sentence saying what KnA will do. Mirrors the web UI's #quick-panel.
    /// </summary>
    private void BuildDestinationPanel(MainViewModel vm)
    {
        vm.RefreshQuick();
        var destinations = vm.MusicDestinations;
        var choice = vm.Queue.Settings.Quick;
        var catalog = QuickMode.Catalog;
        var d = QuickMode.Find(choice.Destination);
        // Grouped by category (Messages, Social networks, Video and streaming, Home and archive).
        var groups = new StackPanel { Spacing = 8 };
        foreach (var (_, groupName, members) in catalog.Groups())
        {
            var grid = new UniformGrid { Columns = 3 };
            groups.Children.Add(new TextBlock { Text = groupName.ToUpperInvariant(), Classes = { "label" }, Margin = new Thickness(0, 2, 0, 0) });
            groups.Children.Add(grid);
            foreach (var x in members)
            {
                var b = new Button
                {
                    Content = new TextBlock { Text = x.DisplayName, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontWeight = FontWeight.SemiBold, FontSize = 12.5 },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(6, 7), MinHeight = 35,   // all of them fit in the window KnA opens with
                };
                if (x.Id == d.Id) b.Classes.Add("primary");
                ToolTip.SetTip(b, x.DisplayDescription);
                b.Click += (_, _) => { vm.SetQuick(choice with { Destination = x.Id, Limit = null }); BuildQuickPanel(vm); };
                grid.Children.Add(b);
            }
        }
        var where = new StackPanel { Spacing = 10, Children = { groups, Ui.Muted(d.DisplayDescription) } };
        var panel = new StackPanel { Spacing = 10 };
        if (d.Limits.Count > 1)
        {
            var current = d.Limits.FirstOrDefault(l => l.Id == choice.Limit) ?? d.Limits[0];
            panel.Children.Add(Ui.Field("Account or way of sending",
                Ui.Choice("Account or way of sending", d.Limits.Select(l => (l.Id, QuickMode.LimitLabel(l))), current.Id,
                    id => { vm.SetQuick(vm.Queue.Settings.Quick with { Limit = id }); BuildQuickPanel(vm); })));
        }
        var size = new NumericUpDown
        {
            Minimum = 0, Maximum = 10_000_000, Increment = 1, FormatString = "0", PlaceholderText = L.T("no limit"),
            Value = choice.MaxSizeMb is { } mb ? (decimal)mb : null, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var source = Ui.Muted(QuickMode.LimitSource(vm.QuickPlan?.Limit) ?? "");
        size.ValueChanged += (_, e) =>
        {
            vm.SetQuick(vm.Queue.Settings.Quick with { MaxSizeMb = e.NewValue is > 0 and var v ? (double)v : null });
            Summary();
        };
        panel.Children.Add(Ui.Field("Maximum size (MB, optional)", size));
        if (QuickMode.CanSplit(d, choice))
        {
            var split = new CheckBox { Content = L.T("If it is too long for the limit, cut it into parts"), IsChecked = choice.Split };
            ToolTip.SetTip(split, L.T("Otherwise KnA lowers the resolution down to 480p, then only warns."));
            split.IsCheckedChanged += (_, _) => { vm.SetQuick(vm.Queue.Settings.Quick with { Split = split.IsChecked == true }); Summary(); };
            panel.Children.Add(split);
        }
        panel.Children.Add(source);
        // Music dropped in quick mode: where it is going too (phone, car stereo…), or the user's own music settings.
        var music = vm.Queue.Settings.Music;
        var musicHelp = Ui.Muted(KnA.Core.Music.MusicPresets.Match(destinations, music)?.DisplayDescription ?? L.T("The settings of the Music window."));
        var musicCombo = Ui.Combo(new List<(string, string)> { ("", L.T("My own settings")) }
                .Concat(destinations.Select(m => (m.Id, m.DisplayName))),
            KnA.Core.Music.MusicPresets.Match(destinations, music)?.Id ?? "", id =>
            {
                if (destinations.FirstOrDefault(m => m.Id == id) is not { } m) return;
                vm.Queue.Settings.Music = m.Apply(vm.Queue.Settings.Music);
                vm.Queue.SaveSettings();
                musicHelp.Text = m.DisplayDescription;
                vm.UpdateMusicAdvice();
                Summary();
            });
        var musicPanel = Ui.Field("Music goes to", new StackPanel { Spacing = 4, Children = { musicCombo, musicHelp } });
        SetSideTabs([("dest", L.T("Where is it going?")), ("limit", L.T("Limits")), ("music", L.T("Music"))], _quickTab,
            tab => QuickPanel.Content = tab switch { "limit" => panel, "music" => musicPanel, _ => where });
        Summary();

        void Summary() => ShowSummary(vm.QuickPlan?.Summary ?? "", SettingsOverview.Compare(vm.Queue.Settings.Quick, vm.Queue.Settings.Music, destinations));
    }

    private void OnKind(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.MusicColumn = sender == KindMusic;
        KindVideo.IsChecked = !vm.MusicColumn;   // pressed again, the one in use stays pressed
        KindMusic.IsChecked = vm.MusicColumn;
    }

    /// <summary>Side column in Pro for music: destinations and presets, format, sound, tags, folders.</summary>
    private void BuildMusicPanel(MainViewModel vm)
    {
        var form = new MusicForm(vm, vm.FormMusic, Enum.Parse<MusicTab>(_musicTab));
        form.Changed += s => { vm.FormMusic = s; Summary(); };
        form.Picked += d => { vm.ApplyMusicPreset(d); Summary(); };
        SetSideTabs([(nameof(MusicTab.Preset), L.T("Preset")), (nameof(MusicTab.Format), L.T("Format")), (nameof(MusicTab.Sound), L.T("Sound")),
            (nameof(MusicTab.Tags), L.T("Tags")), (nameof(MusicTab.Folders), L.T("Folders"))], _musicTab, tab =>
        {
            form.Tab = Enum.Parse<MusicTab>(tab);
            QuickPanel.Content = form;
        });
        Summary();

        void Summary() => ShowSummary(SettingsOverview.Sentence(vm.FormMusic), SettingsOverview.Compare(vm.FormMusic, vm.FormMusicStart.Settings, vm.FormMusicStart.Preset));
    }

    /// <summary>Side column: presets and the shared settings form, one tab each group (Pro), or the destinations (quick mode).</summary>
    private void BuildQuickPanel(MainViewModel vm)
    {
        KindVideo.IsChecked = !vm.MusicColumn;
        KindMusic.IsChecked = vm.MusicColumn;
        if (!vm.IsPro) { BuildDestinationPanel(vm); return; }
        if (vm.MusicColumn) { BuildMusicPanel(vm); return; }
        var presets = vm.Presets;
        var current = presets.FirstOrDefault(p => p.Name == vm.FormSettings.PresetName);
        // The profiles made for the machine that encodes are cards; the other presets, as many as one likes, are a list.
        var cards = new StackPanel { Spacing = 8 };
        foreach (var p in presets.Where(p => p.Card is not null))
        {
            var b = new ToggleButton { Classes = { "preset" }, IsChecked = p == current, Content = PresetCardContent(p.Card!) };
            ToolTip.SetTip(b, p.Description);
            Avalonia.Automation.AutomationProperties.SetName(b, $"{p.Card!.Title}. {p.Card.Line}. {p.Card.Time}");
            b.Click += (_, _) => { b.IsChecked = true; vm.ApplyPreset(p); };   // again on the same one: its settings as they are now
            cards.Children.Add(b);
        }
        var note = Ui.Muted(current?.Card?.Note ?? "");
        note.IsVisible = note.Text is { Length: > 0 };
        if (cards.Children.Count > 0) cards.Children.Add(note);
        bool onServer = vm.Remote is not null;
        if (!onServer && presets.Any(p => p.Card is { Timed: false }))
        {
            var test = new Button { Classes = { "ghost" }, FontSize = 12, Content = L.T("Measure the times: test this computer") };
            test.Click += OnTestComputer;
            cards.Children.Add(test);
        }
        var others = presets.Where(p => p.Card is null).ToList();
        var items = new List<(string?, string)> { (null, current?.Card is null ? L.T("— custom —") : L.T("— choose —")) };
        items.AddRange(others.Select(p => ((string?)p.Name, (p.BuiltIn ? "" : "★ ") + p.Name)));
        var combo = Ui.Combo(items, current is { Card: null } ? current.Name : null, name =>
        {
            if (name is not null && others.FirstOrDefault(p => p.Name == name) is { } p) vm.ApplyPreset(p);
        });
        var wizard = PresetButton("IconWand", L.T("Preset wizard"));
        wizard.Click += async (_, _) => await vm.RunWizardAsync();
        var aiButton = PresetButton("IconWand", L.T("Ask the AI assistant"));
        aiButton.Click += async (_, _) =>
        {
            var w = new AiAssistantWindow(vm.Editor, vm.FormSettings) { Icon = Icon };
            await w.ShowDialog(this);
            if (w.Accepted is { } s) { vm.FormSettings = s with { PresetName = null }; BuildQuickPanel(vm); }
        };
        var saveAs = PresetButton("IconSave", L.T("Save as preset"));
        saveAs.Click += async (_, _) =>
        {
            if (await PromptAsync(L.T("Save as preset"), L.T("Preset name"), vm.FormSettings.PresetName ?? "") is { Length: > 0 } name)
            {
                try { await vm.SaveAsPresetAsync(name); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or KnA.Core.Remote.RemoteException) { await ShowTextAsync(L.T("Error"), ex.Message); }
            }
        };
        var delete = PresetButton("IconTrash", L.T("Delete preset"));
        delete.IsVisible = current is { BuiltIn: false };
        delete.Click += async (_, _) => { if (current is not null) await vm.DeletePresetAsync(current); };

        var manage = PresetButton("IconList", L.T("Manage presets"));
        ToolTip.SetTip(manage, L.T("Manage presets: edit everything, apply parts to the selected files, import/export"));
        manage.Click += async (_, _) =>
        {
            if (vm.Remote is { } remote)
            {
                // The preset manager works on this computer's presets: a server's are managed in its web page.
                if (await ConfirmAsync(L.T("Presets"), L.T("On a KnA server the presets are managed in its web page (the side panel saves and deletes them here too). Open it?")))
                    MainViewModel.OpenInBrowser(remote.Client.BaseUri.ToString());
                return;
            }
            var w = new PresetManagerWindow(vm.Queue, () => vm.FormSettings,
                () => vm.Jobs.Where(j => j.IsSelected).Select(j => j.Id).ToList(), vm.FormSettings.PresetName) { Icon = Icon };
            await w.ShowDialog(this);
            if (w.UseForNewFiles is { } chosen) vm.ApplyPreset(chosen);
            else if (w.Changed) vm.ReloadPresets();
            BuildQuickPanel(vm);
        };
        var description = Ui.Muted(current is { Card: null } ? current.Description ?? "" : "");
        description.IsVisible = description.Text is { Length: > 0 };
        var presetPage = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Field(cards.Children.Count == 0 ? "Preset" : "Other presets", combo), description,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { wizard, aiButton, manage, saveAs, delete } },
            },
        };
        if (cards.Children.Count > 0) presetPage.Children.Insert(0, Ui.Field(onServer ? "Ready-made for this server" : "Ready-made for this computer", cards));

        var form = new SettingsForm(vm.FormSettings, () => vm.Queue.Settings.Capabilities, full: false, () => vm.Queue.Tools);
        form.Changed += s =>
        {
            // Any manual change detaches the form from its preset.
            vm.FormSettings = s with { PresetName = null };
            if (combo.SelectedIndex != 0) combo.SelectedIndex = 0;
            ((ComboBoxItem)combo.Items[0]!).Content = L.T("— custom —");
            foreach (var b in cards.Children.OfType<ToggleButton>()) b.IsChecked = false;
            delete.IsVisible = description.IsVisible = note.IsVisible = false;
            Tabs();   // another profile can have other tabs
        };
        Tabs();

        void Tabs()
        {
            var p = form.Settings.ProfileDefinition;
            List<(string, string)> tabs = [("preset", L.T("Preset")), (nameof(QuickTab.Video), L.T("Video"))];
            if (SettingsForm.HasTab(p, QuickTab.Quality)) tabs.Add((nameof(QuickTab.Quality), L.T("Quality")));
            if (SettingsForm.HasTab(p, QuickTab.Tracks)) tabs.Add((nameof(QuickTab.Tracks), L.T("Audio and subs")));
            if (SettingsForm.HasTab(p, QuickTab.Other)) tabs.Add((nameof(QuickTab.Other), L.T("Other")));
            SetSideTabs(tabs, _proTab, tab =>
            {
                if (Enum.TryParse<QuickTab>(tab, out var part)) form.Tab = part;
                QuickPanel.Content = tab == "preset" ? presetPage : form;
            });
            var now = Fit(form.Settings);
            ShowSummary(SettingsOverview.Sentence(now), SettingsOverview.Compare(now, Fit(vm.FormStart.Settings), vm.FormStart.Preset));
        }

        JobSettings Fit(JobSettings s) => SettingsForm.Fit(s, vm.Queue.Settings.Capabilities, vm.Queue.Tools);
    }

    private static StackPanel PresetCardContent(PresetCard c)
    {
        var time = Ui.Muted(c.Time);
        time.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(time, Dock.Right);
        return new StackPanel
        {
            Spacing = 2,
            Children = { new DockPanel { Children = { time, new TextBlock { Text = c.Title, FontWeight = FontWeight.SemiBold, FontSize = 14 } } }, Ui.Muted(c.Line) },
        };
    }

    private Button PresetButton(string icon, string text) => new()
    {
        Padding = new Thickness(10, 7),
        Content = Ui.Row(9, new PathIcon { Data = this.FindResource(icon) as Geometry, Width = 16, Height = 16 }, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }),
    };

    private Task<string?> PromptAsync(string title, string label, string value) => Ui.PromptAsync(this, title, label, value);

    private async Task PasteAsync()
    {
        if (Clipboard is null || DataContext is not MainViewModel vm) return;
        var paths = new List<string>();
        if (await Clipboard.TryGetFilesAsync() is { Length: > 0 } items)
            paths.AddRange(items.Select(i => i.TryGetLocalPath()).OfType<string>());
        else if (await Clipboard.TryGetTextAsync() is { } text)
            paths.AddRange(text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (paths.Count > 0) await vm.DropAsync(paths);
    }

    // ------------------------------------------------------------------ IDialogService

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Add files"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(L.T("Video")) { Patterns = KnA.Core.Settings.MediaExtensions.Video.Select(e => "*" + e).ToList() },
                FilePickerFileTypes.All,
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Add this folder") });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public Task ShowTextAsync(string title, string text) => TextWindow.ShowAsync(this, title, text);

    public async Task<bool> ConfirmAsync(string title, string message)
    {
        bool result = false;
        var yes = new Button { Content = L.T("Yes"), Classes = { "primary" }, MinWidth = 80 };
        var no = new Button { Content = L.T("No"), MinWidth = 80 };
        var win = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 16, MaxWidth = 420,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } },
                },
            },
        };
        yes.Click += (_, _) => { result = true; win.Close(); };
        no.Click += (_, _) => win.Close();
        await win.ShowDialog(this);
        return result;
    }

    public Task ShowSettingsAsync(MainViewModel vm, string tab = "general") => new SettingsWindow(vm.Queue, tab, vm.Watch, vm) { Icon = Icon }.ShowDialog(this);

    private async void OnTestComputer(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ComputerButton.Flyout?.Hide();
        if (DataContext is MainViewModel vm) await new HardwareCheckWindow(vm.HardwareCheck) { Icon = Icon }.ShowDialog(this);
    }

    private void OnWhereEncoded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ComputerButton.Flyout?.Hide();
        if (DataContext is MainViewModel vm) vm.OpenServerSettingsCommand.Execute(null);
    }

    public Task ShowMusicAsync(MainViewModel vm, IReadOnlyList<QueueJob> jobs) => new MusicWindow(vm, jobs) { Icon = Icon }.ShowDialog(this);
    public Task ShowEditorAsync(MainViewModel vm, QueueJob job, string tab) => new JobEditorWindow(vm.Editor, job, tab) { Icon = Icon }.ShowDialog(this);

    public async Task<Preset?> ShowWizardAsync(MainViewModel vm)
    {
        var w = new PresetWizardWindow(vm.Editor) { Icon = Icon };
        await w.ShowDialog(this);
        return w.Result;
    }

    public void CloseApp() => Close();

    /// <summary>KnA's file manager: this computer's disks, or the KnA server's folders (queued where they are) in client mode.</summary>
    private async void OnFiles(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        KnA.Core.Files.IFileSystem fs;
        Func<IReadOnlyList<string>, Task> add;
        if (vm.Remote is { } remote)
        {
            fs = new KnA.Core.Files.RemoteFileSystem(remote.Client, remote.Server?.Name ?? remote.Client.BaseUri.Host, System.IO.Path.Combine(vm.Queue.Store.DataDirectory, "remote-cache"));
            add = async paths =>
            {
                try { await remote.Client.AddServerPathsAsync(paths, vm.CurrentSettings()); }
                catch (KnA.Core.Remote.RemoteException ex) { await ShowTextAsync(L.T("Error"), ex.Message); }
            };
        }
        else
        {
            fs = new KnA.Core.Files.LocalFileSystem(() => vm.Queue.Tools, vm.Queue.Store.DataDirectory);
            add = paths => { vm.AddPaths(paths); return Task.CompletedTask; };
        }
        await new FileExplorerWindow(fs, add) { Icon = Icon }.ShowDialog(this);
        (fs as IDisposable)?.Dispose();
    }
}
