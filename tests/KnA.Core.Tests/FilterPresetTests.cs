using System.Globalization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Queue;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Presets of the catalogue and GPU filters, and the before/after script.</summary>
public sealed class FilterPresetTests
{
    public static TheoryData<string> Filters() => [.. FilterCatalog.All.Select(f => f.Id)];

    [Theory, MemberData(nameof(Filters))]
    public void Every_preset_sets_real_parameters_with_valid_values(string id)
    {
        var c = FilterCatalog.Get(id)!;
        foreach (var p in FilterPresets.For(id))
            foreach (var (k, v) in p.Values)
            {
                var param = Assert.Single(c.Params, x => x.Name == k);
                // Format clamps and checks: a valid value comes out unchanged (numbers compared as numbers).
                var formatted = FilterCatalog.Format(c.Kind, param, v);
                if (param.Type is FilterParamType.Int or FilterParamType.Float)
                    Assert.True(Math.Abs(double.Parse(formatted, CultureInfo.InvariantCulture) - double.Parse(v, CultureInfo.InvariantCulture)) < 1e-9,
                        $"{id}/{p.Id}: {k}={v} is outside {param.Min}…{param.Max}");
                else if (param.Type == FilterParamType.Choice) Assert.Contains(v, param.Choices!);
            }
    }

    [Theory, MemberData(nameof(Filters))]
    public void A_picked_preset_is_recognised_again(string id)
    {
        var c = FilterCatalog.Get(id)!;
        foreach (var p in FilterPresets.For(id))
        {
            var f = FilterPresets.Apply(new FrameserverFilter(id), p);
            Assert.Equal(p.Id, FilterPresets.Match(c.Kind, f)?.Id);
        }
        // Values changed by hand: no preset.
        if (FilterPresets.For(id).FirstOrDefault() is { } first && c.Params.FirstOrDefault(x => x.Type is FilterParamType.Float && first.Values.ContainsKey(x.Name)) is { } num)
        {
            var f = FilterPresets.Apply(new FrameserverFilter(id), first);
            f = f with { Values = new(f.Values!) { [num.Name] = FilterCatalog.Format(c.Kind, num, (num.Min + 0.0173).ToString(CultureInfo.InvariantCulture)) } };
            Assert.Null(FilterPresets.Match(c.Kind, f));
        }
    }

    [Fact]
    public void Denoisers_debanders_and_sharpeners_have_levels_and_content_types()
    {
        foreach (var c in FilterCatalog.All.Where(f => f.EnglishCategory is "Denoise" or "Deband" or "Sharpen / lines"))
        {
            var names = FilterPresets.For(c.Id).Select(p => p.EnglishName).ToList();
            Assert.True(names.Count >= 4, c.Id);
            Assert.Contains(FilterPresets.Light, names);
            Assert.Contains(FilterPresets.Strong, names);
        }
        foreach (var id in new[] { "vs.knlm", "vs.smdegrain", "vs.dfttest", "avs.knlm" })
        {
            var names = FilterPresets.For(id).Select(p => p.EnglishName).ToList();
            Assert.Contains(FilterPresets.Anime, names);
            Assert.Contains(FilterPresets.Film, names);
            Assert.Contains(FilterPresets.Vhs, names);
            Assert.Contains(FilterPresets.Phone, names);
        }
        // Every filter but the custom line has presets.
        Assert.All(FilterCatalog.All.Where(f => !f.Id.EndsWith(".custom")), f => Assert.NotEmpty(FilterPresets.For(f.Id)));
    }

    [Fact]
    public void Every_preset_is_explained_and_translated()
    {
        var all = FilterCatalog.All.SelectMany(f => FilterPresets.For(f.Id).Select(p => (p.EnglishName, p.EnglishDescription)))
            .Concat(VppPresets.All.SelectMany(f => f.Presets.Select(p => (p.EnglishName, p.EnglishDescription))))
            .Concat(VppPresets.All.Select(f => (f.EnglishCategory, f.EnglishDescription)));
        foreach (var (name, description) in all)
        {
            Assert.True(description.Length > 20, name);
            Assert.True(L.ItalianTable.ContainsKey(name), "Italian missing: " + name);
            Assert.True(L.ItalianTable.ContainsKey(description), "Italian missing: " + description);
        }
        foreach (FilterCost cost in Enum.GetValues<FilterCost>()) Assert.StartsWith("Speed", FilterPresets.Describe(cost));
    }

    [Fact]
    public void Gpu_presets_are_recognised_set_and_removed_in_the_command_line()
    {
        foreach (var f in VppPresets.All)
        {
            Assert.StartsWith("--vpp-", f.Option);
            Assert.Equal(f.Presets.Count, f.Presets.Select(p => p.Id).Distinct().Count());
            foreach (var p in f.Presets)
            {
                var line = VppPresets.Set("--vpp-resize spline36", f.Option, p.Value);
                var (filter, value) = Assert.Single(VppPresets.InUse(line));
                Assert.Equal(f.Option, filter.Option);
                Assert.Equal(p.Id, VppPresets.Match(f.Option, value)?.Id);
                Assert.Equal("--vpp-resize spline36", VppPresets.Set(line, f.Option, null));
            }
        }
        // Order and spacing don't matter; an extra parameter makes it a hand-made value.
        Assert.Equal("medium", VppPresets.Match("--vpp-deband", " dither=15, thre=15,range=15")?.Id);
        Assert.Null(VppPresets.Match("--vpp-deband", "range=15,thre=15,dither=15,sample=2"));
    }

    [Fact]
    public void Only_the_filters_the_encoder_lists_are_offered()
    {
        var opts = new List<ToolOption> { new("--vpp-nlmeans", null, "", []), new("--vpp-deband", null, "", []) };
        Assert.Equal(["--vpp-nlmeans", "--vpp-deband"], VppPresets.Available(opts).Select(f => f.Option));
        Assert.Equal(VppPresets.All.Count, VppPresets.Available(null).Count);
    }

    [Fact]
    public void The_before_after_script_stops_at_the_filter_and_outputs_one_frame()
    {
        var fs = new FrameserverSettings
        {
            Kind = FrameserverKind.VapourSynth, Source = "lsmas",
            Chain = [new("vs.bwdif"), new("vs.knlm", new() { ["h"] = "2.5" }), new("vs.cas")],
        };
        var before = PreviewService.FilterPreviewScript(fs, 1, after: false, 0.25);
        var after = PreviewService.FilterPreviewScript(fs, 1, after: true, 0.25);
        Assert.Contains("Bwdif", before);
        Assert.DoesNotContain("KNLMeansCL", before);
        Assert.Contains("h=2.5", after);
        Assert.DoesNotContain("CAS", after);
        Assert.Contains("clip = clip[min(len(clip) - 1, int(len(clip) * 0.25))]\nclip.set_output(0)", after);

        var avs = PreviewService.FilterPreviewScript(fs with { Kind = FrameserverKind.AviSynth, Chain = [new("avs.fft3d"), new("avs.cas")] }, 0, after: true, 0.5);
        Assert.Contains("FFT3DFilter", avs);
        Assert.DoesNotContain("CAS", avs);
        Assert.EndsWith("Trim(Int(FrameCount() * 0.5), -1)\n", avs);
    }
}
