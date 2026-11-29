using KnA.Core.Localization;

namespace KnA.Core.Media;

/// <summary>Where a filter belongs in a chain, with the reason (shown when the chain is in another order).</summary>
public sealed record FilterStage(int Rank, string EnglishName, string EnglishReason)
{
    public string Name => L.T(EnglishName);
    public string Reason => L.T(EnglishReason);
}

/// <summary>A filter of the chain that sits before one it should follow.</summary>
public sealed record OrderAdvice(int Index, int Before, string Text);

/// <summary>
/// The catalogue's little manual: what each filter really does (a few sentences), what each parameter changes, and the
/// order filters usually go in (field → crop → 16-bit → noise → lines → resize → deband → sharpen → colour → grain →
/// output depth), each stage with its reason. It is KnA's recommendation, not a rule from another program: StaxRip
/// documents no order, its new scripts start as Source, Crop, Field, Noise, Resize and then keep the order of the list
/// (its filter profiles group categories alphabetically, for the menus). KnA says why and applies it on request, never
/// by itself.
/// </summary>
public static class FilterGuide
{
    // ------------------------------------------------------------------ order

    private static readonly FilterStage Rate = new(0, "Frame rate", "The frame rate is set first, so the filters after it see the right timing.");
    // StaxRip's default script is Source, Crop, Field, Noise, Resize (VideoScript.GetDefaults): it crops before
    // deinterlacing. KnA deinterlaces first, because a crop of interlaced 4:2:0 video must keep both fields' lines,
    // which an even but not multiple-of-4 vertical crop breaks; after deinterlacing any even crop works (AviSynth+
    // docs, corefilters/crop.rst, "Crop Restrictions": YUV420 height mod-2 progressive, mod-4 interlaced).
    private static readonly FilterStage Field = new(10, "Deinterlace / IVTC", "Deinterlacing comes first: the other filters need whole frames, not two interleaved fields, and a crop after it may use any even numbers (before it, on interlaced 4:2:0 video, only multiples of 4 vertically).");
    private static readonly FilterStage Crop = new(20, "Crop", "Cropping early saves work and keeps the black bars from disturbing the filters (debanding, sharpening, resizing).");
    private static readonly FilterStage DepthIn = new(25, "16-bit for filtering", "Going to 16 bits before the filters keeps them from making new bands; after them it is too late.");
    private static readonly FilterStage Noise = new(30, "Denoise", "Denoising comes before the line, deband and sharpen filters: otherwise they take the noise for detail and make it stronger.");
    private static readonly FilterStage Lines = new(40, "Halos and lines", "Halos and lines are fixed on the cleaned picture, before resizing spreads them.");
    private static readonly FilterStage Resize = new(50, "Resize", "Resizing comes after the cleaning (less noise to scale) and before sharpening and grain, which work at the final size.");
    private static readonly FilterStage Deband = new(55, "Deband", "Debanding works best on the cleaned, resized picture, before grain is added on top.");
    private static readonly FilterStage Sharpen = new(60, "Sharpen", "Sharpening comes after resizing, at the final size, and after denoising, so it sharpens detail and not noise.");
    private static readonly FilterStage Colour = new(70, "Colour", "Colour corrections come late, on the finished picture, so the earlier filters work on the original values.");
    private static readonly FilterStage Grain = new(80, "Grain", "Grain is added last, after debanding and sharpening, so nothing removes or exaggerates it.");
    private static readonly FilterStage DepthOut = new(90, "Output bit depth", "The conversion to the output bit depth comes at the very end, after every filter has worked in high precision.");

    /// <summary>The stage of a catalogue filter (null: the custom line, which stays where it is put).</summary>
    public static FilterStage? Stage(FrameserverFilter f)
    {
        var name = f.Id[(f.Id.IndexOf('.') + 1)..];
        return name switch
        {
            "fps" => Rate,
            "qtgmc" or "bwdif" or "ivtc" => Field,
            "crop" => Crop,
            "depth" => HighDepth(f) ? DepthIn : DepthOut,
            "knlm" or "nlmeans" or "dfttest" or "smdegrain" or "fft3d" => Noise,
            "dehalo" or "awarpsharp" => Lines,
            "resize" => Resize,
            "f3kdb" or "placebo" => Deband,
            "cas" or "lsfmod" => Sharpen,
            "levels" or "tweak" => Colour,
            "grain" => Grain,
            _ => null,
        };
    }

