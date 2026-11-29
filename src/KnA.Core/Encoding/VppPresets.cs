using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Tools;

namespace KnA.Core.Encoding;

/// <summary>A GPU filter of NVEncC / QSVEncC / VCEEncC (<c>--vpp-*</c>) with its presets.</summary>
public sealed record VppFilter(string Option, string Name, string EnglishCategory, string EnglishDescription, IReadOnlyList<VppPreset> Presets)
{
    public string Category => L.T(EnglishCategory);
    public string Description => L.T(EnglishDescription);
}

/// <summary>A preset of a GPU filter: its explanation, cost and the option's value ("param=value,…").</summary>
public sealed record VppPreset(string Id, string EnglishName, string EnglishDescription, FilterCost Cost, string Value)
{
    public string Name => L.T(EnglishName);
    public string Description => L.T(EnglishDescription);
    public string CostLabel => FilterPresets.Describe(Cost);
}

/// <summary>
/// Presets of rigaya's GPU filters, the same kind as the catalogue's (<see cref="FilterPresets"/>): quality levels and
/// content types, each explained. Parameter names follow NVEncC / QSVEncC / VCEEncC's option documentation; a filter
/// the installed encoder doesn't list is not offered (<see cref="Available"/>). The values stay editable as options.
/// </summary>
public static class VppPresets
{
    private const string Denoise = "Denoise", Deband = "Deband", Sharp = "Sharpen / lines", Deint = "Deinterlace / IVTC", Colour = "Colour / bit depth";
    private const string L1 = FilterPresets.Light, M = FilterPresets.Medium, S = FilterPresets.Strong, A = FilterPresets.Anime,
        F = FilterPresets.Film, V = FilterPresets.Vhs, Ph = FilterPresets.Phone, St = FilterPresets.Streaming, D = FilterPresets.Dvd;

    private static VppPreset P(string id, string name, string description, FilterCost cost, string value) => new(id, name, description, cost, value);

