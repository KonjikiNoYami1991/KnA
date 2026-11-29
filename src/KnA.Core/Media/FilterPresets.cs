using System.Globalization;
using KnA.Core.Localization;

namespace KnA.Core.Media;

/// <summary>How much a filter slows the encode down (shown with every preset).</summary>
public enum FilterCost { Free, Light, Moderate, Heavy, VeryHeavy }

/// <summary>
/// A named starting point of a filter: what it does and when to use it, how much it costs in speed, and the values it
/// sets. Only the parameters it names change; the numbers stay editable under "Advanced".
/// </summary>
public sealed record FilterPreset(string Id, string EnglishName, string EnglishDescription, FilterCost Cost, IReadOnlyDictionary<string, string> Values)
{
    public string Name => L.T(EnglishName);
    public string Description => L.T(EnglishDescription);
    public string CostLabel => FilterPresets.Describe(Cost);
}

/// <summary>
/// Presets of the VapourSynth / AviSynth+ catalogue (<see cref="FilterCatalog"/>): quality levels (light / medium /
/// strong) and content types (clean anime, grainy film, old VHS, noisy phone video…), each explained. The values
/// follow each plugin's documentation and the usual community settings; they are starting points, not magic.
/// </summary>
public static class FilterPresets
{
    // Shared names, translated once.
    public const string Light = "Light", Medium = "Medium", Strong = "Strong", Anime = "Clean anime", Film = "Grainy film",
        Vhs = "Old VHS", Phone = "Noisy phone video", Streaming = "Low-bitrate streaming", Dvd = "Soft DVD";

    public static string Describe(FilterCost c) => c switch
    {
        FilterCost.Free => L.T("Speed: almost free"),
        FilterCost.Light => L.T("Speed: light"),
        FilterCost.Moderate => L.T("Speed: moderate"),
        FilterCost.Heavy => L.T("Speed: heavy (the encode is noticeably slower)"),
        _ => L.T("Speed: very heavy (can take longer than the encode itself)"),
    };