    /// <summary>A bit-depth conversion to 16 bits (for filtering) rather than to the output depth.</summary>
    private static bool HighDepth(FrameserverFilter f)
    {
        var v = f.Values?.GetValueOrDefault("format") ?? f.Values?.GetValueOrDefault("bits")
                ?? FilterCatalog.Get(f.Id)?.Params.FirstOrDefault()?.Default ?? "";
        return v.Contains("16", StringComparison.Ordinal);
    }

    /// <summary>The chain in the recommended order; a custom line keeps following the filter it was after.</summary>
    public static List<FrameserverFilter> Recommended(IReadOnlyList<FrameserverFilter> chain)
    {
        var ranked = new List<(FrameserverFilter F, double Rank, int Pos)>();
        double last = -1;
        for (int i = 0; i < chain.Count; i++)
        {
            // A custom line rides just behind the filter before it.
            double rank = Stage(chain[i])?.Rank ?? last + 0.5;
            if (Stage(chain[i]) is not null) last = rank;
            ranked.Add((chain[i], rank, i));
        }
        return ranked.OrderBy(x => x.Rank).ThenBy(x => x.Pos).Select(x => x.F).ToList();
    }

    /// <summary>A new filter goes where it belongs: before the first filter of a later stage (at the end without a stage).</summary>
    public static List<FrameserverFilter> Insert(IReadOnlyList<FrameserverFilter> chain, FrameserverFilter f)
    {
        var list = chain.ToList();
        if (Stage(f) is not { } stage) { list.Add(f); return list; }
        int at = list.FindIndex(x => Stage(x) is { } s && s.Rank > stage.Rank);
        list.Insert(at < 0 ? list.Count : at, f);
        return list;
    }

    public static bool IsRecommended(IReadOnlyList<FrameserverFilter> chain) =>
        Recommended(chain).Select(f => f).SequenceEqual(chain);