    public static IReadOnlyList<VppFilter> All { get; } =
    [
        new("--vpp-nlmeans", "NLMeans", Denoise, "Non-local means on the GPU: strong, keeps edges.",
        [
            P("light", L1, "Removes the fine noise of a clean digital source and keeps all the detail.", FilterCost.Light, "sigma=0.003,h=0.03"),
            P("medium", M, "rigaya's default: clear noise reduction that keeps textures. For DVDs and average web videos.", FilterCost.Light, "sigma=0.005,h=0.05"),
            P("strong", S, "Heavy noise reduction with a wider search: faces and textures get smoother. For very noisy sources.", FilterCost.Moderate, "sigma=0.01,h=0.1,search=15"),
            P("anime", A, "Cleans the flat colour areas of animation, leaves the lines alone.", FilterCost.Light, "sigma=0.004,h=0.04"),
            P("film", F, "A light touch: the digital noise goes, the film grain stays.", FilterCost.Light, "sigma=0.003,h=0.025"),
            P("vhs", V, "Strong, wide search for the noise and blotches of tapes.", FilterCost.Moderate, "sigma=0.01,h=0.08,search=15"),
            P("phone", Ph, "Strong on the grainy noise of phones in low light; some detail is lost.", FilterCost.Light, "sigma=0.012,h=0.12"),
        ]),
        new("--vpp-knn", "KNN", Denoise, "K-nearest-neighbour denoiser: fast and simple.",
        [
            P("light", L1, "A gentle, very fast cleaning of light noise.", FilterCost.Free, "radius=2,strength=0.05"),
            P("medium", M, "rigaya's default: a good, fast general-purpose denoiser.", FilterCost.Free, "radius=3,strength=0.08"),
            P("strong", S, "Wider and stronger: noticeably smoother, details get soft.", FilterCost.Light, "radius=4,strength=0.15"),
            P("anime", A, "Light cleaning that keeps the lines of animation sharp.", FilterCost.Free, "radius=3,strength=0.06"),
            P("vhs", V, "Strong with more blending, for tape noise when speed matters.", FilterCost.Light, "radius=4,strength=0.12,lerp=0.3"),
        ]),
        new("--vpp-pmd", "PMD", Denoise, "Perona-Malik diffusion: smooths flat areas, keeps edges. Gentle.",
        [
            P("light", L1, "One pass: removes light noise in flat areas, edges stay crisp.", FilterCost.Free, "apply_count=1,strength=80"),
            P("medium", M, "rigaya's default: two passes, a natural cleaning.", FilterCost.Free, "apply_count=2,strength=100"),
            P("strong", S, "Three passes with a higher threshold: very smooth flat areas.", FilterCost.Light, "apply_count=3,strength=100,threshold=120"),
            P("phone", Ph, "Three passes for the noisy walls and skies of phone videos, edges kept.", FilterCost.Light, "apply_count=3,strength=100"),
        ]),
        new("--vpp-denoise-dct", "Denoise DCT", Denoise, "Frequency (DCT) denoiser on the GPU: smooth and natural, good on grain.",
        [
            P("light", L1, "A gentle frequency cleaning: keeps detail and grain.", FilterCost.Light, "sigma=2"),
            P("medium", M, "rigaya's default: clearly cleaner, natural.", FilterCost.Light, "sigma=4"),
            P("strong", S, "Strong cleaning: very clean, detail gets softer.", FilterCost.Moderate, "sigma=8"),
            P("film", F, "Low strength at the finest step (slower, better): calms the grain without removing it.", FilterCost.Moderate, "sigma=3,step=1"),
            P("vhs", V, "Strong, with bigger blocks for the coarse noise of tapes.", FilterCost.Moderate, "sigma=8,block_size=16"),
        ]),
        new("--vpp-fft3d", "FFT3D", Denoise, "3D frequency denoiser (space and time) on the GPU.",
        [
            P("light", L1, "Light cleaning of fine noise.", FilterCost.Light, "sigma=0.5"),
            P("medium", M, "rigaya's default: clearly cleaner, little detail lost.", FilterCost.Light, "sigma=1"),
            P("strong", S, "Strong cleaning, the picture gets softer.", FilterCost.Moderate, "sigma=2.5"),
            P("film", F, "Low strength and amount, so the grain survives.", FilterCost.Light, "sigma=0.8,amount=0.8"),
            P("vhs", V, "Strong for the noise of tapes.", FilterCost.Moderate, "sigma=2"),
        ]),
        new("--vpp-smooth", "Smooth", Denoise, "Removes block and mosquito noise of compressed sources.",
        [
            P("light", L1, "Softens the compression noise of a decent source.", FilterCost.Free, "quality=3,qp=6"),
            P("medium", M, "rigaya's default: removes the usual blocks and mosquitoes.", FilterCost.Free, "quality=3,qp=12"),
            P("strong", S, "Stronger smoothing: for clearly blocky sources.", FilterCost.Light, "quality=4,qp=20"),
            P("streaming", St, "For the blocks of low-bitrate streams and old web videos.", FilterCost.Light, "quality=4,qp=24"),
        ]),
        new("--vpp-deband", "Deband", Deband, "Removes banding in gradients (the f3kdb algorithm on the GPU).",
        [
            P("light", L1, "Smooths faint bands, keeps all the texture.", FilterCost.Free, "range=12,thre=10,dither=10"),
            P("medium", M, "rigaya's default: removes the usual banding of skies, walls and dark scenes.", FilterCost.Free, "range=15,thre=15,dither=15"),
            P("strong", S, "Strong debanding with more dither: fine texture can get smoothed.", FilterCost.Light, "range=20,thre=24,dither=20"),
            P("anime", A, "Smooth gradients in animation, little dither on the flat colours.", FilterCost.Free, "range=15,thre=18,dither=8"),
            P("anime-dark", "Anime, dark gradients", "Wide and strong, blurred first: for night scenes and glows full of bands.", FilterCost.Light, "range=24,thre=24,dither=20,blurfirst=true"),
            P("film", F, "Low threshold: only the worst bands go, the grain is not mistaken for banding.", FilterCost.Free, "range=10,thre=8,dither=15"),
            P("streaming", St, "Wide and strong, dither changing every frame, for blocky low-bitrate gradients.", FilterCost.Light, "range=20,thre=20,dither=20,rand_each_frame=true"),
        ]),
        new("--vpp-unsharp", "Unsharp", Sharp, "Classic unsharp mask on the GPU.",
        [
            P("light", L1, "A gentle sharpening: brings back the crispness lost in the encode.", FilterCost.Free, "radius=3,weight=0.3"),
            P("medium", M, "rigaya's default: clearly sharper.", FilterCost.Free, "radius=3,weight=0.5"),
            P("strong", S, "Strong sharpening: noise gets stronger too, denoise first.", FilterCost.Free, "radius=4,weight=1"),
            P("upscale", "After upscaling", "Definition back after enlarging, with a threshold that spares flat areas.", FilterCost.Free, "radius=3,weight=0.7,threshold=6"),
            P("dvd", D, "A wider radius for the soft picture of DVDs.", FilterCost.Free, "radius=5,weight=0.6"),
        ]),
        new("--vpp-edgelevel", "Edge level", Sharp, "Sharpens edges only, flat areas stay untouched.",
        [
            P("light", L1, "Slightly crisper edges, nothing else changes.", FilterCost.Free, "strength=3"),
            P("medium", M, "rigaya's default: clearly crisper edges.", FilterCost.Free, "strength=5"),
            P("strong", S, "Strong edges: may look over-processed on live action.", FilterCost.Free, "strength=10"),
            P("anime", A, "Crisper, slightly darker lines for animation.", FilterCost.Free, "strength=6,black=3"),
        ]),
        new("--vpp-warpsharp", "Warpsharp", Sharp, "Thins and straightens lines (animation only: it bends faces).",
        [
            P("light", L1, "Straightens and thins the lines of animation a little.", FilterCost.Light, "threshold=128,blur=3,depth=8"),
            P("medium", M, "rigaya's default: clearly thinner, cleaner lines.", FilterCost.Light, "threshold=128,blur=2,depth=16"),
            P("strong", S, "Strong thinning: lines can look broken. For very fat lines only.", FilterCost.Light, "threshold=160,blur=2,depth=24"),
            P("old", "Old cel anime", "For the fat, bleeding lines of 80s–90s anime on tape or DVD.", FilterCost.Light, "threshold=160,blur=3,depth=32"),
        ]),
        new("--vpp-yadif", "Yadif", Deint, "Simple, fast deinterlacer on the GPU.",
        [
            P("auto", "Same rate", "One frame per pair of fields, field order from the source.", FilterCost.Free, "mode=auto"),
            P("bob", "Double rate", "Every field a frame (50 or 59.94 fps): fluid motion for sports and camcorder video.", FilterCost.Free, "mode=bob"),
        ]),
        new("--vpp-nnedi", "NNEDI", Deint, "Neural-network deinterlacer on the GPU: much cleaner diagonals than yadif.",
        [
            P("fast", "Fast", "Good quality at a small cost: a clear step up from yadif.", FilterCost.Light, "field=auto,nns=32,nsize=32x4,quality=fast"),
            P("quality", "Best quality", "More neurons and a bigger window: the cleanest lines, slower.", FilterCost.Moderate, "field=auto,nns=64,nsize=32x6,quality=slow"),
        ]),
        new("--vpp-afs", "AFS (IVTC)", Deint, "Automatic field shift: inverse telecine and deinterlacing on the GPU.",
        [
            P("anime", A, "For telecined anime: rebuilds the film frames, deinterlaces the rest.", FilterCost.Light, "preset=anime"),
            P("24fps", "Film to 24 fps", "NTSC film back to 23.976 fps (frames dropped where they repeat).", FilterCost.Light, "preset=24fps"),
            P("cinema", "Film, keeps the rate", "Telecined film cleaned while keeping 29.97 fps.", FilterCost.Light, "preset=cinema"),
            P("30fps", "Video, 30 fps", "Real interlaced video deinterlaced at 29.97 fps.", FilterCost.Light, "preset=30fps"),
        ]),
        new("--vpp-tweak", "Tweak", Colour, "Brightness, contrast, gamma, saturation and hue on the GPU.",
        [
            P("vivid", "More colour", "20% more saturation: livelier colours, skin stays natural.", FilterCost.Free, "saturation=1.2"),
            P("faded", "Faded film", "Gives back colour and a little contrast to a faded print or an old transfer.", FilterCost.Free, "saturation=1.35,contrast=1.05"),
            P("bw", "Black and white", "Removes the colour completely.", FilterCost.Free, "saturation=0"),
            P("brighter", "Brighter shadows", "Gamma 1.15: opens up dark scenes.", FilterCost.Free, "gamma=1.15"),
            P("vhs", V, "A little more colour and contrast, slightly darker: for washed-out tapes.", FilterCost.Free, "saturation=1.15,contrast=1.1,brightness=-0.02"),
        ]),
    ];

