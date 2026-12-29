using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.Views;
using KnA.Core.Localization;
using KnA.Core.Encoding;
using KnA.Core.Media;

namespace KnA.App.Tests;

/// <summary>The editor's filter presets and before/after comparison (desktop).</summary>
public class FilterPresetUiTests
{
    private static Window Show(Control c)
    {
        var w = new Window { Width = 1100, Height = 900, Content = new ScrollViewer { Content = c } };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    /// <summary>The combo whose items include <paramref name="text"/>.</summary>
    private static ComboBox ComboWith(Control root, string text) =>
        root.GetVisualDescendants().OfType<ComboBox>().First(c => c.Items.OfType<ComboBoxItem>().Any(i => i.Content as string == text));

    private static int IndexOf(ComboBox c, string text) =>
        c.Items.OfType<ComboBoxItem>().Select((i, n) => (i, n)).First(x => x.i.Content as string == text).n;

    [AvaloniaFact]
    public async Task A_catalogue_filter_shows_its_preset_explains_it_and_applies_another()
    {
        FrameserverSettings? last = null;
        var rendered = new System.Collections.Concurrent.ConcurrentBag<(int Index, bool After)>();   // both sides render in parallel
        var fs = new FrameserverSettings { Kind = FrameserverKind.VapourSynth, Chain = [new("vs.knlm")] };
        var editor = new FrameserverEditor(fs, (x, _) => last = x, (_, index, after, _) =>
        {
            rendered.Add((index, after));
            var png = Path.Combine(Path.GetTempPath(), $"kna-ba-{Guid.NewGuid():N}.png");
            // A 1×1 PNG is enough for the view.
            File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            return Task.FromResult(png);
        });
        var w = Show(editor);

        // The catalogue's default values are the "Medium" preset: named, explained, with its speed.
        var medium = FilterPresets.For("vs.knlm").Single(p => p.Id == "medium");
        var combo = ComboWith(editor, medium.Name);
        Assert.Equal(IndexOf(combo, medium.Name), combo.SelectedIndex);
        var texts = editor.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(medium.Description, texts);
        Assert.Contains(medium.CostLabel, texts);
        // The numbers are under "Advanced".
        Assert.Contains(editor.GetVisualDescendants().OfType<Expander>(), e => e.Header as string == L.T("Advanced: the numbers"));

        var strong = FilterPresets.For("vs.knlm").Single(p => p.Id == "strong");
        combo.SelectedIndex = IndexOf(combo, strong.Name);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("2.5", last!.Chain![0].Values!["h"]);
        Assert.Equal("YUV", last.Chain[0].Values!["channels"]);
        Assert.Equal(IndexOf(ComboWith(editor, strong.Name), strong.Name), ComboWith(editor, strong.Name).SelectedIndex);

        // Before / after: both frames of that filter, side by side.
        var button = editor.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == L.T("Before / after"));
        button.Command?.Execute(null);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (editor.GetVisualDescendants().OfType<Image>().Count(i => i.Source is not null) < 2 && sw.ElapsedMilliseconds < 5000)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.Equal(2, editor.GetVisualDescendants().OfType<Image>().Count(i => i.Source is not null));
        Assert.Contains((0, false), rendered);
        Assert.Contains((0, true), rendered);
        if (Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            w.CaptureRenderedFrame()?.Save(Path.Combine(dir, "filter-presets.png"), PngBitmapEncoderOptions.Default);
        }
        w.Close();
    }

