using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.App.Views;

/// <summary>
/// "Does KnA suit this computer?": starts the hardware check and shows its answer in plain words (the web page's check.js).
/// The test goes on when the window is closed; opening it again shows where it is.
/// </summary>
public sealed class HardwareCheckWindow : Window
{
    private readonly HardwareCheckHost _host;
    private readonly StackPanel _answer = new() { Spacing = 10 };
    private readonly StackPanel _lines = new() { Spacing = 3 };
    private readonly TextBlock _step = Ui.Muted(""), _status = Ui.Muted("");
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, Height = 6 };
    private readonly Button _start, _stop, _save;
    private readonly CheckBox _full;
    private readonly Expander _details;
    private bool _wantsFull;

    public HardwareCheckWindow(HardwareCheckHost host)
    {
        _host = host;
        Title = L.T("Does KnA suit this computer?");
        Width = 720; Height = 640; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _start = Ui.Button(L.T("Start the test"), Start, primary: true);
        _stop = Ui.Button(L.T("Stop"), _host.Stop);
        _save = Ui.Button(L.T("Save the report…"), SaveAsync);
        _full = Ui.Check(L.T("Also the technical details for KnA's developers (takes longer)"), false, v => _wantsFull = v);
        _details = new Expander { Header = L.T("Every test"), Content = _lines, HorizontalAlignment = HorizontalAlignment.Stretch };

        var top = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Muted(L.T("KnA makes a few short videos, converts them on this computer and checks the results: a few minutes, longer without a graphics card. Your files and settings are not touched, and nothing is sent: the report stays here, without your name or folders, and you decide whether to share it."), 13),
                _full, Ui.Row(8, _start, _stop, _save), _busy, _step, _status,
            },
        };
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Margin = new Thickness(0, 12, 0, 0), Content = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 12, 0), Children = { _answer, _details } } });
        Content = root;

        _host.Changed += OnChanged;
        Closed += (_, _) => _host.Changed -= OnChanged;
        Render();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Render);

    private void Start()
    {
        _status.Text = "";
        try { _host.Start(_wantsFull); }
        catch (InvalidOperationException ex) { _status.Text = ex.Message; }
    }

    private static (string Mark, IBrush Brush) Mark(CheckState s) => s switch
    {
        CheckState.Ok => ("✓", Brushes.MediumSeaGreen), CheckState.Warning => ("!", Brushes.Orange), CheckState.Failed => ("✕", Brushes.IndianRed), _ => ("–", Brushes.Gray),
    };

    private void Render()
    {
        var s = _host.Status;
        _start.IsVisible = _full.IsEnabled = !s.Running;
        _start.Content = s.Verdict is null ? L.T("Start the test") : L.T("Test again");
        _stop.IsVisible = _busy.IsVisible = _step.IsVisible = s.Running;
        _step.Text = s.Step;
        _save.IsVisible = !s.Running && s.HasReport;
        if (s.Message is not null) _status.Text = s.Message;
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text);

        _answer.Children.Clear();
        if (s.Verdict is { } v)
        {
            _answer.Children.Add(new TextBlock { Text = v.Title, FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
            foreach (var p in v.Points)
            {
                var (mark, brush) = Mark(p.State);
                var icon = new TextBlock { Text = mark, Foreground = brush, FontWeight = FontWeight.Bold, FontSize = 16, Width = 26 };
                var row = new DockPanel();
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                row.Children.Add(new StackPanel
                {
                    Spacing = 2,
                    Children = { new TextBlock { Text = p.Title, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = p.Text, TextWrapping = TextWrapping.Wrap, FontSize = 13 } },
                });
                _answer.Children.Add(Ui.Card(row, 12));
            }
        }
        _details.IsVisible = s.Results.Count > 0;
        _lines.Children.Clear();
        foreach (var r in s.Results)
            _lines.Children.Add(new TextBlock
            {
                Text = $"{Mark(r.State).Mark} {r.Area}: {r.Name}{(r.Detail.Length > 0 ? " — " + r.Detail : "")}", FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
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