    public static VppFilter? Get(string option) => All.FirstOrDefault(f => f.Option == option);

    /// <summary>The filters the installed encoder offers (all of them when its option list is not known).</summary>
    public static IReadOnlyList<VppFilter> Available(IReadOnlyList<ToolOption>? options) =>
        options is not { Count: > 0 } ? All : All.Where(f => options.Any(o => o.Name == f.Option)).ToList();

    /// <summary>Normalised "key=value" set of an option value (order and spaces don't matter).</summary>
    private static Dictionary<string, string> Pairs(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2)).Where(p => p[0].Length > 0)
            .GroupBy(p => p[0].ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last().Length > 1 ? g.Last()[1].Trim() : "", StringComparer.OrdinalIgnoreCase);

    /// <summary>The preset an option's value corresponds to (null: set by hand).</summary>
    public static VppPreset? Match(string option, string? value)
    {
        if (Get(option) is not { } f) return null;
        var cur = Pairs(value);
        return f.Presets.FirstOrDefault(p => Pairs(p.Value) is var want && want.Count == cur.Count
            && want.All(kv => cur.TryGetValue(kv.Key, out var v) && Same(v, kv.Value)));
    }

    private static bool Same(string a, string b) =>
        double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
        && double.TryParse(b, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
            ? Math.Abs(x - y) < 1e-9 : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The GPU filter options of a command line with <paramref name="option"/> set to <paramref name="value"/> (null: removed).</summary>
    public static string? Set(string? commandLine, string option, string? value)
    {
        var pairs = ToolHelp.Parse(commandLine);
        int i = pairs.FindIndex(p => p.Option == option);
        if (value is null) { if (i >= 0) pairs.RemoveAt(i); }
        else if (i >= 0) pairs[i] = (option, value);
        else pairs.Add((option, value));
        var text = ToolHelp.Format(pairs);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>The known GPU filters of a command line, in order, with their value.</summary>
    public static IReadOnlyList<(VppFilter Filter, string? Value)> InUse(string? commandLine) =>
        ToolHelp.Parse(commandLine).Where(p => Get(p.Option) is not null).Select(p => (Get(p.Option)!, p.Value)).ToList();
}
