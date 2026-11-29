using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Tools;

namespace KnA.App.Views;

/// <summary>
/// The FFmpeg filters of the GPU that encodes (scale_cuda, vpp_qsv, denoise_vaapi, libplacebo…): pick one from the
/// list the installed FFmpeg offers for that GPU, set its options (read from "ffmpeg -h filter=…"), order them.
/// Stored as an FFmpeg filter chain in <see cref="VideoFilterSettings.Gpu"/>.
/// </summary>
public sealed class GpuFilterEditor : StackPanel
{
    private readonly List<FilterCall> _chain;
    private readonly Action<string?> _changed;
    private readonly Func<string, CancellationToken, Task<(string Program, IReadOnlyList<ToolOption> Options)>> _load;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly ComboBox _add = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private IReadOnlyList<ToolOption> _available = [];

    public GpuFilterEditor(string? chain, Func<string, CancellationToken, Task<(string Program, IReadOnlyList<ToolOption> Options)>> load, Action<string?> changed)
    {
        _chain = FilterChain.Parse(chain);
        _changed = changed;
        _load = load;
        Spacing = 8;
        _add.PlaceholderText = L.T("Add a GPU filter…");
        _add.SelectionChanged += (_, _) =>
        {
            if (_add.SelectedIndex < 0 || _add.SelectedIndex >= _available.Count) return;
            _chain.Add(new FilterCall(_available[_add.SelectedIndex].Name, []));
            _add.SelectedIndex = -1;
            Emit();
            Render();
        };
        Children.Add(_add);
        Children.Add(_rows);
        Render();
        AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                var (_, list) = await Task.Run(() => _load(KnA.Core.Queue.QueueService.ParameterTools.GpuFilters, CancellationToken.None));
                _available = list;
                _add.Items.Clear();
                foreach (var f in list) _add.Items.Add(new ComboBoxItem { Content = $"{f.Name} — {f.Description}" });
                if (list.Count == 0) _add.PlaceholderText = L.T("This FFmpeg has no filters for this GPU.");
            }
            catch (Exception ex) { _add.PlaceholderText = ex.Message; }
        };
    }

    private void Emit() => _changed(FilterChain.Format(_chain));

    private void Render()
    {
        _rows.Children.Clear();
        if (_chain.Count == 0) { _rows.Children.Add(Ui.Muted(L.T("No GPU filter: the frames go to the encoder as the filters above leave them."))); return; }
        for (int i = 0; i < _chain.Count; i++)
        {
            int idx = i;
            var call = _chain[i];
            var up = new Button { Content = "↑", Classes = { "ghost" } };
            var down = new Button { Content = "↓", Classes = { "ghost" } };
            var rm = new Button { Content = "✕", Classes = { "ghost" } };
            ToolTip.SetTip(rm, L.T("Remove"));
            up.Click += (_, _) => { if (idx > 0) { (_chain[idx - 1], _chain[idx]) = (_chain[idx], _chain[idx - 1]); Emit(); Render(); } };
            down.Click += (_, _) => { if (idx < _chain.Count - 1) { (_chain[idx + 1], _chain[idx]) = (_chain[idx], _chain[idx + 1]); Emit(); Render(); } };
            rm.Click += (_, _) => { _chain.RemoveAt(idx); Emit(); Render(); };
            var head = new DockPanel();
            var tools = Ui.Row(0, up, down, rm);
            DockPanel.SetDock(tools, Dock.Right);
            head.Children.Add(tools);
            head.Children.Add(new TextBlock { Text = $"{idx + 1}. {call.Name}", FontFamily = Ui.Mono, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var pages = new ParamPages(new FilterOptionsModel(call, Emit), ct => _load(KnA.Core.Queue.QueueService.ParameterTools.Filter + call.Name, ct), tabs: false, example: "w=1280:h=720");
            _rows.Children.Add(Ui.Card(new StackPanel
            {
                Spacing = 6,
                Children = { head, new Expander { Header = L.T("Options"), Content = pages, IsExpanded = call.Options.Count == 0, HorizontalAlignment = HorizontalAlignment.Stretch } },
            }, 10));
        }
    }
}

/// <summary>
/// VapourSynth / AviSynth+ like StaxRip, without its clunkiness: the filters come from a catalogue grouped by purpose
/// (deinterlace, denoise, deband, sharpen, resize, colour…), each with a form for its parameters and the plugins it
/// needs; the script is written from the chain and shown read-only. "Write the script by hand" keeps full control.
/// </summary>
public sealed class FrameserverEditor : StackPanel
{
    private FrameserverSettings _fs;
    private readonly Action<FrameserverSettings, bool> _changed;
    private readonly Func<FrameserverSettings, int, bool, CancellationToken, Task<string>>? _preview;
    private string _category = "";

    /// <param name="preview">A frame of the chain before (false) or after (true) the filter at that position, at the editor's playhead.</param>
    public FrameserverEditor(FrameserverSettings fs, Action<FrameserverSettings, bool> changed,
        Func<FrameserverSettings, int, bool, CancellationToken, Task<string>>? preview = null)
    {
        _fs = fs;
        _changed = changed;
        _preview = preview;
        Spacing = 10;
        Render();
    }

    private void Set(FrameserverSettings fs, bool rerender = true)
    {
        _fs = fs;
        _changed(fs, false);
        if (rerender) Render();
    }

    private void Render()
    {
        Children.Clear();
        var fs = _fs;
        var kinds = new[] { (FrameserverKind.None, L.T("None (FFmpeg decodes the file)")), (FrameserverKind.VapourSynth, "VapourSynth"), (FrameserverKind.AviSynth, "AviSynth+") };
        Children.Add(Ui.Field("Frameserver", Ui.Combo(kinds, fs.Kind, k => Set(fs with
        {
            Kind = k, Chain = k == FrameserverKind.None ? null : fs.Kind == k ? fs.Chain : [], Script = fs.Kind == k ? fs.Script : null,
        }))));
        if (fs.Kind == FrameserverKind.None) return;

        bool byHand = fs.Chain is null;
        var mode = Ui.Combo(new[] { (false, L.T("Filters from the list")), (true, L.T("Script written by hand")) }, byHand, hand =>
            Set(hand ? fs with { Chain = null, Script = fs.EffectiveScript } : fs with { Chain = [] }));
        Children.Add(Ui.Columns(
            Ui.Field("Mode", mode),
            Ui.Field("Source filter", Ui.Combo(FilterCatalog.Sources.Select(x => (x.Id, x.Name)), fs.Source ?? "lsmas", v => Set(fs with { Source = v })))));
        if (byHand)
        {
            if (string.IsNullOrWhiteSpace(fs.Script)) _fs = fs = fs with { Script = Frameserver.Templates.FirstOrDefault(t => t.Kind == fs.Kind)?.Body };
            var templates = Frameserver.Templates.Where(t => t.Kind == fs.Kind).ToList();
            Children.Add(Ui.Field("Template", Ui.Combo(new[] { (-1, "—") }.Concat(templates.Select((t, i) => (i, t.Name))), -1,
                i => { if (i >= 0) Set(fs with { Script = templates[i].Body }); })));
            var script = Ui.Text(fs.Script, x => Set(_fs with { Script = x }, false), mono: true, multiline: true);
            script.MinHeight = 220;
            Children.Add(Ui.Field(L.T("Script") + " ({source} = " + L.T("this file") + ")", script));
        }
        else
        {
            var filters = FilterCatalog.For(fs.Kind).ToList();
            var cats = filters.Select(f => f.EnglishCategory).Distinct().ToList();
            if (!cats.Contains(_category)) _category = cats.FirstOrDefault() ?? "";
            var catCombo = Ui.Combo(cats.Select(c => (c, L.T(c))), _category, c => { _category = c; Render(); });
            var inCat = filters.Where(f => f.EnglishCategory == _category).ToList();
            // Filters whose plugin this VapourSynth lacks are listed but can't be picked.
            var add = Ui.Combo(new[] { ("", L.T("Add a filter…"), true) }.Concat(inCat.Select(f => (f.Id,
                    $"{f.Name} — {f.Description}" + (VapourSynthRuntime.Has(f.Plugin) ? "" : " — " + L.T("not available here ({0})", f.Plugin!)), VapourSynthRuntime.Has(f.Plugin)))), "",
                id => { if (id.Length > 0) Set(_fs with { Chain = FilterGuide.Insert(_fs.Chain ?? [], new FrameserverFilter(id)) }); });
            Children.Add(Ui.Columns(Ui.Field("Category", catCombo), Ui.Field("Filter", add)));
            var chain = fs.Chain ?? [];
            if (chain.Count == 0) Children.Add(Ui.Muted(L.T("No filter yet: the script only opens the file. Add filters in the order they should run.")));
            for (int i = 0; i < chain.Count; i++) Children.Add(FilterCard(i, chain[i]));
            // The order is the user's; KnA says when it differs from the usual one and applies that on request.
            if (!FilterGuide.IsRecommended(chain))
            {
                var recommended = FilterGuide.Recommended(chain);
                Children.Add(Ui.Card(new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        Ui.Muted(L.T("Recommended order: {0}", string.Join(" → ", recommended.Select(x => FilterCatalog.Get(x.Id)?.Name ?? x.Id))), 12),
                        Ui.Row(8, Ui.Button(L.T("Apply the recommended order"), () => Set(_fs with { Chain = recommended }))),
                    },
                }, 10));
            }
            else if (chain.Count > 1) Children.Add(Ui.Muted("✓ " + L.T("The filters are in the recommended order. New filters are added where they belong; move them with ↑ ↓ if you prefer."), 11.5));
            var preview = new TextBox { Text = fs.EffectiveScript, IsReadOnly = true, AcceptsReturn = true, FontFamily = Ui.Mono, FontSize = 12, MinHeight = 120 };
            Children.Add(new Expander { Header = L.T("Script written from the list"), Content = preview, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        Children.Add(Ui.Toggle(L.T("Use the audio produced by the script"), fs.AudioFromScript, x => Set(_fs with { AudioFromScript = x })));
        Children.Add(Ui.Muted(L.T("VapourSynth: video = output 0, audio = output 1 (vspipe). AviSynth: AudioDub in the script. Decoding happens in the script, without hardware acceleration.")));
    }

    private Control FilterCard(int idx, FrameserverFilter f)
    {
        var c = FilterCatalog.Get(f.Id);
        var chain = _fs.Chain!;
        void Replace(FrameserverFilter nf, bool rerender) { var l = _fs.Chain!.ToList(); l[idx] = nf; Set(_fs with { Chain = l }, rerender); }
        var up = new Button { Content = "↑", Classes = { "ghost" } };
        var down = new Button { Content = "↓", Classes = { "ghost" } };
        var rm = new Button { Content = "✕", Classes = { "ghost" } };
        ToolTip.SetTip(rm, L.T("Remove"));
        up.Click += (_, _) => { if (idx > 0) { var l = chain.ToList(); (l[idx - 1], l[idx]) = (l[idx], l[idx - 1]); Set(_fs with { Chain = l }); } };
        down.Click += (_, _) => { if (idx < chain.Count - 1) { var l = chain.ToList(); (l[idx + 1], l[idx]) = (l[idx], l[idx + 1]); Set(_fs with { Chain = l }); } };
        rm.Click += (_, _) => { var l = chain.ToList(); l.RemoveAt(idx); Set(_fs with { Chain = l }); };
        var head = new DockPanel();
        var tools = Ui.Row(0, up, down, rm);
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(tools);
        head.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = $"{idx + 1}. {c?.Name ?? f.Id}", FontWeight = FontWeight.SemiBold },
                Ui.Muted(c is null ? L.T("Unknown filter: left out of the script.") : c.Description + (c.Requires.Length > 0 && c.Requires != "core" ? " · " + L.T("Needs: {0}", c.Requires) : ""), 11.5),
            },
        });
        var box = new StackPanel { Spacing = 8, Children = { head } };
        if (c is not null && FilterGuide.About(c.Id) is { } about)
            box.Children.Add(new Expander { Header = L.T("What it does"), Content = Ui.Muted(about, 12), HorizontalAlignment = HorizontalAlignment.Stretch });
        foreach (var advice in FilterGuide.Advice(chain).Where(a => a.Index == idx))
            box.Children.Add(Ui.Note("⚠ " + advice.Text));
        // Presets first: a named, explained starting point; the numbers are under "Advanced".
        var presets = c is null ? [] : FilterPresets.For(c.Id);
        if (presets.Count > 0)
        {
            var current = FilterPresets.Match(_fs.Kind, f);
            var combo = Ui.Combo(new[] { ("", L.T("Custom (values set by hand)"), false) }.Concat(presets.Select(p => (p.Id, p.Name, true))), current?.Id ?? "",
                id => { if (presets.FirstOrDefault(p => p.Id == id) is { } pr) Replace(FilterPresets.Apply(_fs.Chain![idx], pr), true); });
            box.Children.Add(Ui.Field("Preset", combo));
            box.Children.Add(current is null ? Ui.Muted(L.T("Values set by hand: pick a preset to start again from a known point."), 11.5)
                : new StackPanel { Spacing = 2, Children = { Ui.Muted(current.Description, 12), Ui.Muted(current.CostLabel, 11.5) } });
        }
        if (_preview is not null && c is not null)
        {
            // The chain as it is when the button is pressed (numbers may have changed since the card was drawn).
            box.Children.Add(new BeforeAfterView((after, ct) => _preview(_fs, idx, after, ct)));
        }
        if (c is not null && c.Params.Count > 0)
        {
            var fields = new List<Control>();
            foreach (var p in c.Params)
            {
                var cur = f.Values?.GetValueOrDefault(p.Name) ?? p.Default;
                void SetValue(string v, bool rerender = false)
                {
                    var now = _fs.Chain![idx];
                    var values = new Dictionary<string, string>(now.Values ?? []) { [p.Name] = v };
                    Replace(now with { Values = values }, rerender);
                }
                fields.Add(Ui.Field(p.Label, FilterControls.Input(p, cur, v => SetValue(v)), FilterGuide.Help(p)));
            }
            var numbers = new StackPanel { Spacing = 8 };
            for (int i = 0; i < fields.Count; i += 3) numbers.Children.Add(Ui.Columns([.. fields.Skip(i).Take(3)]));
            if (presets.Count == 0) box.Children.Add(numbers);
            else box.Children.Add(new Expander { Header = L.T("Advanced: the numbers"), Content = numbers, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        return Ui.Card(box, 10);
    }
}

/// <summary>
/// One frame before and after a filter, side by side, at the editor's playhead: to choose a preset by looking.
/// Rendered on request (a filter can be slow), again after each change.
/// </summary>
public sealed class BeforeAfterView : StackPanel
{
    private readonly Func<bool, CancellationToken, Task<string>> _render;
    private readonly Image _before = new() { Stretch = Stretch.Uniform, MaxHeight = 260 };
    private readonly Image _after = new() { Stretch = Stretch.Uniform, MaxHeight = 260 };
    private readonly TextBlock _status = Ui.Muted("", 11.5);
    private readonly Grid _pictures;
    private CancellationTokenSource? _cts;

    public BeforeAfterView(Func<bool, CancellationToken, Task<string>> render)
    {
        _render = render;
        Spacing = 6;
        _pictures = Ui.Columns(Captioned(L.T("Before"), _before), Captioned(L.T("After"), _after));
        _pictures.IsVisible = false;
        var show = Ui.Button(L.T("Before / after"), ShowAsync);
        ToolTip.SetTip(show, L.T("A frame at the playhead without and with this filter."));
        Children.Add(Ui.Row(8, show, _status));
        Children.Add(_pictures);
        DetachedFromVisualTree += (_, _) => _cts?.Cancel();
    }

    private static Control Captioned(string caption, Image img) =>
        new StackPanel { Spacing = 2, Children = { Ui.Muted(caption, 11.5), new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = img } } };

    private async Task ShowAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _status.Text = L.T("Rendering…");
        try
        {
            var before = Task.Run(() => _render(false, cts.Token), cts.Token);
            var after = Task.Run(() => _render(true, cts.Token), cts.Token);
            var paths = await Task.WhenAll(before, after);
            if (cts.IsCancellationRequested) return;
            _before.Source = Open(paths[0]);
            _after.Source = Open(paths[1]);
            _pictures.IsVisible = true;
            _status.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!cts.IsCancellationRequested) _status.Text = "✕ " + ex.Message; }
    }

    private static Avalonia.Media.Imaging.Bitmap Open(string path)
    {
        using var fs = File.OpenRead(path);
        return new Avalonia.Media.Imaging.Bitmap(fs);
    }
}

