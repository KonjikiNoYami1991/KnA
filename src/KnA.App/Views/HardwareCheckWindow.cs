using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.App.Views;

/// <summary>
/// "Does KnA suit this computer?": starts the hardware check and shows its answer in plain words (the web page's check.js).
/// Before the test, what it looks at; while it runs, the same tiles filled in; then the answer, the causes of what went
/// wrong and every test. The test goes on when the window is closed; opening it again shows where it is.
/// </summary>
public sealed class HardwareCheckWindow : Window
{
    private readonly HardwareCheckHost _host;
    private readonly StackPanel _answer = new() { Spacing = 12 }, _groups = new() { Spacing = 6 };
    private readonly TextBlock _step = Ui.Muted(""), _status = Ui.Muted(""), _stage = new() { FontWeight = FontWeight.SemiBold }, _time = Ui.Muted("");
    private readonly ProgressBar _bar = new() { Height = 6, Maximum = 1 };
    private readonly Border _progress;
    private readonly Button _start, _stop, _save;
    private readonly CheckBox _full, _onlyBad;
    private readonly StackPanel _details;
    private readonly DispatcherTimer _clock;
    /// <summary>Areas the person opened: the list is built again at every result.</summary>
    private readonly HashSet<string> _open = [];
    private bool _wantsFull;

