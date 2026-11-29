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

    // ------------------------------------------------------------------ the guide: explanations and order

    [Fact]
    public void Every_filter_and_parameter_is_explained_and_translated()
    {
        foreach (var c in FilterCatalog.All)
        {
            Assert.NotNull(FilterGuide.About(c.Id));
            Assert.All(c.Params, p => Assert.False(string.IsNullOrWhiteSpace(FilterGuide.Help(p)), $"{c.Id}.{p.Name} has no help"));
        }
        foreach (var f in VppPresets.All)
        {
            Assert.NotNull(VppPresets.About(f.Option));
            Assert.NotEmpty(VppPresets.Params(f.Option));
        }
        foreach (var text in FilterGuide.Texts().Concat(VppPresets.Texts()).Where(x => x.Length > 0))
            Assert.True(L.ItalianTable.ContainsKey(text), "Italian missing: " + text);
    }

    [Fact]
    public void Gpu_presets_only_use_known_parameters_within_their_range()
    {
        foreach (var f in VppPresets.All)
        {
            var ps = VppPresets.Params(f.Option);
            foreach (var preset in f.Presets)
                foreach (var pair in preset.Value.Split(','))
                {
                    // A flag (deband's blurfirst) has no value: present = on.
                    var (k, v) = (pair.Split('=')[0], pair.Contains('=') ? pair.Split('=')[1] : "true");
                    var p = Assert.Single(ps, x => x.Name == k);
                    if (p.Type is FilterParamType.Int or FilterParamType.Float)
                    {
                        var n = double.Parse(v, CultureInfo.InvariantCulture);
                        Assert.True(n >= p.Min && n <= p.Max, $"{f.Option} {preset.Id}: {k}={v} outside {p.Min}…{p.Max}");
                    }
                    else if (p.Type == FilterParamType.Choice) Assert.Contains(v, p.Choices!);
                    else if (p.Type == FilterParamType.Bool) Assert.Contains(v, new[] { "true", "false" });
                }
        }
    }

    [Fact]
    public void A_gpu_parameter_is_set_changed_and_removed_in_place()
    {
        Assert.Equal("range=20,thre=15,dither=15", VppPresets.WithParam("range=15,thre=15,dither=15", "range", "20"));
        Assert.Equal("range=15,thre=15,dither=15,blurfirst=true", VppPresets.WithParam("range=15,thre=15,dither=15", "blurfirst", "true"));
        Assert.Equal("range=15,dither=15", VppPresets.WithParam("range=15,thre=15,dither=15", "thre", null));
        Assert.Equal("sigma=1", VppPresets.WithParam(null, "sigma", "1"));
        // deband's switches are flags in rigaya's syntax: written bare when on, left out when off.
        var blur = Assert.Single(VppPresets.Params("--vpp-deband"), p => p.Name == "blurfirst");
        Assert.Equal("range=15,blurfirst", VppPresets.WithParam("range=15", "blurfirst", VppPresets.FlagValue(blur, "true")));
        Assert.Equal("range=15", VppPresets.WithParam("range=15,blurfirst", "blurfirst", VppPresets.FlagValue(blur, "false")));
        Assert.Equal("true", VppPresets.ControlValue(blur, VppPresets.ValueOf("range=15,blurfirst", "blurfirst")));
        Assert.Equal("false", VppPresets.ControlValue(blur, VppPresets.ValueOf("range=15", "blurfirst")));
        Assert.Equal("15", VppPresets.ValueOf("range=15, thre=15", "thre"));
        Assert.Null(VppPresets.ValueOf("range=15", "dither"));
    }

    private static FrameserverFilter F(string id, Dictionary<string, string>? v = null) => new(id, v);

    [Fact]
    public void The_recommended_order_follows_the_classic_chain_and_says_why()
    {
        var chain = new List<FrameserverFilter>
        {
            F("vs.cas"), F("vs.knlm"), F("vs.custom"), F("vs.grain"), F("vs.depth", new() { ["format"] = "YUV420P10" }),
            F("vs.resize"), F("vs.bwdif"), F("vs.depth", new() { ["format"] = "YUV420P16" }), F("vs.f3kdb"),
        };
        var order = FilterGuide.Recommended(chain).Select(f => f.Id + (f.Values?.GetValueOrDefault("format") is { } x ? ":" + x : "")).ToList();
        // Field → 16-bit → noise (with the custom line that followed it) → resize → deband → sharpen → grain → output depth.
        Assert.Equal(["vs.bwdif", "vs.depth:YUV420P16", "vs.knlm", "vs.custom", "vs.resize", "vs.f3kdb", "vs.cas", "vs.grain", "vs.depth:YUV420P10"], order);
        Assert.False(FilterGuide.IsRecommended(chain));
        Assert.True(FilterGuide.IsRecommended(FilterGuide.Recommended(chain)));

        // CAS first: told that it usually follows the denoiser, and why.
        var advice = FilterGuide.Advice(chain);
        var first = Assert.Single(advice, a => a.Index == 0);
        Assert.Contains("KNLMeansCL", first.Text);
        Assert.Empty(FilterGuide.Advice(FilterGuide.Recommended(chain)));
    }

    [Fact]
    public void A_new_filter_is_added_where_it_belongs()
    {
        var chain = new List<FrameserverFilter> { F("vs.bwdif"), F("vs.resize"), F("vs.cas") };
        Assert.Equal(["vs.bwdif", "vs.knlm", "vs.resize", "vs.cas"], FilterGuide.Insert(chain, F("vs.knlm")).Select(f => f.Id));
        Assert.Equal(["vs.bwdif", "vs.resize", "vs.cas", "vs.grain"], FilterGuide.Insert(chain, F("vs.grain")).Select(f => f.Id));
        Assert.Equal(["vs.bwdif", "vs.resize", "vs.cas", "vs.custom"], FilterGuide.Insert(chain, F("vs.custom")).Select(f => f.Id));
        // A chain the user put in another order is not rearranged: only the new filter is placed.
        var mine = new List<FrameserverFilter> { F("vs.cas"), F("vs.knlm") };
        Assert.Equal(["vs.bwdif", "vs.cas", "vs.knlm"], FilterGuide.Insert(mine, F("vs.bwdif")).Select(f => f.Id));
    }

    [Fact]
    public void Vceencc_nnedi_offers_only_the_fields_its_documentation_lists()
    {
        var amf = Assert.Single(VppPresets.Params("--vpp-nnedi", KnA.Core.Encoding.EncoderBackend.Amf), p => p.Name == "field");
        Assert.Equal(["auto", "top", "bottom"], amf.Choices!);
        var nv = Assert.Single(VppPresets.Params("--vpp-nnedi", KnA.Core.Encoding.EncoderBackend.Nvenc), p => p.Name == "field");
        Assert.Contains("bob", nv.Choices!);
        // The presets use field=auto, valid on every GPU.
        Assert.All(VppPresets.Get("--vpp-nnedi")!.Presets, p => Assert.Contains("field=auto", p.Value));
    }
}