    [AvaloniaFact]
    public void Gpu_filter_presets_are_added_recognised_and_changed()
    {
        string? line = "--vpp-deband range=15,thre=15,dither=15";
        var panel = new VppPresetPanel(line, _ => Task.FromResult<IReadOnlyList<KnA.Core.Tools.ToolOption>>([]), (x, _) => line = x);
        var w = Show(panel);

        // The deband already there is recognised as its "Medium" preset.
        var deband = VppPresets.Get("--vpp-deband")!;
        var medium = deband.Presets.Single(p => p.Id == "medium");
        var card = ComboWith(panel, medium.Name);
        Assert.Equal(IndexOf(card, medium.Name), card.SelectedIndex);
        Assert.Contains(medium.Description, panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        // Another preset rewrites only that option.
        var anime = deband.Presets.Single(p => p.Id == "anime");
        card.SelectedIndex = IndexOf(card, anime.Name);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("--vpp-deband range=15,thre=18,dither=8", line);

        // A new filter with a preset (the filters already there are not offered again).
        var which = panel.GetVisualDescendants().OfType<ComboBox>().First();
        Assert.DoesNotContain(which.Items.OfType<ComboBoxItem>(), i => (i.Content as string)!.StartsWith("Deband —"));
        var nl = VppPresets.Get("--vpp-nlmeans")!;
        which.SelectedIndex = which.Items.OfType<ComboBoxItem>().Select((i, n) => (i, n)).First(x => (x.i.Content as string)!.StartsWith("NLMeans")).n;
        Dispatcher.UIThread.RunJobs();
        var add = ComboWith(panel, L.T("Add with a preset…"));
        var film = nl.Presets.Single(p => p.Id == "film");
        add.SelectedIndex = add.Items.OfType<ComboBoxItem>().Select((i, n) => (i, n)).First(x => (x.i.Content as string)!.StartsWith(film.Name + " · ")).n;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("--vpp-deband range=15,thre=18,dither=8 --vpp-nlmeans sigma=0.003,h=0.025", line);
        w.Close();
    }

    [AvaloniaFact]
    public void The_editor_recommends_an_order_and_applies_it_on_request()
    {
        FrameserverSettings? last = null;
        var fs = new FrameserverSettings { Kind = FrameserverKind.VapourSynth, Chain = [new("vs.cas"), new("vs.knlm")] };
        var editor = new FrameserverEditor(fs, (x, _) => last = x);
        var w = Show(editor);

        var texts = editor.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.StartsWith("⚠") && t.Contains("KNLMeansCL"));                 // CAS before the denoiser: why
        Assert.Contains(texts, t => t == L.T("Recommended order: {0}", "KNLMeansCL → CAS"));
        // What each filter does, and what each parameter changes.
        Assert.Contains(editor.GetVisualDescendants().OfType<Expander>(), e => e.Header as string == L.T("What it does"));

        var apply = editor.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == L.T("Apply the recommended order"));
        apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["vs.knlm", "vs.cas"], last!.Chain!.Select(f => f.Id));
        Assert.DoesNotContain(editor.GetVisualDescendants().OfType<Button>(), b => b.Content as string == L.T("Apply the recommended order"));
        w.Close();
    }

    [AvaloniaFact]
    public void A_gpu_filter_parameter_is_set_with_a_control()
    {
        string? line = "--vpp-deband range=15,thre=15,dither=15";
        bool redrawn = false;
        var panel = new VppPresetPanel(line, _ => Task.FromResult<IReadOnlyList<KnA.Core.Tools.ToolOption>>([]), (x, redraw) => { line = x; redrawn |= redraw; });
        var w = Show(panel);
        foreach (var e in panel.GetVisualDescendants().OfType<Expander>().ToList()) e.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(VppPresets.About("--vpp-deband"), panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        // The "Range" number: changed without typing "range=…".
        var range = panel.GetVisualDescendants().OfType<NumericUpDown>().First();
        Assert.Equal(15m, range.Value);
        range.Value = 24;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("--vpp-deband range=24,thre=15,dither=15", line);
        Assert.False(redrawn);        // the panel keeps the focus; the editor redraws when it leaves
        // A switch writes its parameter only when touched.
        var blur = panel.GetVisualDescendants().OfType<CheckBox>().First();
        blur.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("--vpp-deband range=24,thre=15,dither=15,blurfirst", line);   // a flag, as rigaya documents it
        w.Close();
    }
}