    public HardwareCheckWindow(HardwareCheckHost host)
    {
        _host = host;
        Title = L.T("Does KnA suit this computer?");
        Width = 860; Height = 760; MinWidth = 560; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _start = Ui.Button(L.T("Start the test"), Start, primary: true);
        _stop = Ui.Button(L.T("Stop"), _host.Stop);
        _save = Ui.Button(L.T("Save the report…"), SaveAsync);
        _full = Ui.Check(L.T("Also the technical details for KnA's developers (takes longer)"), false, v => _wantsFull = v);
        _onlyBad = Ui.Check(L.T("Only what did not go well"), false, _ => Render());

        var head = new DockPanel();
        DockPanel.SetDock(_time, Dock.Right);
        head.Children.Add(_time);
        head.Children.Add(_stage);
        _progress = Ui.Card(new StackPanel { Spacing = 8, Children = { head, _bar, _step } });

        var title = new DockPanel();
        DockPanel.SetDock(_onlyBad, Dock.Right);
        title.Children.Add(_onlyBad);
        title.Children.Add(new TextBlock { Text = L.T("Every test"), FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _details = new StackPanel { Spacing = 8, Children = { title, _groups } };

        var top = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Muted(L.T("KnA makes a few short videos, converts them on this computer and checks the results: a few minutes, longer without a graphics card. Your files and settings are not touched, and nothing is sent: the report stays here, without your name or folders, and you decide whether to share it."), 13),
                _full, Ui.Row(8, _start, _stop, _save), _status, _progress,
            },
        };
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Margin = new Thickness(0, 14, 0, 0), Content = new StackPanel { Spacing = 20, Margin = new Thickness(0, 0, 14, 0), Children = { _answer, _details } } });
        Content = root;

        _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _time.Text = Time(_host.Status.Elapsed));
        ActualThemeVariantChanged += (_, _) => Render();
        _host.Changed += OnChanged;
        Closed += (_, _) => { _host.Changed -= OnChanged; _clock.Stop(); };
        Render();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Render);

    private void Start()
    {
        _status.Text = "";
        _open.Clear();
        try { _host.Start(_wantsFull); }
        catch (InvalidOperationException ex) { _status.Text = ex.Message; _status.IsVisible = true; }
    }

    // ---------------------------------------------------------------- pieces

    private static string Mark(CheckState? s) => s switch { CheckState.Ok => "✓", CheckState.Warning => "!", CheckState.Failed => "✕", CheckState.Skipped => "–", _ => "" };

    /// <summary>The app's state colours, darker on the light theme or the symbols would fade into it.</summary>
    private static Color Colour(CheckState? s) => Color.Parse(Application.Current?.ActualThemeVariant == ThemeVariant.Light
        ? s switch { CheckState.Ok => "#0B8A5E", CheckState.Warning => "#A86A00", CheckState.Failed => "#CF3B3B", _ => "#646D82" }
        : s switch { CheckState.Ok => "#34D399", CheckState.Warning => "#FBBF24", CheckState.Failed => "#F87171", _ => "#8D95A8" });

    private static SolidColorBrush Tint(CheckState? s, double opacity) => new(Colour(s), opacity);

    private static string Icon(CheckTopic t) => t switch
    {
        CheckTopic.Programs => "IconGear", CheckTopic.Hardware => "IconChip", CheckTopic.Convert => "IconFilm", CheckTopic.Speed => "IconClock",
        CheckTopic.Hdr => "IconSun", CheckTopic.Health => "IconPulse", CheckTopic.Sources => "IconPhone", CheckTopic.Filters => "IconWand", _ => "IconPlay",
    };

    internal static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>A symbol in a circle of the state's colour: read without the colour too.</summary>
    private static Border Badge(CheckState? s, double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Tint(s, 0.18), VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock { Text = Mark(s), Foreground = Tint(s, 1), FontWeight = FontWeight.Bold, FontSize = size * 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    private Border TopicIcon(CheckTopic topic) => new()
    {
        Width = 34, Height = 34, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Color.Parse("#F5C242"), 0.14),
        Child = new PathIcon { Width = 17, Height = 17, Data = this.TryFindResource(Icon(topic), out var g) || Application.Current!.TryFindResource(Icon(topic), out g) ? (Geometry)g! : null!, Foreground = new SolidColorBrush(Color.Parse("#D98A2B")) },
    };

    private static Border Card(Control left, Control body, Control? right, CheckState? edge = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(body, 1);
        g.Children.Add(left);
        g.Children.Add(body);
        if (right is not null) { Grid.SetColumn(right, 2); g.Children.Add(right); }
        var card = Ui.Card(g, 12);
        if (edge is not null) card.BorderBrush = Tint(edge, 0.55);
        return card;
    }

    /// <summary>Two columns whose rows share the height of the taller card.</summary>
    private static Grid Pairs(IReadOnlyList<Control> cards)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10, RowSpacing = 10 };
        for (int i = 0; i < cards.Count; i++)
        {
            if (i % 2 == 0) g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(cards[i], i / 2);
            Grid.SetColumn(cards[i], i % 2);
            if (i % 2 == 0 && i == cards.Count - 1) Grid.SetColumnSpan(cards[i], 2);
            g.Children.Add(cards[i]);
        }
        return g;
    }

    private static TextBlock Bold(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Plain(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    // ---------------------------------------------------------------- the page

    private void Render()
    {
        var s = _host.Status;
        _start.IsVisible = _full.IsVisible = !s.Running;
        _start.Content = s.Verdict is null ? L.T("Start the test") : L.T("Test again");
        _stop.IsVisible = _progress.IsVisible = s.Running;
        _clock.IsEnabled = s.Running;
        if (s.Running)
        {
            _stage.Text = s.Stages > 0 ? L.T("Part {0} of {1}: {2}", s.Stage, s.Stages, s.StageName ?? "") : s.StageName ?? L.T("Starting…");
            _step.Text = s.Step;
            _time.Text = Time(s.Elapsed);
            _bar.IsIndeterminate = s.Stages == 0;
            _bar.Value = s.Stages > 0 ? (s.Stage - 0.5) / s.Stages : 0;
        }
        _save.IsVisible = !s.Running && s.HasReport;
        if (s.Message is not null) _status.Text = s.Message;
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text);

        _answer.Children.Clear();
        if (s.Verdict is { } v)
        {
            _answer.Children.Add(Hero(s, v));
            if (s.Comparison is { } parts) _answer.Children.Add(Comparison(parts));
            if (v.Speeds.Count > 0) _answer.Children.Add(Speeds(v));
            if (s.Profiles is { Count: > 0 } profiles) _answer.Children.Add(Profiles(profiles));
            _answer.Children.Add(Pairs(v.Points.Where(p => p.Topic != CheckTopic.Speed || v.Speeds.Count == 0).Select(p =>
                (Control)Card(TopicIcon(p.Topic), new StackPanel { Spacing = 3, Children = { Bold(p.Title), Plain(p.Text) } }, Badge(p.State, 24), p.State is CheckState.Ok or CheckState.Skipped ? null : p.State)).ToList()));
        }
        else
            _answer.Children.Add(Pairs(s.Tiles.Select(t => (Control)Card(TopicIcon(t.Topic),
                new StackPanel { Spacing = 3, Children = { Bold(t.Title), Ui.Muted(t.Tried > 0 ? L.T("{0} of {1} tests passed", t.Passed, t.Tried) : t.What) } },
                t.State is null ? null : Badge(t.State, 24), t.State is CheckState.Failed or CheckState.Warning ? t.State : null)).ToList()));

        if (s.Causes is { Count: > 0 } causes) _answer.Children.Add(Causes(causes));

        _details.IsVisible = s.Results.Count > 0;
        _groups.Children.Clear();
        foreach (var g in s.Groups)
            if (_onlyBad.IsChecked != true || g.Failed + g.Warnings > 0) _groups.Children.Add(Group(g, s.Results));
        if (_groups.Children.Count == 0) _groups.Children.Add(Ui.Muted(L.T("Everything went well.")));
    }

    private static Border Hero(CheckStatus s, CheckVerdict v)
    {
        var state = v.Answer switch { CheckAnswer.Yes => CheckState.Ok, CheckAnswer.Partly => CheckState.Warning, _ => CheckState.Failed };
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        void Chip(int n, CheckState c, string text)
        {
            if (n > 0) chips.Children.Add(new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3), Background = Tint(c, 0.18), Child = new TextBlock { FontSize = 12.5, Text = $"{Mark(c)} {text}" } });
        }
        Chip(s.Groups.Sum(g => g.Passed), CheckState.Ok, L.T("{0} passed", s.Groups.Sum(g => g.Passed)));
        Chip(s.Groups.Sum(g => g.Warnings), CheckState.Warning, L.T("{0} to look at", s.Groups.Sum(g => g.Warnings)));
        Chip(s.Groups.Sum(g => g.Failed), CheckState.Failed, L.T("{0} did not work", s.Groups.Sum(g => g.Failed)));
        Chip(s.Groups.Sum(g => g.Skipped), CheckState.Skipped, L.T("{0} skipped", s.Groups.Sum(g => g.Skipped)));
        if (s.Elapsed > 0) chips.Children.Add(new TextBlock { Classes = { "muted" }, FontSize = 12.5, Text = L.T("in {0}", Time(s.Elapsed)), VerticalAlignment = VerticalAlignment.Center });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16 };
        var badge = Badge(state, 52);
        badge.VerticalAlignment = VerticalAlignment.Center;
        var text = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = v.Title, FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap }, chips } };
        Grid.SetColumn(text, 1);
        row.Children.Add(badge);
        row.Children.Add(text);
        return new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(18), BorderThickness = new Thickness(1), BorderBrush = Tint(state, 0.55), Background = Tint(state, 0.08), Child = row };
    }

    /// <summary>The cards and the processor side by side: what works with one and not with the other.</summary>
    private Border Comparison(CheckComparison c)
    {
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(1.3, GridUnitType.Star), .. c.Components.Select(_ => new ColumnDefinition(1, GridUnitType.Star))], ColumnSpacing = 14, RowSpacing = 8 };
        void Cell(Control x, int row, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(x, row);
            Grid.SetColumn(x, column);
            grid.Children.Add(x);
        }
        for (int i = 0; i < c.Components.Count; i++)
        {
            var head = new StackPanel { Children = { Bold(c.Components[i].Name) } };
            if (c.Components[i].Encoder.Length > 0) head.Children.Add(Ui.Muted(c.Components[i].Encoder));
            Cell(head, 0, i + 1);
        }
        for (int r = 0; r < c.Rows.Count; r++)
        {
            Cell(Plain(c.Rows[r].Title), r + 1, 0);
            for (int i = 0; i < c.Rows[r].Cells.Count; i++)
            {
                var x = c.Rows[r].Cells[i];
                CheckState state = x.Can switch { CheckCan.Yes => CheckState.Ok, CheckCan.Failed => CheckState.Failed, _ => CheckState.Skipped };
                var cell = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*"), ColumnSpacing = 4 };
                var text = x.Can is CheckCan.No or CheckCan.NotTried ? Ui.Muted(x.Text, 13) : Plain(x.Text);
                Grid.SetColumn(text, 1);
                cell.Children.Add(new TextBlock { Text = CheckComparison.Mark(x.Can), FontSize = 13, FontWeight = FontWeight.Bold, Foreground = Tint(state, 1) });
                cell.Children.Add(text);
                Cell(cell, r + 1, i + 1);
            }
        }
        var body = new StackPanel { Spacing = 10, Children = { Bold(L.T("Component by component")), grid } };
        if (c.Notes.Count > 0) body.Children.Add(Plain(string.Join("\n", c.Notes.Select(n => "• " + n))));
        body.Children.Add(Ui.Muted(L.T("no: it is not made for it. Test failed: it should do it, and something went wrong. Not tried: this test did not get to it.")));
        return Card(TopicIcon(CheckTopic.Hardware), body, null);
    }

    /// <summary>How fast each encoder is: one bar each, longer = faster, with a film's times beside it.</summary>
    private Border Speeds(CheckVerdict v)
    {
        var body = new StackPanel { Spacing = 10, Children = { Bold(L.T("How long a film takes")) } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 14, RowSpacing = 8 };
        void Cell(Control c, int row, int column) { Grid.SetRow(c, row); Grid.SetColumn(c, column); c.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(c); }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(Ui.Muted(L.T("Speed in Full HD")), 0, 1);
        Cell(Ui.Muted("Full HD"), 0, 2);
        Cell(Ui.Muted("4K"), 0, 3);
        double max = v.Speeds.Max(x => x.Fps);
        for (int i = 0; i < v.Speeds.Count; i++)
        {
            var x = v.Speeds[i];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Cell(Plain(x.Name), i + 1, 0);
            double part = Math.Max(0.01, x.Fps / max);
            var bar = new Grid { ColumnDefinitions = [new ColumnDefinition(0.8 * part, GridUnitType.Star), new ColumnDefinition(1 - 0.8 * part, GridUnitType.Star)], ColumnSpacing = 8 };
            bar.Children.Add(new Border { Height = 12, CornerRadius = new CornerRadius(0, 4, 4, 0), Background = new SolidColorBrush(Color.Parse("#D98A2B")) });
            var fps = Ui.Muted($"{x.Fps.ToString("0", CultureInfo.InvariantCulture)} fps");
            fps.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(fps, 1);
            bar.Children.Add(fps);
            Cell(bar, i + 1, 1);
            Cell(Bold(x.FullHd), i + 1, 2);
            Cell(Bold(x.Uhd), i + 1, 3);
        }
        body.Children.Add(grid);
        body.Children.Add(Ui.Muted(L.T("Times of a two-hour film.") + " " + (v.Speeds.Any(x => x.Uhd.StartsWith('≈')) ? L.T("≈: 4K worked out from Full HD, not measured: it would have kept this device busy for minutes.") + " " : "") + L.T("An estimate from a short test video; a real film can take more or less.")));
        return Card(TopicIcon(CheckTopic.Speed), body, null);
    }

    /// <summary>The three presets this test has just fitted to the computer.</summary>
    private Border Profiles(IReadOnlyList<CheckProfile> profiles)
    {
        var body = new StackPanel { Spacing = 8, Children = { Bold(L.T("Quality profiles for this computer")) } };
        foreach (var p in profiles) body.Children.Add(new StackPanel { Children = { Plain(p.Name), Ui.Muted(p.Text) } });
        body.Children.Add(Ui.Muted(L.T("They are in the preset list, ready to use. Times and quality are estimates from short clips made by KnA: a real film can behave differently.")));
        return Card(TopicIcon(CheckTopic.Filters), body, null);
    }

    private static StackPanel Causes(IReadOnlyList<CheckCause> causes)
    {
        var p = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { new TextBlock { Text = L.T("What did not work, and why"), FontSize = 16, FontWeight = FontWeight.SemiBold } } };
        foreach (var c in causes)
        {
            var body = new StackPanel { Spacing = 4, Children = { Bold(c.Title) } };
            if (c.Advice is not null) body.Children.Add(Plain(c.Advice));
            if (c.Tests.Count > 1 || c.Tests[0] != c.Title) body.Children.Add(Ui.Muted(string.Join("\n", c.Tests.Select(t => "• " + t))));
            if (c.Detail.Length > 0) body.Children.Add(new SelectableTextBlock { Text = c.Detail, FontFamily = Ui.Mono, FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            p.Children.Add(Card(Badge(c.State, 28), body, c.Tests.Count > 1 ? Ui.Muted(L.T("{0} tests", c.Tests.Count)) : null, c.State));
        }
        return p;
    }

    private Expander Group(CheckGroup g, IReadOnlyList<CheckResult> results)
    {
        var lines = new StackPanel { Spacing = 7 };
        foreach (var r in results.Where(r => r.Area == g.Area && (_onlyBad.IsChecked != true || r.State is CheckState.Failed or CheckState.Warning)))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,Auto"), ColumnSpacing = 6 };
            var text = new StackPanel { Children = { new TextBlock { Text = r.Name, FontSize = 13, TextWrapping = TextWrapping.Wrap } } };
            if (r.Detail.Length > 0) text.Children.Add(Ui.Muted(r.Detail));
            Grid.SetColumn(text, 1);
            row.Children.Add(new TextBlock { Text = Mark(r.State), Foreground = Tint(r.State, 1), FontWeight = FontWeight.Bold });
            row.Children.Add(text);
            if (r.Seconds >= 0.05) { var time = Ui.Muted(r.Seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s"); Grid.SetColumn(time, 2); row.Children.Add(time); }
            lines.Children.Add(row);
        }
        int tried = g.Passed + g.Warnings + g.Failed;
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        var name = Bold(g.Area);
        name.VerticalAlignment = VerticalAlignment.Center;
        var count = Ui.Muted((tried > 0 ? $"{g.Passed}/{tried}" : L.T("{0} skipped", g.Skipped)) + (g.Seconds >= 0.5 ? "  ·  " + Time(g.Seconds) : ""));
        count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        Grid.SetColumn(count, 2);
        head.Children.Add(Badge(g.State, 22));
        head.Children.Add(name);
        head.Children.Add(count);
        var e = new Expander { Header = head, Content = lines, IsExpanded = _open.Contains(g.Area), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        // The theme's own expander is a black box: here it is a card like the others.
        if (this.TryFindResource("CardBackground", ActualThemeVariant, out var back))
            foreach (var key in new[] { "ExpanderHeaderBackground", "ExpanderContentBackground" }) e.Resources[key] = back;
        if (this.TryFindResource("CardBorder", ActualThemeVariant, out var line))
            foreach (var key in new[] { "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush" }) e.Resources[key] = line;
        e.PropertyChanged += (_, a) =>
        {
            if (a.Property != Expander.IsExpandedProperty) return;
            if (e.IsExpanded) _open.Add(g.Area); else _open.Remove(g.Area);
        };
        return e;
    }

    private async Task SaveAsync()
    {
        if (_host.ReportPath is not { } path) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L.T("Save the report…"), SuggestedFileName = Path.GetFileName(path) });
        if (file?.TryGetLocalPath() is not { } to) return;
        try { File.Copy(path, to, overwrite: true); _status.Text = L.T("Saved: {0}", to); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
        _status.IsVisible = true;
    }
}