    private static string S(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A preset from "name=value" pairs.</summary>
    private static FilterPreset P(string id, string name, string description, FilterCost cost, params (string Key, object Value)[] values) =>
        new(id, name, description, cost, values.ToDictionary(v => v.Key, v => v.Value switch
        {
            double d => S(d),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(v.Value, CultureInfo.InvariantCulture) ?? "",
        }));

    private static FilterCost Up(FilterCost c, int by) => (FilterCost)Math.Clamp((int)c + by, 0, (int)FilterCost.VeryHeavy);

    // ------------------------------------------------------------------ shared lists (same parameters in VS and AVS)

    /// <summary>Non-local means: KNLMeansCL (GPU, <paramref name="cpu"/> = false) or NLMeans on the CPU.</summary>
    private static IReadOnlyList<FilterPreset> NlMeans(bool cpu)
    {
        int c = cpu ? 2 : 0;
        return
        [
            P("light", Light, "Removes the fine noise of a clean digital source and keeps all the detail. For good Blu-ray or web sources that only need a touch.", Up(FilterCost.Light, c),
                ("d", 1), ("a", 2), ("s", 4), ("h", 0.6), ("channels", "Y")),
            P("medium", Medium, "Clear noise reduction that still keeps textures. The general-purpose choice for DVDs and average web videos.", Up(FilterCost.Light, c),
                ("d", 1), ("a", 2), ("s", 4), ("h", 1.2), ("channels", "Y")),
            P("strong", Strong, "Heavy noise reduction, also over more frames: faces and fine textures get smoother. For very noisy sources only.", Up(FilterCost.Moderate, c),
                ("d", 2), ("a", 2), ("s", 4), ("h", 2.5), ("channels", "YUV")),
            P("anime", Anime, "Cleans the flat colour areas of animation without touching the lines. For digital anime with light noise or compression mosquitoes.", Up(FilterCost.Light, c),
                ("d", 1), ("a", 2), ("s", 3), ("h", 0.8), ("channels", "Y")),
            P("film", Film, "Only a light touch on the brightness: the film grain stays, the digital noise on top goes. For films where the grain is part of the look.", Up(FilterCost.Moderate, c),
                ("d", 2), ("a", 2), ("s", 4), ("h", 0.7), ("channels", "Y")),
            P("vhs", Vhs, "Strong on the colour noise and the tape's blotches, wider search. For VHS and Video8 captures.", Up(FilterCost.Moderate, c),
                ("d", 2), ("a", 3), ("s", 4), ("h", 2.0), ("channels", "YUV")),
            P("phone", Phone, "Strong on the grainy, coloured noise of phones in low light; some detail is lost. For indoor and night phone videos.", Up(FilterCost.Light, c),
                ("d", 1), ("a", 2), ("s", 4), ("h", 3.0), ("channels", "YUV")),
            P("chroma", "Colour noise only", "Only the colour planes: removes coloured speckles and leaves the brightness (and so the sharpness) untouched.", Up(FilterCost.Light, c),
                ("d", 1), ("a", 2), ("s", 4), ("h", 1.5), ("channels", "UV")),
        ];
    }

    private static IReadOnlyList<FilterPreset> SmDegrain() =>
    [
        P("light", Light, "Averages a few neighbouring frames along the motion: noise drops, detail stays. Good for clean sources with a little noise.", FilterCost.Heavy,
            ("tr", 1), ("thsad", 200)),
        P("medium", Medium, "The classic SMDegrain setting: clearly cleaner, still natural. For DVDs, TV recordings and average films.", FilterCost.Heavy,
            ("tr", 2), ("thsad", 300)),
        P("strong", Strong, "More frames and a higher threshold: very clean, a little waxy on fast motion. For very noisy sources.", FilterCost.VeryHeavy,
            ("tr", 3), ("thsad", 500)),
        P("anime", Anime, "Temporal cleaning of animation with a low threshold, so moving lines are not smeared.", FilterCost.Heavy,
            ("tr", 2), ("thsad", 200)),
        P("film", Film, "Several frames but a low threshold: the moving grain is calmed without being removed, the look stays filmic.", FilterCost.VeryHeavy,
            ("tr", 3), ("thsad", 250)),
        P("vhs", Vhs, "High threshold over several frames for the dancing noise of tapes. Expect some softness.", FilterCost.VeryHeavy,
            ("tr", 3), ("thsad", 600)),
        P("phone", Phone, "Strong temporal cleaning for low-light phone videos, which move a lot: not too many frames, so motion stays sharp.", FilterCost.Heavy,
            ("tr", 2), ("thsad", 400)),
    ];

    private static IReadOnlyList<FilterPreset> Cas() =>
    [
        P("very-light", "Very light", "Barely visible: brings back the crispness lost in the encode. Safe on any source.", FilterCost.Free, ("sharpness", 0.2)),
        P("light", Light, "A gentle, natural sharpening with almost no halos. A good default for films.", FilterCost.Free, ("sharpness", 0.35)),
        P("medium", Medium, "Clearly sharper, still clean. For slightly soft sources.", FilterCost.Free, ("sharpness", 0.5)),
        P("strong", Strong, "Strong sharpening: noise and grain get stronger too. For really soft sources, after denoising.", FilterCost.Free, ("sharpness", 0.8)),
        P("anime", Anime, "Defines the lines of animation without halos. Put it after the denoiser.", FilterCost.Free, ("sharpness", 0.4)),
        P("upscale", "After upscaling", "Gives back some definition to a picture that was enlarged (e.g. DVD to 1080p).", FilterCost.Free, ("sharpness", 0.6)),
        P("dvd", Dvd, "For the soft picture of DVDs and old TV recordings.", FilterCost.Free, ("sharpness", 0.7)),
    ];

    private static IReadOnlyList<FilterPreset> AWarp() =>
    [
        P("light", Light, "Straightens and thins the lines of animation a little. For anime with slightly blurry or wobbly lines. Never for live action: it bends faces.", FilterCost.Light,
            ("thresh", 128), ("blur", 3), ("depth", 8)),
        P("medium", Medium, "The usual setting for anime: clearly thinner, cleaner lines.", FilterCost.Light,
            ("thresh", 128), ("blur", 2), ("depth", 16)),
        P("strong", Strong, "Strong line thinning: lines can look too thin or broken. For very fat, blurry lines only.", FilterCost.Light,
            ("thresh", 160), ("blur", 2), ("depth", 24)),
        P("upscaled", "Upscaled anime", "Restores thin, crisp lines after a DVD or 720p anime was enlarged.", FilterCost.Light,
            ("thresh", 128), ("blur", 2), ("depth", 20)),
        P("old", "Old cel anime", "For the fat, bleeding lines of 80s–90s anime on tape or DVD.", FilterCost.Light,
            ("thresh", 160), ("blur", 3), ("depth", 32)),
    ];

    private static IReadOnlyList<FilterPreset> Grain() =>
    [
        P("fine", "Fine (hides banding)", "Almost invisible grain that stops gradients from breaking into bands. Use it after debanding, especially in 8-bit output.", FilterCost.Free,
            ("var", 0.5), ("uvar", 0)),
        P("light", "Light film grain", "A light, natural grain: gives back texture to a picture that denoising made too smooth.", FilterCost.Free,
            ("var", 1), ("uvar", 0)),
        P("medium", "Medium film grain", "Visible 35 mm grain. Costs bitrate: the encoder has to keep it.", FilterCost.Free,
            ("var", 2.5), ("uvar", 0.3)),
        P("heavy", "Heavy (16 mm look)", "Strong grain, also in the colours: a stylistic choice. Needs a high bitrate.", FilterCost.Free,
            ("var", 5), ("uvar", 1)),
        P("anime", Anime, "A whisper of grain only in brightness, to keep the gradients of debanded anime smooth.", FilterCost.Free,
            ("var", 0.3), ("uvar", 0)),
    ];

    private static IReadOnlyList<FilterPreset> Crop() =>
    [
        P("pillar-1080", "4:3 in 1920×1080", "Cuts the black bars at the sides of a 4:3 picture inside a 16:9 1080p frame (240 px each side).", FilterCost.Free,
            ("left", 240), ("right", 240), ("top", 0), ("bottom", 0)),
        P("pillar-2160", "4:3 in 3840×2160", "The same for a 4K frame (480 px each side).", FilterCost.Free,
            ("left", 480), ("right", 480), ("top", 0), ("bottom", 0)),
        P("scope-1080", "2.39:1 film in 1080p", "Cuts the bars above and below a CinemaScope film in a 1080p frame (138 px each).", FilterCost.Free,
            ("left", 0), ("right", 0), ("top", 138), ("bottom", 138)),
        P("scope-2160", "2.39:1 film in 2160p", "The same for a 4K frame (276 px each).", FilterCost.Free,
            ("left", 0), ("right", 0), ("top", 276), ("bottom", 276)),
        P("flat-1080", "1.85:1 film in 1080p", "Cuts the thin bars of a 1.85:1 film in a 1080p frame (20 px above, 22 below).", FilterCost.Free,
            ("left", 0), ("right", 0), ("top", 20), ("bottom", 22)),
    ];

    private static IReadOnlyList<FilterPreset> Resize() =>
    [
        P("480p", "480p for phones", "854×480 with Spline36: small files for phones and messaging apps. Check the height for non-16:9 sources.", FilterCost.Free,
            ("kernel", "Spline36"), ("width", 854), ("height", 480)),
        P("720p", "720p", "1280×720 with Spline36: sharp, without ringing. For smaller files of 1080p sources.", FilterCost.Free,
            ("kernel", "Spline36"), ("width", 1280), ("height", 720)),
        P("1080p", "1080p", "1920×1080 with Spline36: 4K sources to Full HD, or DVDs up to Full HD.", FilterCost.Free,
            ("kernel", "Spline36"), ("width", 1920), ("height", 1080)),
        P("1080p-sharp", "1080p, sharper (Lanczos)", "1920×1080 with Lanczos: a little sharper than Spline36, with a little more ringing on hard edges.", FilterCost.Free,
            ("kernel", "Lanczos"), ("width", 1920), ("height", 1080)),
        P("2160p", "2160p upscale", "3840×2160 with Spline64, the cleanest classic kernel for enlarging. For real detail use the AI upscaler instead.", FilterCost.Light,
            ("kernel", "Spline64"), ("width", 3840), ("height", 2160)),
    ];

    private static IReadOnlyList<FilterPreset> Levels() =>
    [
        P("tv-to-pc", "TV range → full range", "Stretches 16–235 to 0–255: for a picture that looks grey and flat because its range was read wrongly.", FilterCost.Free,
            ("min_in", 16), ("max_in", 235), ("gamma", 1), ("min_out", 0), ("max_out", 255)),
        P("pc-to-tv", "Full range → TV range", "Squeezes 0–255 into 16–235: for a picture whose blacks are crushed and whites clipped on TVs.", FilterCost.Free,
            ("min_in", 0), ("max_in", 255), ("gamma", 1), ("min_out", 16), ("max_out", 235)),
        P("brighter", "Brighter shadows", "Gamma 1.15: opens up dark scenes without touching black and white.", FilterCost.Free,
            ("min_in", 16), ("max_in", 235), ("gamma", 1.15), ("min_out", 16), ("max_out", 235)),
        P("darker", "Deeper shadows", "Gamma 0.9: a little more contrast in the dark parts of a washed-out picture.", FilterCost.Free,
            ("min_in", 16), ("max_in", 235), ("gamma", 0.9), ("min_out", 16), ("max_out", 235)),
        P("vhs", Vhs, "Raises the black level and lowers the white of a washed-out tape so it uses the whole range again.", FilterCost.Free,
            ("min_in", 26), ("max_in", 225), ("gamma", 1), ("min_out", 16), ("max_out", 235)),
    ];

    private static IReadOnlyList<FilterPreset> Fps() =>
    [
        P("23976", "23.976 (NTSC film)", "Sets 24000/1001 frames per second without dropping frames. For film content flagged with a wrong rate.", FilterCost.Free, ("num", 24000), ("den", 1001)),
        P("24", "24 (cinema)", "Exactly 24 frames per second: undoes the PAL speed-up of a 25 fps film (4% slower). The audio must be slowed the same way.", FilterCost.Free, ("num", 24), ("den", 1)),
        P("25", "25 (PAL speed-up)", "25 frames per second: plays a 24 fps film 4% faster, as on European TV. The audio must follow.", FilterCost.Free, ("num", 25), ("den", 1)),
        P("2997", "29.97 (NTSC video)", "30000/1001 frames per second, for NTSC video content with a wrong rate.", FilterCost.Free, ("num", 30000), ("den", 1001)),
    ];

    private static readonly Dictionary<string, IReadOnlyList<FilterPreset>> ById = new()
    {
        // ---------------------------------------------------------------- deinterlace / IVTC
        ["vs.qtgmc"] =
        [
            P("double", "Double rate (smooth motion)", "Every field becomes a frame (50 or 59.94 fps): the most fluid motion. For sports, concerts, TV and camcorder video.", FilterCost.VeryHeavy, ("fpsdiv", "1")),
            P("single", "Same rate", "One frame per pair of fields (25 or 29.97 fps): half the frames, smaller files, a little less fluid.", FilterCost.VeryHeavy, ("fpsdiv", "2")),
        ],
        ["avs.qtgmc"] =
        [
            P("archive", "Archive quality", "Preset \"Slower\", double rate: the cleanest result QTGMC gives in a reasonable time. For the final encode of precious tapes and DVDs.", FilterCost.VeryHeavy,
                ("preset", "Slower"), ("fpsdiv", "1")),
            P("balanced", "Balanced", "Preset \"Medium\", double rate: nearly as clean, clearly faster.", FilterCost.Heavy, ("preset", "Medium"), ("fpsdiv", "1")),
            P("fast", "Fast", "Preset \"Faster\": still far better than a simple deinterlacer, for long batches.", FilterCost.Moderate, ("preset", "Faster"), ("fpsdiv", "1")),
            P("single", "Same rate", "Preset \"Slower\" with one frame per pair of fields (25 or 29.97 fps): smaller files, a little less fluid.", FilterCost.VeryHeavy,
                ("preset", "Slower"), ("fpsdiv", "2")),
            P("draft", "Quick test", "Preset \"Ultra Fast\": only to check the result quickly before the real encode.", FilterCost.Light, ("preset", "Ultra Fast"), ("fpsdiv", "1")),
        ],
        ["vs.bwdif"] = Bwdif(),
        ["avs.bwdif"] = Bwdif(),
        ["vs.ivtc"] =
        [
            P("tff", "NTSC film, top field first", "Rebuilds the 23.976 fps film frames of an NTSC DVD or TV recording (most sources are top field first).", FilterCost.Light, ("order", "1")),
            P("bff", "NTSC film, bottom field first", "The same for sources whose field order is bottom first (some DV and capture cards).", FilterCost.Light, ("order", "0")),
        ],
        ["avs.ivtc"] =
        [
            P("tff", "NTSC film, top field first", "Rebuilds the 23.976 fps film frames of an NTSC DVD or TV recording (most sources are top field first).", FilterCost.Light, ("order", "1")),
            P("bff", "NTSC film, bottom field first", "The same for sources whose field order is bottom first (some DV and capture cards).", FilterCost.Light, ("order", "0")),
            P("auto", "From the source", "Lets TFM read the field order from the source.", FilterCost.Light, ("order", "-1")),
        ],

        // ---------------------------------------------------------------- denoise
        ["vs.knlm"] = NlMeans(cpu: false),
        ["avs.knlm"] = NlMeans(cpu: false),
        ["vs.nlmeans"] = NlMeans(cpu: true),
        ["vs.dfttest"] = DftTest(avs: false),
        ["avs.dfttest"] = DftTest(avs: true),
        ["vs.smdegrain"] = SmDegrain(),
        ["avs.smdegrain"] = SmDegrain(),
        ["avs.fft3d"] =
        [
            P("light", Light, "A quick, light cleaning of fine noise.", FilterCost.Light, ("sigma", 1)),
            P("medium", Medium, "The default strength: clearly cleaner, little detail lost.", FilterCost.Light, ("sigma", 2)),
            P("strong", Strong, "Strong cleaning, the picture gets softer. For noisy sources when speed matters.", FilterCost.Light, ("sigma", 4)),
            P("film", Film, "Low strength, so the grain survives.", FilterCost.Light, ("sigma", 1.5)),
            P("vhs", Vhs, "For the noise of tapes, when SMDegrain is too slow.", FilterCost.Light, ("sigma", 3)),
        ],

        // ---------------------------------------------------------------- deband
        ["vs.f3kdb"] = F3kdb(avs: false),
        ["avs.f3kdb"] = F3kdb(avs: true),
        ["vs.placebo"] =
        [
            P("light", Light, "Smooths faint bands in skies and walls, keeps the texture. A safe default.", FilterCost.Light,
                ("iterations", 1), ("threshold", 3), ("radius", 12), ("grain", 4)),
            P("medium", Medium, "libplacebo's default: removes the usual banding of web videos.", FilterCost.Light,
                ("iterations", 1), ("threshold", 4), ("radius", 16), ("grain", 6)),
            P("strong", Strong, "Two passes over a wider area: for heavy banding. Fine texture can get smoothed.", FilterCost.Light,
                ("iterations", 2), ("threshold", 6), ("radius", 20), ("grain", 8)),
            P("anime", Anime, "Two passes, no added grain: the flat gradients of animation become smooth.", FilterCost.Light,
                ("iterations", 2), ("threshold", 4), ("radius", 16), ("grain", 0)),
            P("streaming", Streaming, "Three passes and some grain for the blocky, banded gradients of low-bitrate streams.", FilterCost.Light,
                ("iterations", 3), ("threshold", 6), ("radius", 20), ("grain", 6)),
        ],

        // ---------------------------------------------------------------- sharpen / lines
        ["vs.cas"] = Cas(),
        ["avs.cas"] = Cas(),
        ["vs.lsfmod"] =
        [
            P("light", Light, "Brings out the fine detail a little, with halo control.", FilterCost.Light, ("sstr", 1)),
            P("medium", Medium, "FineSharp's default: clearly more detail.", FilterCost.Light, ("sstr", 2)),
            P("strong", Strong, "Strong detail sharpening: noise gets stronger too. Denoise first.", FilterCost.Light, ("sstr", 3.5)),
            P("dvd", Dvd, "For the soft picture of DVDs, after denoising.", FilterCost.Light, ("sstr", 2.5)),
        ],
        ["avs.lsfmod"] =
        [
            P("light", Light, "Brings out the fine detail a little, with halo control.", FilterCost.Moderate, ("strength", 60)),
            P("medium", Medium, "LSFmod's default: clearly more detail.", FilterCost.Moderate, ("strength", 100)),
            P("strong", Strong, "Strong detail sharpening: noise gets stronger too. Denoise first.", FilterCost.Moderate, ("strength", 180)),
            P("dvd", Dvd, "For the soft picture of DVDs, after denoising.", FilterCost.Moderate, ("strength", 150)),
        ],
        ["vs.awarpsharp"] = AWarp(),
        ["avs.awarpsharp"] = AWarp(),
        ["vs.dehalo"] =
        [
            P("light", Light, "Softens only the bright halos around edges, the most visible ones.", FilterCost.Light,
                ("lowsens", 50), ("highsens", 50), ("darkstr", 0), ("brightstr", 0.6)),
            P("medium", Medium, "The default: removes bright halos completely.", FilterCost.Light,
                ("lowsens", 50), ("highsens", 50), ("darkstr", 0), ("brightstr", 1)),
            P("strong", Strong, "Bright and dark halos, stronger: edges can lose some definition.", FilterCost.Light,
                ("lowsens", 50), ("highsens", 50), ("darkstr", 0.5), ("brightstr", 1.4)),
            P("dvd", "Edge-enhanced DVD", "For DVDs and old TV masters sharpened too much, with white outlines around everything.", FilterCost.Light,
                ("lowsens", 40), ("highsens", 60), ("darkstr", 0.3), ("brightstr", 1.2)),
            P("anime", Anime, "Removes the ringing around the lines of animation, leaves dark lines alone.", FilterCost.Light,
                ("lowsens", 50), ("highsens", 50), ("darkstr", 0), ("brightstr", 0.8)),
        ],
        ["avs.dehalo"] =
        [
            P("light", Light, "Softens only the bright halos around edges, the most visible ones.", FilterCost.Light,
                ("rx", 2), ("ry", 2), ("darkstr", 0), ("brightstr", 0.6)),
            P("medium", Medium, "The default: removes bright and dark halos.", FilterCost.Light,
                ("rx", 2), ("ry", 2), ("darkstr", 1), ("brightstr", 1)),
            P("strong", Strong, "Wider and stronger: edges can lose some definition.", FilterCost.Light,
                ("rx", 2.5), ("ry", 2.5), ("darkstr", 1), ("brightstr", 1.4)),
            P("dvd", "Edge-enhanced DVD", "Wide halos of DVDs and old TV masters sharpened too much.", FilterCost.Light,
                ("rx", 3), ("ry", 3), ("darkstr", 0.5), ("brightstr", 1.2)),
            P("anime", Anime, "Removes the ringing around the lines of animation, leaves dark lines alone.", FilterCost.Light,
                ("rx", 2), ("ry", 2), ("darkstr", 0), ("brightstr", 1)),
        ],

        // ---------------------------------------------------------------- crop / resize / colour
        ["vs.crop"] = Crop(),
        ["avs.crop"] = Crop(),
        ["vs.resize"] = Resize(),
        ["avs.resize"] = Resize(),
        ["vs.depth"] =
        [
            P("filter16", "16-bit for filtering", "Converts to 16 bits before the filters, so denoising and debanding make no new bands. Put it first.", FilterCost.Free, ("format", "YUV420P16")),
            P("out10", "10-bit output", "Converts to 10 bits at the end: smoother gradients, even in H.264/HEVC 10-bit. Put it last.", FilterCost.Free, ("format", "YUV420P10")),
            P("out8", "8-bit output", "8 bits at the end, for players that cannot play 10-bit. Add a little grain before it against banding.", FilterCost.Free, ("format", "YUV420P8")),
            P("444", "4:4:4, 16-bit", "Full-resolution colour for filters that work on the colours (resizing, colour corrections).", FilterCost.Light, ("format", "YUV444P16")),
        ],
        ["avs.depth"] =
        [
            P("filter16", "16-bit for filtering", "Converts to 16 bits before the filters, so denoising and debanding make no new bands. Put it first.", FilterCost.Free, ("bits", "16")),
            P("out10", "10-bit output", "Converts to 10 bits at the end: smoother gradients, even in H.264/HEVC 10-bit. Put it last.", FilterCost.Free, ("bits", "10")),
            P("out8", "8-bit output", "8 bits at the end, for players that cannot play 10-bit. Add a little grain before it against banding.", FilterCost.Free, ("bits", "8")),
        ],
        ["vs.levels"] = Levels(),
        ["avs.levels"] = Levels(),
        ["avs.tweak"] =
        [
            P("neutral", "Neutral", "No change: the starting point to adjust by hand.", FilterCost.Free, ("hue", 0), ("sat", 1), ("bright", 0), ("cont", 1)),
            P("vivid", "More colour", "20% more saturation: livelier colours, skin stays natural.", FilterCost.Free, ("hue", 0), ("sat", 1.2), ("bright", 0), ("cont", 1)),
            P("faded", "Faded film", "Gives back colour and a little contrast to a faded print or an old transfer.", FilterCost.Free, ("hue", 0), ("sat", 1.35), ("bright", 0), ("cont", 1.05)),
            P("bw", "Black and white", "Removes the colour completely.", FilterCost.Free, ("hue", 0), ("sat", 0), ("bright", 0), ("cont", 1)),
            P("vhs", Vhs, "A little more colour and contrast, slightly darker: for washed-out tapes.", FilterCost.Free, ("hue", 0), ("sat", 1.15), ("bright", -4), ("cont", 1.1)),
        ],
        ["vs.grain"] = Grain(),
        ["avs.grain"] = Grain(),
        ["vs.fps"] = Fps(),
        ["avs.fps"] = Fps(),
    };

    private static IReadOnlyList<FilterPreset> Bwdif() =>
    [
        P("tff", "Same rate, top field first", "One frame per pair of fields (25 or 29.97 fps). Most DVDs and TV recordings are top field first.", FilterCost.Free, ("field", "1")),
        P("bff", "Same rate, bottom field first", "The same for bottom-field-first sources (DV camcorders, some capture cards).", FilterCost.Free, ("field", "0")),
        P("double-tff", "Double rate, top field first", "Every field a frame (50 or 59.94 fps): fluid motion for sports, concerts and camcorder video.", FilterCost.Free, ("field", "3")),
        P("double-bff", "Double rate, bottom field first", "Double rate for bottom-field-first sources (DV).", FilterCost.Free, ("field", "2")),
    ];

    private static IReadOnlyList<FilterPreset> DftTest(bool avs)
    {
        // VapourSynth: temporal radius; AviSynth: temporal block size (2 × radius + 1).
        (string, object) T(int radius) => avs ? ("tbsize", 2 * radius + 1) : ("tr", radius);
        return
        [
            P("light", Light, "Only on the current frame, low strength: a fast, gentle cleaning that keeps the detail.", FilterCost.Moderate, ("sigma", 2), T(0)),
            P("medium", Medium, "The usual strength over three frames: smooth and natural.", FilterCost.Moderate, ("sigma", 8), T(1)),
            P("strong", Strong, "High strength over five frames: very clean, detail gets softer.", FilterCost.Heavy, ("sigma", 16), T(2)),
            P("anime", Anime, "Low strength: cleans compression noise in flat areas, keeps lines and gradients.", FilterCost.Moderate, ("sigma", 3), T(1)),
            P("film", Film, "Low strength over three frames: DFTTest is gentle on grain, which stays but calms down.", FilterCost.Moderate, ("sigma", 4), T(1)),
            P("vhs", Vhs, "Strong over five frames for the noise of tapes.", FilterCost.Heavy, ("sigma", 12), T(2)),
            P("phone", Phone, "Fairly strong, few frames, so motion stays sharp: for low-light phone videos.", FilterCost.Moderate, ("sigma", 10), T(1)),
        ];
    }

    private static IReadOnlyList<FilterPreset> F3kdb(bool avs)
    {
        // VapourSynth (vsdeband f3k_deband): thresholds on a doubled scale and a range up to 255; AviSynth neo_f3kdb: range ≤ 31.
        FilterPreset D(string id, string name, string desc, int range, int y, int c, int gy, int gc) => avs
            ? P(id, name, desc, FilterCost.Light, ("range", Math.Min(31, range)), ("y", y / 2), ("cb", c / 2), ("cr", c / 2), ("grainy", gy), ("grainc", gc))
            : P(id, name, desc, FilterCost.Light, ("radius", range), ("thr", y), ("thrc", c), ("grainy", gy), ("grainc", gc));
        return
        [
            D("light", Light, "Smooths faint bands, keeps all the texture. A safe default for most sources.", 12, 64, 48, 0, 0),
            D("medium", Medium, "Removes the usual banding of skies, walls and dark scenes.", 16, 96, 96, 0, 0),
            D("strong", Strong, "Strong debanding with a little grain to hide what remains. Fine texture can get smoothed.", 20, 160, 128, 16, 0),
            D("anime", Anime, "Smooth gradients in animation without blurring the flat colours' edges.", 16, 80, 64, 0, 0),
            D("anime-dark", "Anime, dark gradients", "Wide and strong, with grain: for night scenes and glows of anime full of bands.", 24, 128, 96, 24, 0),
            D("film", Film, "Low thresholds: only the worst bands go, the film grain is not mistaken for banding.", 12, 48, 48, 0, 0),
            D("streaming", Streaming, "Wide, strong and with grain for the blocky gradients of low-bitrate streams and web rips.", 20, 144, 112, 32, 16),
        ];
    }

    // ------------------------------------------------------------------ queries

    /// <summary>The presets of a catalogue filter (empty: none, e.g. the custom line).</summary>
    public static IReadOnlyList<FilterPreset> For(string filterId) => ById.GetValueOrDefault(filterId) ?? [];

    /// <summary>The preset the filter's current values correspond to (null: values set by hand).</summary>
    public static FilterPreset? Match(FrameserverKind kind, FrameserverFilter f)
    {
        if (FilterCatalog.Get(f.Id) is not { } c) return null;
        string Value(string name) =>
            c.Params.FirstOrDefault(p => p.Name == name) is { } p ? FilterCatalog.Format(kind, p, f.Values?.GetValueOrDefault(name)) : "";
        return For(f.Id).FirstOrDefault(pr => pr.Values.All(kv =>
            c.Params.FirstOrDefault(p => p.Name == kv.Key) is { } p && Value(kv.Key) == FilterCatalog.Format(kind, p, kv.Value)));
    }

    /// <summary>The filter with the preset's values (the parameters the preset doesn't name keep theirs).</summary>
    public static FrameserverFilter Apply(FrameserverFilter f, FilterPreset preset)
    {
        var values = new Dictionary<string, string>(f.Values ?? []);
        foreach (var (k, v) in preset.Values) values[k] = v;
        return f with { Values = values };
    }
}