    /// <summary>For each filter placed before one it should follow: which, and why.</summary>
    public static IReadOnlyList<OrderAdvice> Advice(IReadOnlyList<FrameserverFilter> chain)
    {
        var list = new List<OrderAdvice>();
        for (int i = 0; i < chain.Count; i++)
        {
            if (Stage(chain[i]) is not { } si) continue;
            for (int j = i + 1; j < chain.Count; j++)
            {
                if (Stage(chain[j]) is not { } sj || sj.Rank >= si.Rank) continue;
                var name = FilterCatalog.Get(chain[j].Id)?.Name ?? chain[j].Id;
                list.Add(new OrderAdvice(i, j, L.T("Usually after {0}: {1}", name, sj.Reason)));
                break;
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ what each filter does

    private static readonly Dictionary<string, string> Details = new()
    {
        ["qtgmc"] = "Builds whole frames from the two fields of interlaced video by following the motion and comparing several frames, then removes the shimmer that simpler deinterlacers leave. The cleanest result there is, and one of the slowest filters.",
        ["bwdif"] = "Rebuilds the missing lines of each field from the lines around it and the neighbouring fields. Fast and clean enough for most interlaced video; thin diagonal lines can shimmer a little.",
        ["ivtc"] = "Telecined film (24 frames stretched to 30 by repeating fields) is not really interlaced: these filters match the fields back into the original film frames and drop the duplicates. Much better than deinterlacing such sources.",
        ["knlm"] = "Non-local means: for every small patch it looks for similar patches nearby (and in the frames around) and averages them, so noise goes and edges stay. Runs on the GPU through OpenCL.",
        ["nlmeans"] = "The same non-local means as KNLMeansCL, computed on the CPU: same results, slower, for computers without OpenCL.",
        ["dfttest"] = "Moves small blocks of the picture into frequencies, lowers the weak frequencies where noise lives and goes back. Soft and natural, gentle on film grain.",
        ["smdegrain"] = "Follows the motion (MVTools) and averages each block with the same block in the frames around it: the noise, which changes every frame, cancels out, while the picture does not. Very effective, slow.",
        ["fft3d"] = "A frequency denoiser on blocks in space and time: lighter and faster than DFTTest, with a similar look.",
        ["f3kdb"] = "Finds areas where colours change in steps (banding) and blends each pixel with random pixels around it, adding a little dither so the gradient becomes smooth. Edges and textures above the threshold are left alone.",
        ["placebo"] = "libplacebo's debanding on the GPU (Vulkan): several passes of averaging with random samples, then a little grain to keep the gradient smooth.",
        ["cas"] = "AMD's Contrast Adaptive Sharpening: sharpens more where contrast is low and less where it is already high, so it adds detail without halos.",
        ["lsfmod"] = "Strong detail sharpening that limits overshoot around edges, so it brings out fine texture with few halos.",
        ["awarpsharp"] = "Pushes the pixels of each edge towards the centre of the line: lines become thinner and straighter. Made for animation; it bends the shapes of live action.",
        ["dehalo"] = "Finds the bright and dark outlines around edges left by over-sharpening (halos) and replaces them with the smoothed picture, keeping the edge itself.",
        ["crop"] = "Cuts pixels off each side, e.g. black bars. With 4:2:0 video use even numbers. KnA's automatic crop already removes the bars it finds; use this for something different.",
        ["resize"] = "Changes the size of the picture. The kernel decides the look: Spline36/64 sharp and clean, Lanczos sharper with some ringing, Bicubic softer, Bilinear and Point only for special cases.",
        ["depth"] = "Changes how many bits each pixel has. Filtering in 16 bits avoids the rounding that makes new bands; the output depth is what the encoder receives.",
        ["levels"] = "Remaps the brightness: input black and white become output black and white, with a gamma curve in between. For pictures whose range was read wrongly or that are washed out.",
        ["tweak"] = "Simple colour corrections: hue, saturation, brightness and contrast.",
        ["grain"] = "Adds random noise that looks like film grain: hides banding, gives back texture to a picture that was cleaned too much. Grain costs bitrate.",
        ["fps"] = "Changes the frame rate without dropping or repeating frames: the video plays faster or slower. The audio must be changed the same way, or it drifts.",
        ["custom"] = "Any line written as in a script, for a filter the catalogue does not have. It runs where it is placed in the chain.",
    };

    /// <summary>What the filter does, in a few sentences (null when there is nothing more than its one-line description).</summary>
    public static string? About(string filterId) =>
        Details.GetValueOrDefault(filterId[(filterId.IndexOf('.') + 1)..]) is { } d ? L.T(d) : null;

    // ------------------------------------------------------------------ what each parameter changes

    private static readonly Dictionary<string, string> Params = new()
    {
        ["tff"] = "On when the top field comes first (most DVDs and TV). Wrong order makes the motion jerk back and forth.",
        ["preset"] = "Quality against speed: slower presets are cleaner.",
        ["order"] = "Field order: TFF = top field first (most DVDs and TV), BFF = bottom field first (DV camcorders). Wrong order makes the motion jerk.",
        ["d"] = "How many frames before and after are compared (0 = only this frame). More frames clean more, cost more and can blur fast motion.",
        ["a"] = "How far around each patch to look for similar ones. Wider finds more matches, much slower.",
        ["s"] = "Size of the patches compared. Bigger patches are safer on detail, a little slower.",
        ["h"] = "Strength. Low values touch only light noise; high values also smooth texture.",
        ["channels"] = "Which planes are cleaned: Y = brightness (most noise, keeps colours), UV = colour only, YUV = all.",
        ["sigma"] = "Strength: the noise level it expects. Higher removes more noise and more detail.",
        ["tr"] = "Temporal radius: frames before and after that are used. More is cleaner and slower.",
        ["tbsize"] = "Temporal block size: frames used together (odd numbers; 1 = only this frame).",
        ["thsad"] = "How different blocks may be and still be averaged. Higher cleans more but can smear moving detail.",
        ["radius"] = "How far around each pixel it looks. Wider fixes wider bands or blurs more.",
        ["range"] = "How far around each pixel it looks for blending. Wider fixes wider bands.",
        ["thr"] = "Brightness threshold: steps smaller than this are treated as banding and smoothed. Too high smooths real texture.",
        ["thrc"] = "The same threshold for the colours.",
        ["y"] = "Brightness threshold: steps smaller than this are treated as banding and smoothed. Too high smooths real texture.",
        ["cb"] = "Threshold for the blue-difference colour plane.",
        ["cr"] = "Threshold for the red-difference colour plane.",
        ["grainy"] = "Dither added to the brightness after debanding, so the smooth gradient does not band again in the encode.",
        ["grainc"] = "Dither added to the colours after debanding.",
        ["iterations"] = "Passes over the picture: more passes remove stronger banding.",
        ["threshold"] = "Steps smaller than this are treated as banding.",
        ["grain"] = "Grain added after debanding, to keep the gradient smooth in the encode.",
        ["sharpness"] = "0 = none, 1 = maximum. 0.3–0.5 is natural on most sources.",
        ["sstr"] = "Sharpening strength. Above 3 noise and grain become very visible.",
        ["strength"] = "Sharpening strength (100 = default).",
        ["thresh"] = "Edge detection threshold: lower values also move weak edges.",
        ["blur"] = "How much the edge map is smoothed before warping: more blur gives smoother, rounder lines.",
        ["depth"] = "How far pixels are pushed towards the line: more thins the lines more.",
        ["lowsens"] = "Sensitivity on low-contrast edges: lower values treat more halos.",
        ["highsens"] = "Sensitivity on high-contrast edges: higher values treat more halos.",
        ["darkstr"] = "Strength on dark halos (0 = leave them).",
        ["brightstr"] = "Strength on bright halos, the most common ones.",
        ["rx"] = "Horizontal width of the halos to remove, in pixels.",
        ["ry"] = "Vertical width of the halos to remove, in pixels.",
        ["left"] = "Pixels cut from the left.",
        ["right"] = "Pixels cut from the right.",
        ["top"] = "Pixels cut from the top.",
        ["bottom"] = "Pixels cut from the bottom.",
        ["kernel"] = "Resizing method: Spline36/64 sharp and clean, Lanczos sharper with some ringing, Bicubic softer.",
        ["width"] = "New width in pixels (even numbers).",
        ["height"] = "New height in pixels (even numbers). Keep the proportions of the picture.",
        ["format"] = "Pixel format: 16 bits for filtering, 10 or 8 bits for the output.",
        ["bits"] = "Bits per pixel: 16 for filtering, 10 or 8 for the output.",
        ["min_in"] = "The input value that becomes black.",
        ["max_in"] = "The input value that becomes white.",
        ["gamma"] = "Above 1 brightens the mid-tones, below 1 darkens them; black and white stay.",
        ["min_out"] = "The black of the result (16 = TV range, 0 = full range).",
        ["max_out"] = "The white of the result (235 = TV range, 255 = full range).",
        ["hue"] = "Rotates all colours (degrees).",
        ["sat"] = "Saturation: 1 = unchanged, 0 = black and white.",
        ["bright"] = "Added to the brightness (negative = darker).",
        ["cont"] = "Contrast: 1 = unchanged.",
        ["var"] = "Grain in the brightness.",
        ["uvar"] = "Grain in the colours (usually low or 0).",
        ["num"] = "Frames per second as a fraction: the numerator (24000 for 23.976).",
        ["den"] = "The denominator (1001 for 23.976 and 29.97, 1 for whole numbers).",
        ["code"] = "The line(s), written as in a script; clip (VapourSynth) or last (AviSynth) is the picture so far.",
    };

    /// <summary>What a parameter changes: the catalogue's own help, else the guide's.</summary>
    public static string? Help(FilterParam p) => p.Help ?? (Params.GetValueOrDefault(p.Name) is { } h ? L.T(h) : null);

    /// <summary>Every English text of the guide (for the translation check).</summary>
    public static IEnumerable<string> Texts() =>
        Details.Values.Concat(Params.Values)
            .Concat(new[] { Rate, Field, Crop, DepthIn, Noise, Lines, Resize, Deband, Sharpen, Colour, Grain, DepthOut }.SelectMany(s => new[] { s.EnglishName, s.EnglishReason }));
}