/// <summary>
/// Presets of the GPU encoder's own filters (--vpp-*): pick a filter and an explained preset, change the preset of the
/// ones already there, compare before and after. The options stay editable below (the parameter pages).
/// </summary>
public sealed class VppPresetPanel : StackPanel
{
    private string? _line;
    private readonly Action<string?, bool> _changed;
    private bool _dirty;
    private readonly Func<string?, int, bool, CancellationToken, Task<string>>? _preview;
    private IReadOnlyList<VppFilter> _available = VppPresets.All;
    private string _pick = "";
    private readonly EncoderBackend? _backend;

    /// <param name="changed">The new line; true when the editor should redraw (a filter added, removed or given a preset).</param>
    public VppPresetPanel(string? commandLine, Func<CancellationToken, Task<IReadOnlyList<ToolOption>>> options, Action<string?, bool> changed,
        Func<string?, int, bool, CancellationToken, Task<string>>? preview = null, EncoderBackend? backend = null)
    {
        _backend = backend;
        _line = commandLine;
        _changed = changed;
        _preview = preview;
        Spacing = 8;
        Render();
        // Numbers changed one by one are saved at once; the rest of the editor follows when the focus leaves the panel.
        LostFocus += (_, _) => { if (_dirty && !IsKeyboardFocusWithin) { _dirty = false; _changed(_line, true); } };
        AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                var list = await Task.Run(() => options(CancellationToken.None));
                _available = VppPresets.Available(list);
                Render();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        };
    }

    private void Set(string? line, bool redraw = true)
    {
        _line = line;
        if (!redraw) _dirty = true;
        _changed(line, redraw);
    }

    private void Render()
    {
        Children.Clear();
        Children.Add(Ui.Label("Presets of the GPU filters"));
        var filters = _available.Where(f => VppPresets.InUse(_line).All(u => u.Filter.Option != f.Option)).ToList();
        if (!filters.Any(f => f.Option == _pick)) _pick = filters.FirstOrDefault()?.Option ?? "";
        if (filters.Count > 0)
        {
            var which = Ui.Combo(filters.Select(f => (f.Option, $"{f.Name} — {f.Category}: {f.Description}")), _pick, o => { _pick = o; Render(); });
            var chosen = VppPresets.Get(_pick)!;
            var preset = Ui.Combo(new[] { ("", L.T("Add with a preset…")) }.Concat(chosen.Presets.Select(p => (p.Id, $"{p.Name} · {p.CostLabel}"))), "",
                id => { if (chosen.Presets.FirstOrDefault(p => p.Id == id) is { } pr) { Set(VppPresets.Set(_line, chosen.Option, pr.Value)); Render(); } });
            Children.Add(Ui.Columns(Ui.Field("GPU filter", which), Ui.Field("Preset", preset)));
        }
        if (VppPresets.InUse(_line).Count > 1)
            Children.Add(Ui.Muted(L.T("The encoder applies its GPU filters in its own fixed order, whatever the order they are written in."), 11.5));
        var pairs = KnA.Core.Tools.ToolHelp.Parse(_line);
        for (int i = 0; i < pairs.Count; i++)
        {
            if (VppPresets.Get(pairs[i].Option) is not { } f) continue;
            int index = i;
            var current = VppPresets.Match(f.Option, pairs[i].Value);
            var rm = new Button { Content = "✕", Classes = { "ghost" } };
            ToolTip.SetTip(rm, L.T("Remove"));
            rm.Click += (_, _) => { Set(VppPresets.Set(_line, f.Option, null)); Render(); };
            var head = new DockPanel();
            DockPanel.SetDock(rm, Dock.Right);
            head.Children.Add(rm);
            head.Children.Add(new TextBlock { Text = $"{f.Name} ({f.Option})", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var card = new StackPanel { Spacing = 6, Children = { head } };
            card.Children.Add(Ui.Combo(new[] { ("", L.T("Custom (values set by hand)"), false) }.Concat(f.Presets.Select(p => (p.Id, p.Name, true))), current?.Id ?? "",
                id => { if (f.Presets.FirstOrDefault(p => p.Id == id) is { } pr) { Set(VppPresets.Set(_line, f.Option, pr.Value)); Render(); } }));
            card.Children.Add(current is null ? Ui.Muted(L.T("Values set by hand: pick a preset to start again from a known point."), 11.5)
                : new StackPanel { Spacing = 2, Children = { Ui.Muted(current.Description, 12), Ui.Muted(current.CostLabel, 11.5) } });
            if (VppPresets.About(f.Option) is { } about)
                card.Children.Insert(1, new Expander { Header = L.T("What it does"), Content = Ui.Muted(about, 12), HorizontalAlignment = HorizontalAlignment.Stretch });
            if (VppPresets.Params(f.Option, _backend) is { Count: > 0 } ps)
            {
                var value = pairs[i].Value;
                var fields = ps.Select(p => Ui.Field(p.Label, FilterControls.Input(p, VppPresets.ControlValue(p, VppPresets.ValueOf(value, p.Name)),
                    v => Set(VppPresets.Set(_line, f.Option, VppPresets.WithParam(VppPresets.InUse(_line).First(u => u.Filter.Option == f.Option).Value, p.Name, VppPresets.FlagValue(p, v))), redraw: false)),
                    p.Help)).ToList();
                var numbers = new StackPanel { Spacing = 8 };
                for (int k = 0; k < fields.Count; k += 3) numbers.Children.Add(Ui.Columns([.. fields.Skip(k).Take(3)]));
                numbers.Children.Add(Ui.Muted(L.T("A value left alone is not written: the encoder uses its own default."), 11));
                card.Children.Add(new Expander { Header = L.T("Advanced: the numbers"), Content = numbers, HorizontalAlignment = HorizontalAlignment.Stretch });
            }
            if (_preview is not null)
            {
                card.Children.Add(new BeforeAfterView((after, ct) => _preview(_line, index, after, ct)));
            }
            Children.Add(Ui.Card(card, 10));
        }
    }
}

/// <summary>Shared pieces of the filter editors.</summary>
public static class FilterControls
{
    /// <summary>The control of one parameter: a switch, a list or a number with buttons (typing stays possible, never needed).</summary>
    public static Control Input(FilterParam p, string cur, Action<string> set)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double Num(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, inv, out var v) ? v : 0;
        double range = p.Max - p.Min;
        return p.Type switch
        {
            FilterParamType.Bool => Ui.Check("", cur.Equals("true", StringComparison.OrdinalIgnoreCase), v => set(v ? "true" : "false")),
            FilterParamType.Choice => Ui.Combo((p.Choices ?? []).Select(x => (x, x)), cur, set),
            FilterParamType.Int => Ui.Number(Num(cur), p.Min, p.Max, 1, v => set(((long)v).ToString(inv)), "0"),
            FilterParamType.Float => Ui.Number(Num(cur), p.Min, p.Max, range > 20 ? 1 : range > 2 ? 0.05 : range > 0.5 ? 0.01 : 0.001,
                v => set(v.ToString("0.###", inv)), "0.###"),
            _ => Ui.Text(cur, set, mono: true),
        };
    }

}
