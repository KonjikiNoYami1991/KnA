using System.Globalization;

namespace KnA.Core.Encoding;

/// <summary>Professional codec options (ProRes / DNxHR profile, chroma, bit depth).</summary>
public sealed record ProSettings
{
    public ProResProfile ProRes { get; init; } = ProResProfile.Auto;
    public DnxhrProfile Dnxhr { get; init; } = DnxhrProfile.Auto;
    public ChromaFormat Chroma { get; init; } = ChromaFormat.Auto;
    /// <summary>0 = automatic (codec default / source depth), otherwise 8, 10, 12 or 16.</summary>
    public int BitDepth { get; init; }
}

/// <summary>Request for video encoder arguments.</summary>
public sealed record VideoEncodeRequest(
    VideoCodec Codec,
    EncoderBackend Backend,
    QualityLevel Quality,
    bool TenBit,
    ProfileKind Profile,
    double FrameRate,
    bool Mp4Container)
{
    /// <summary>Exact FFmpeg encoder (one of <see cref="VideoEncoders.Candidates"/>); null = the first candidate.</summary>
    public string? Encoder { get; init; }
    public ProSettings Pro { get; init; } = new();
    /// <summary>Bit depth of the source (lossless codecs keep it when nothing else is asked).</summary>
    public int SourceBitDepth { get; init; } = 8;
}

/// <summary>
/// Knows every FFmpeg encoder KnA can drive: candidates per codec × backend (in order of preference,
/// e.g. AV1 on the CPU = SVT-AV1 → libaom → rav1e), pixel formats and rate-control flags.
/// Which candidate is really used is decided at runtime by <see cref="Tools.HardwareDetector"/>, which
/// test-encodes each one with exactly these arguments (so a custom FFmpeg build with extra encoders,
/// or a missing GPU driver, is handled without guessing).
///
/// Quality scales differ per encoder: x264/x265/SVT-AV1/libvpx use CRF (lower = better), NVENC CQ,
/// QSV ICQ, VA-API/Vulkan QP (lower = better), AMF QVBR (HIGHER = better), VideoToolbox -q:v 0..100 (higher = better).
/// </summary>
public static class VideoEncoders
{
    public static IReadOnlyList<EncoderBackend> AllBackends { get; } = Enum.GetValues<EncoderBackend>();

    /// <summary>The graphics cards' encoders in the order KnA tries them (the processor comes after all of them).</summary>
    public static IReadOnlyList<EncoderBackend> GpuOrder { get; } =
        [EncoderBackend.Nvenc, EncoderBackend.Qsv, EncoderBackend.Amf, EncoderBackend.VideoToolbox, EncoderBackend.Vaapi, EncoderBackend.Vulkan];

    /// <summary>FFmpeg encoders for a codec on a backend, best first; empty when the combination doesn't exist.</summary>
    public static IReadOnlyList<string> Candidates(VideoCodec codec, EncoderBackend backend) => (codec, backend) switch
    {
        (VideoCodec.H264, EncoderBackend.Software) => ["libx264"],
        (VideoCodec.HEVC, EncoderBackend.Software) => ["libx265"],
        (VideoCodec.AV1, EncoderBackend.Software) => ["libsvtav1", "libaom-av1", "librav1e"],
        (VideoCodec.Xvid, EncoderBackend.Software) => ["libxvid", "mpeg4"],
        (VideoCodec.VP9, EncoderBackend.Software) => ["libvpx-vp9"],
        (VideoCodec.VVC, EncoderBackend.Software) => ["libvvenc"],
        (VideoCodec.MPEG2, EncoderBackend.Software) => ["mpeg2video"],
        (VideoCodec.ProRes, EncoderBackend.Software) => ["prores_ks"],
        (VideoCodec.DNxHR, EncoderBackend.Software) => ["dnxhd"],
        (VideoCodec.CineForm, EncoderBackend.Software) => ["cfhd"],
        (VideoCodec.FFV1, EncoderBackend.Software) => ["ffv1"],
        (VideoCodec.UtVideo, EncoderBackend.Software) => ["utvideo"],
        (VideoCodec.FFVHuff, EncoderBackend.Software) => ["ffvhuff"],
        (VideoCodec.JPEG2000, EncoderBackend.Software) => ["libopenjpeg", "jpeg2000"],
        (VideoCodec.Uncompressed, EncoderBackend.Software) => ["v210"],

        (VideoCodec.H264, EncoderBackend.Nvenc) => ["h264_nvenc"],
        (VideoCodec.HEVC, EncoderBackend.Nvenc) => ["hevc_nvenc"],
        (VideoCodec.AV1, EncoderBackend.Nvenc) => ["av1_nvenc"],

        (VideoCodec.H264, EncoderBackend.Qsv) => ["h264_qsv"],
        (VideoCodec.HEVC, EncoderBackend.Qsv) => ["hevc_qsv"],
        (VideoCodec.AV1, EncoderBackend.Qsv) => ["av1_qsv"],
        (VideoCodec.VP9, EncoderBackend.Qsv) => ["vp9_qsv"],
        (VideoCodec.MPEG2, EncoderBackend.Qsv) => ["mpeg2_qsv"],

        (VideoCodec.H264, EncoderBackend.Amf) => ["h264_amf"],
        (VideoCodec.HEVC, EncoderBackend.Amf) => ["hevc_amf"],
        (VideoCodec.AV1, EncoderBackend.Amf) => ["av1_amf"],

        // Apple Silicon (up to M4) decodes AV1 in hardware but has no AV1 hardware encoder.
        (VideoCodec.H264, EncoderBackend.VideoToolbox) => ["h264_videotoolbox"],
        (VideoCodec.HEVC, EncoderBackend.VideoToolbox) => ["hevc_videotoolbox"],
        (VideoCodec.ProRes, EncoderBackend.VideoToolbox) => ["prores_videotoolbox"],

        (VideoCodec.H264, EncoderBackend.Vaapi) => ["h264_vaapi"],
        (VideoCodec.HEVC, EncoderBackend.Vaapi) => ["hevc_vaapi"],
        (VideoCodec.AV1, EncoderBackend.Vaapi) => ["av1_vaapi"],
        (VideoCodec.VP9, EncoderBackend.Vaapi) => ["vp9_vaapi"],
        (VideoCodec.MPEG2, EncoderBackend.Vaapi) => ["mpeg2_vaapi"],

        (VideoCodec.H264, EncoderBackend.Vulkan) => ["h264_vulkan"],
        (VideoCodec.HEVC, EncoderBackend.Vulkan) => ["hevc_vulkan"],
        (VideoCodec.AV1, EncoderBackend.Vulkan) => ["av1_vulkan"],
        (VideoCodec.FFV1, EncoderBackend.Vulkan) => ["ffv1_vulkan"],
        (VideoCodec.ProRes, EncoderBackend.Vulkan) => ["prores_vulkan"],
        _ => [],
    };

    /// <summary>Preferred FFmpeg encoder name, or null when the combination doesn't exist.</summary>
    public static string? EncoderName(VideoCodec codec, EncoderBackend backend) => Candidates(codec, backend).FirstOrDefault();

    /// <summary>Backends that have at least one encoder for the codec.</summary>
    public static IEnumerable<EncoderBackend> BackendsFor(VideoCodec codec) => AllBackends.Where(b => Candidates(codec, b).Count > 0);

    /// <summary>Whether a "10-bit" variant is offered (professional codecs decide their depth themselves).</summary>
    public static bool Supports10Bit(VideoCodec codec, EncoderBackend backend) =>
        Candidates(codec, backend).Count > 0 && codec switch
        {
            VideoCodec.HEVC or VideoCodec.AV1 or VideoCodec.VVC => true,
            VideoCodec.VP9 => backend is EncoderBackend.Software or EncoderBackend.Qsv or EncoderBackend.Vaapi,
            VideoCodec.H264 => false,
            _ => codec.IsProfessional(),
        };

    /// <summary>Codecs that only exist in a 10-bit form here (VVC: vvenc works on 10-bit internally).</summary>
    public static bool Always10Bit(VideoCodec codec) => codec is VideoCodec.VVC;

    /// <summary>Pixel format for delivery codecs on a backend (hardware takes semi-planar formats).</summary>
    public static string PixelFormat(EncoderBackend backend, bool tenBit) => (backend, tenBit) switch
    {
        (EncoderBackend.Software, false) => "yuv420p",
        (EncoderBackend.Software, true) => "yuv420p10le",
        (_, false) => "nv12",
        (_, true) => "p010le",
    };

    public static List<string> BuildArgs(VideoEncodeRequest r)
    {
        var candidates = Candidates(r.Codec, r.Backend);
        var name = r.Encoder is { } e && candidates.Contains(e) ? e
                   : candidates.FirstOrDefault()
                     ?? throw new NotSupportedException($"{r.Codec.Short()} is not available with {r.Backend.Display()}.");
        bool tenBit = Always10Bit(r.Codec) || (r.TenBit && Supports10Bit(r.Codec, r.Backend));
        int q = (int)r.Quality;
        var a = new List<string> { "-c:v", name };
        string? pixFmt = r.Codec.IsProfessional() ? null : PixelFormat(r.Backend, tenBit);

        switch (name)
        {
            // ---------------------------------------------------------------- CPU, delivery
            case "libx264":
            {
                double crf = r.Profile == ProfileKind.Workraw
                    ? Pick(q, 20, 23, 26, 29, 32, 35, 38, 45)
                    : Pick(q, 14, 17, 18.5, 20, 22, 25, 27, 36);
                a.AddRange(["-preset", Pick(q, "veryslow", "veryslow", "slower", "medium", "fast", "fast", "faster", "superfast"),
                    "-crf", Num(crf), "-aq-mode", Num(Pick(q, 2, 2, 2, 3, 3, 3, 3, 1))]);
                break;
            }
            case "libx265":
                // mcstf=0: from x265 4.4 the presets slow and slower turn on MCSTF, a temporal filter that alters the picture
                // before encoding it (its release notes ask who relies on a preset to set such options). KnA never filters unasked;
                // "-x265-params mcstf=1" in the extra options comes later and wins. An x265 without the option (before 3.6) only warns.
                a.AddRange(["-preset", Pick(q, "slower", "slow", "medium", "medium", "fast", "faster", "veryfast", "ultrafast"),
                    "-crf", Num(Pick(q, 17, 20, 21.5, 23, 25, 28, 30, 39)),
                    "-x265-params", "aq-mode=3:mcstf=0:log-level=error"]);
                if (tenBit) a.AddRange(["-profile:v", "main10"]);
                break;
            case "libsvtav1":
                a.AddRange(["-preset", Num(Pick(q, 3, 4, 5, 6, 8, 9, 10, 12)),
                    "-crf", Num(Pick(q, 18, 22, 25, 28, 32, 36, 40, 50))]);
                break;
            case "libaom-av1":
                a.AddRange(["-cpu-used", Num(Pick(q, 3, 4, 4, 5, 6, 6, 7, 8)), "-row-mt", "1", "-b:v", "0",
                    "-crf", Num(Pick(q, 18, 22, 25, 28, 32, 36, 40, 50))]);
                break;
            case "librav1e":
                a.AddRange(["-speed", Num(Pick(q, 4, 5, 6, 6, 7, 8, 9, 10)),
                    "-qp", Num(Pick(q, 50, 65, 75, 85, 95, 110, 125, 160))]);
                break;
            case "libxvid":
                a.AddRange(["-q:v", Num(Pick(q, 1, 2, 3, 4, 5, 6, 7, 10)), "-vtag", "XVID", "-bf", "2",
                    "-mbd", "rd", "-flags", "+mv4+aic", "-trellis", "2", "-qmin", "1", "-qmax", "10"]);
                break;
            case "mpeg4":
                a.AddRange(["-q:v", Num(Pick(q, 2, 2, 3, 4, 5, 6, 7, 10)), "-vtag", "XVID", "-bf", "2", "-mbd", "rd", "-flags", "+mv4+aic"]);
                break;
            case "libvpx-vp9":
                a.AddRange(["-crf", Num(Pick(q, 18, 24, 28, 31, 34, 38, 42, 50)), "-b:v", "0", "-row-mt", "1",
                    "-deadline", "good", "-cpu-used", Num(Pick(q, 1, 2, 2, 3, 4, 4, 5, 8)), "-tile-columns", "2"]);
                if (tenBit) a.AddRange(["-profile:v", "2"]);
                break;
            case "libvvenc":
                a.AddRange(["-preset", Pick(q, "slower", "slow", "medium", "medium", "fast", "fast", "faster", "faster"),
                    "-qp", Num(Pick(q, 22, 26, 29, 32, 34, 37, 40, 46))]);
                break;
            case "mpeg2video":
                a.AddRange(["-q:v", Num(Pick(q, 2, 2, 3, 4, 5, 6, 8, 12)), "-g", Num(Math.Clamp((int)Math.Round(r.FrameRate / 2), 12, 18)),
                    "-bf", "2", "-mbd", "rd", "-trellis", "1"]);
                break;

            // ---------------------------------------------------------------- CPU, professional
            case "prores_ks":
            {
                var prof = ProResFor(r);
                a.AddRange(["-profile:v", ProResNumber(prof), "-vendor", "apl0"]);
                if (prof >= ProResProfile.P4444) a.AddRange(["-alpha_bits", "0"]);
                pixFmt = prof >= ProResProfile.P4444 ? "yuv444p10le" : "yuv422p10le";
                break;
            }
            case "dnxhd":
            {
                var prof = DnxFor(r);
                a.AddRange(["-profile:v", prof switch
                {
                    DnxhrProfile.Lb => "dnxhr_lb", DnxhrProfile.Sq => "dnxhr_sq", DnxhrProfile.Hq => "dnxhr_hq",
                    DnxhrProfile.Hqx => "dnxhr_hqx", _ => "dnxhr_444",
                }]);
                pixFmt = prof switch { DnxhrProfile.Hqx => "yuv422p10le", DnxhrProfile.P444 => "yuv444p10le", _ => "yuv422p" };
                break;
            }
            case "cfhd":
                a.AddRange(["-quality", Pick(q, "film3+", "film2+", "film1+", "film1", "high+", "medium+", "medium", "low")]);
                pixFmt = r.Pro.Chroma == ChromaFormat.Yuv444 ? "gbrp12le" : "yuv422p10le";
                break;
            case "ffv1":
                a.AddRange(["-level", "3", "-coder", "1", "-context", "1", "-g", "1", "-slices", "24", "-slicecrc", "1"]);
                pixFmt = LosslessPixFmt(r, maxDepth: 16);
                break;
            case "utvideo":
                a.AddRange(["-pred", "median"]);
                pixFmt = LosslessPixFmt(r, maxDepth: 8);
                break;
            case "ffvhuff":
                a.AddRange(["-context", "1"]);
                pixFmt = LosslessPixFmt(r, maxDepth: 16);
                break;
            case "libopenjpeg":
                // Reversible 5/3 wavelet = lossless.
                a.AddRange(["-compression_level", "0"]);
                pixFmt = LosslessPixFmt(r, maxDepth: 16);
                break;
            case "jpeg2000":
                a.AddRange(["-pred", "dwt53", "-strict", "experimental"]);
                pixFmt = LosslessPixFmt(r, maxDepth: 8);
                break;
            case "v210":
                pixFmt = "yuv422p10le";
                break;

            // ---------------------------------------------------------------- NVIDIA
            case "h264_nvenc" or "hevc_nvenc" or "av1_nvenc":
                a.AddRange(["-preset", Pick(q, "p7", "p7", "p6", "p5", "p4", "p3", "p2", "p1"), "-tune", "hq",
                    "-rc", "vbr", "-cq", Num(Pick(q, NvencCq[r.Codec])), "-b:v", "0",
                    "-spatial-aq", "1", "-rc-lookahead", "32"]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                break;

            // ---------------------------------------------------------------- Intel QSV
            case "h264_qsv" or "hevc_qsv" or "av1_qsv" or "vp9_qsv" or "mpeg2_qsv":
                a.AddRange(["-preset", Pick(q, "veryslow", "slower", "slow", "medium", "medium", "fast", "faster", "veryfast"),
                    "-global_quality", Num(Pick(q, QsvIcq.GetValueOrDefault(r.Codec, QsvIcq[VideoCodec.HEVC])))]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                break;

            // ---------------------------------------------------------------- AMD AMF
            case "h264_amf" or "hevc_amf" or "av1_amf":
                // QVBR level: 1 = worst, 51 = best (inverse of CRF!).
                a.AddRange(["-quality", "quality", "-rc", "qvbr", "-qvbr_quality_level", Num(Pick(q, AmfQvbr))]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                break;

            // ---------------------------------------------------------------- Apple
            case "h264_videotoolbox" or "hevc_videotoolbox":
                a.AddRange(["-q:v", Num(Pick(q, 80, 72, 66, 60, 55, 50, 45, 35)), "-allow_sw", "0"]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                break;
            case "prores_videotoolbox":
            {
                var prof = ProResFor(r);
                a.AddRange(["-profile:v", prof switch
                {
                    ProResProfile.Proxy => "proxy", ProResProfile.Lt => "lt", ProResProfile.Standard => "standard",
                    ProResProfile.Hq => "hq", ProResProfile.P4444 => "4444", _ => "xq",
                }, "-allow_sw", "0"]);
                pixFmt = prof >= ProResProfile.P4444 ? "ayuv64le" : "p210le";
                break;
            }

            // ---------------------------------------------------------------- VA-API
            case "h264_vaapi" or "hevc_vaapi" or "av1_vaapi" or "vp9_vaapi" or "mpeg2_vaapi":
                // AV1/VP9 use a 0..255 quantizer index, H.264/HEVC/MPEG-2 a 1..51 QP.
                a.AddRange(["-rc_mode", "CQP", "-global_quality", Num(Pick(q, VaapiQp.GetValueOrDefault(r.Codec, VaapiQp[VideoCodec.HEVC])))]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                pixFmt = null; // frames are uploaded by the filter chain (FilterTail)
                break;

            // ---------------------------------------------------------------- Vulkan
            case "h264_vulkan" or "hevc_vulkan" or "av1_vulkan":
                a.AddRange(["-rc_mode", "cqp", "-qp", Num(Pick(q, VulkanQp.GetValueOrDefault(r.Codec, VulkanQp[VideoCodec.HEVC])))]);
                if (tenBit && r.Codec == VideoCodec.HEVC) a.AddRange(["-profile:v", "main10"]);
                pixFmt = null;
                break;
            case "ffv1_vulkan":
                a.AddRange(["-level", "3", "-slicecrc", "1"]);
                pixFmt = null;
                break;
            case "prores_vulkan":
                a.AddRange(["-profile:v", ProResNumber(ProResFor(r))]);
                pixFmt = null;
                break;
        }

        AddProfileConstraints(a, r, name);
        if (pixFmt is not null && !IsGpuUploaded(r.Backend)) a.AddRange(["-pix_fmt", pixFmt]);
        if (r.Codec == VideoCodec.HEVC && r.Mp4Container) a.AddRange(["-tag:v", "hvc1"]);
        return a;
    }

    // ---------------------------------------------------------------- hand-set parameters (advanced)

    /// <summary>Option that holds the constant-quality value of an encoder, and its range (for the UI).</summary>
    public static (string Option, double Min, double Max, string Label)? QualityOption(string encoder) => encoder switch
    {
        "libx264" or "libx265" => ("-crf", 0, 51, "CRF"),
        "libsvtav1" or "libaom-av1" => ("-crf", 0, 63, "CRF"),
        "libvpx-vp9" => ("-crf", 0, 63, "CRF"),
        "h264_nvenc" or "hevc_nvenc" or "av1_nvenc" => ("-cq", 0, 51, "CQ"),
        "h264_qsv" or "hevc_qsv" or "av1_qsv" or "vp9_qsv" or "mpeg2_qsv" => ("-global_quality", 1, 51, "ICQ"),
        "h264_amf" or "hevc_amf" or "av1_amf" => ("-qvbr_quality_level", 1, 51, "QVBR (51 = best)"),
        "h264_vaapi" or "hevc_vaapi" or "mpeg2_vaapi" => ("-global_quality", 1, 51, "QP"),
        "av1_vaapi" or "vp9_vaapi" => ("-global_quality", 1, 255, "QP"),
        "h264_vulkan" or "hevc_vulkan" or "av1_vulkan" => ("-qp", 0, 255, "QP"),
        "h264_videotoolbox" or "hevc_videotoolbox" => ("-q:v", 1, 100, "Q (100 = best)"),
        "libvvenc" => ("-qp", 0, 63, "QP"),
        "librav1e" => ("-qp", 0, 255, "QP"),
        "libxvid" or "mpeg4" or "mpeg2video" => ("-q:v", 1, 31, "Q"),
        _ => null,
    };

    /// <summary>
    /// The constant-quality value and speed preset <see cref="BuildArgs"/> chooses for the request's quality level:
    /// what "automatic" means, turned into visible values the editor can show and change.
    /// </summary>
    public static (double? Quality, string? Speed) AutoValues(VideoEncodeRequest r)
    {
        List<string> args;
        try { args = BuildArgs(r); }
        catch (NotSupportedException) { return (null, null); }
        int ci = args.IndexOf("-c:v");
        var enc = ci >= 0 && ci + 1 < args.Count ? args[ci + 1] : "";
        string? Value(string? opt) => opt is not null && args.IndexOf(opt) is var i and >= 0 && i + 1 < args.Count ? args[i + 1] : null;
        double? q = QualityOption(enc) is { } qo && Value(qo.Option) is { } qs
            && double.TryParse(qs, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        string? speed = SpeedOption(enc) is { } so ? Value(so.Option) : null;
        return (q, speed);
    }

    /// <summary>
    /// FFmpeg options KnA sets from its own fields (rate control, speed, tune, GOP, B-frames, lookahead, pixel
    /// format): the parameter pages leave them out, so each one is set in exactly one place.
    /// </summary>
    public static bool IsOwnedOption(string name) => name is "-crf" or "-cq" or "-qp" or "-global_quality" or "-q" or "-qscale"
        or "-qvbr_quality_level" or "-b" or "-maxrate" or "-bufsize" or "-rc" or "-rc_mode" or "-preset" or "-cpu-used" or "-quality"
        or "-speed" or "-tune" or "-g" or "-bf" or "-rc-lookahead" or "-look_ahead_depth" or "-pix_fmt" or "-threads";

    /// <summary>Speed presets an encoder accepts (fastest first); the option name.</summary>
    public static (string Option, IReadOnlyList<string> Values)? SpeedOption(string encoder) => encoder switch
    {
        "libx264" or "libx265" => ("-preset", ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow", "placebo"]),
        "h264_nvenc" or "hevc_nvenc" or "av1_nvenc" => ("-preset", ["p1", "p2", "p3", "p4", "p5", "p6", "p7"]),
        "libsvtav1" => ("-preset", ["13", "12", "11", "10", "9", "8", "7", "6", "5", "4", "3", "2", "1", "0"]),
        "libaom-av1" => ("-cpu-used", ["8", "7", "6", "5", "4", "3", "2", "1", "0"]),
        "libvpx-vp9" => ("-cpu-used", ["8", "7", "6", "5", "4", "3", "2", "1", "0"]),
        "h264_qsv" or "hevc_qsv" or "av1_qsv" or "vp9_qsv" or "mpeg2_qsv" => ("-preset", ["veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"]),
        "h264_amf" or "hevc_amf" or "av1_amf" => ("-quality", ["speed", "balanced", "quality"]),
        "libvvenc" => ("-preset", ["faster", "fast", "medium", "slow", "slower"]),
        "librav1e" => ("-speed", ["10", "9", "8", "7", "6", "5", "4", "3", "2", "1", "0"]),
        _ => null,
    };

    /// <summary>Tunes an encoder accepts.</summary>
    public static IReadOnlyList<string> TuneValues(string encoder) => encoder switch
    {
        "libx264" => ["film", "animation", "grain", "stillimage", "fastdecode", "zerolatency"],
        "libx265" => ["grain", "animation", "psnr", "ssim", "fastdecode", "zerolatency"],
        // "uhq" is HEVC's and AV1's (FFmpeg 7.1+): H.264 has not got it, as FFmpeg 9.1's own table says.
        "h264_nvenc" => ["hq", "ll", "ull", "lossless"],
        "hevc_nvenc" or "av1_nvenc" => ["hq", "uhq", "ll", "ull", "lossless"],
        _ => [],
    };

    /// <summary>
    /// Applies hand-set parameters to the arguments <see cref="BuildArgs"/> made: replaces the values it chose,
    /// adds the missing options, and appends the extra options last (they win).
    /// </summary>
    public static void ApplyOverrides(List<string> a, EncoderOverrides o, double frameRate)
    {
        if (o.IsEmpty || a.IndexOf("-c:v") is var ci && (ci < 0 || ci + 1 >= a.Count)) return;
        var enc = a[ci + 1];
        void Set(string opt, string value)
        {
            int i = a.IndexOf(opt);
            if (i >= 0 && i + 1 < a.Count) a[i + 1] = value; else a.AddRange([opt, value]);
        }
        void Remove(string opt)
        {
            int i = a.IndexOf(opt);
            if (i >= 0) a.RemoveRange(i, Math.Min(2, a.Count - i));
        }
        void X265(string kv)
        {
            int i = a.IndexOf("-x265-params");
            if (i >= 0) a[i + 1] = a[i + 1] + ":" + kv; else a.AddRange(["-x265-params", kv]);
        }

        if (o.RateControl == RateControl.Quality && o.QualityValue is { } qv && QualityOption(enc) is { } qo)
            Set(qo.Option, Num(Math.Clamp(qv, qo.Min, qo.Max)));
        else if (o.RateControl == RateControl.Bitrate && o.BitrateKbps is > 0 and var kb)
        {
            foreach (var opt in new[] { "-crf", "-cq", "-qp", "-global_quality", "-q:v", "-qvbr_quality_level" }) Remove(opt);
            Remove("-b:v");
            if (enc.EndsWith("_nvenc", StringComparison.Ordinal)) Set("-rc", "vbr");
            else if (enc.EndsWith("_amf", StringComparison.Ordinal)) Set("-rc", o.MaxBitrateKbps is > 0 ? "vbr_peak" : "vbr_latency");
            else if (enc.EndsWith("_vaapi", StringComparison.Ordinal)) Set("-rc_mode", "VBR");
            // The same mode is written in small letters by Vulkan's H.264, HEVC and AV1 encoders (in capitals by its FFV1),
            // and FFmpeg tells the two apart.
            else if (enc.EndsWith("_vulkan", StringComparison.Ordinal)) Set("-rc_mode", enc == "ffv1_vulkan" ? "VBR" : "vbr");
            a.AddRange(["-b:v", kb + "k"]);
            if (o.MaxBitrateKbps is > 0 and var mx)
                a.AddRange(["-maxrate", Math.Max(mx, kb) + "k", "-bufsize", (Math.Max(mx, kb) * 2) + "k"]);
        }
        if (o.Speed is { Length: > 0 } speed && SpeedOption(enc) is { } so) Set(so.Option, speed);
        if (o.Tune is { Length: > 0 } tune) Set("-tune", tune);
        if (o.KeyframeSeconds is > 0 and var ks) Set("-g", Math.Max(1, (int)Math.Round(ks * (frameRate > 0 ? frameRate : 25))).ToString(CultureInfo.InvariantCulture));
        if (o.BFrames is >= 0 and var bf) Set("-bf", bf.ToString(CultureInfo.InvariantCulture));
        if (o.Lookahead is >= 0 and var la)
        {
            if (enc == "libx265") X265("rc-lookahead=" + la.ToString(CultureInfo.InvariantCulture));
            else if (enc is "libx264" || enc.EndsWith("_nvenc", StringComparison.Ordinal)) Set("-rc-lookahead", la.ToString(CultureInfo.InvariantCulture));
            // Quick Sync's VP9 and MPEG-2 encoders have no lookahead: with the option FFmpeg would refuse the whole command.
            else if (enc is "h264_qsv" or "hevc_qsv" or "av1_qsv") Set("-look_ahead_depth", la.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(o.Extra))
            foreach (var (opt, value) in ParseExtra(o.Extra))
            {
                if (opt == "-x265-params" && value is not null && enc == "libx265") { X265(value); continue; }
                if (value is null) a.Add(opt); else Set(opt, value);
            }
    }

    /// <summary>"-opt value -flag -opt2 "a b"" → pairs (value null for a lone flag).</summary>
    public static List<(string Option, string? Value)> ParseExtra(string text)
    {
        var tokens = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (var ch in text)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(ch) && !quoted) { if (cur.Length > 0) { tokens.Add(cur.ToString()); cur.Clear(); } continue; }
            cur.Append(ch);
        }
        if (cur.Length > 0) tokens.Add(cur.ToString());
        var result = new List<(string, string?)>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].StartsWith('-')) continue;
            bool hasValue = i + 1 < tokens.Count && (!tokens[i + 1].StartsWith('-') || double.TryParse(tokens[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out _));
            result.Add((tokens[i], hasValue ? tokens[++i] : null));
        }
        return result;
    }

    /// <summary>ProRes profile: explicit, or derived from quality and chroma.</summary>
    public static ProResProfile ProResFor(VideoEncodeRequest r)
    {
        if (r.Pro.ProRes != ProResProfile.Auto) return r.Pro.ProRes;
        if (r.Pro.Chroma == ChromaFormat.Yuv444) return r.Quality <= QualityLevel.VeryHigh ? ProResProfile.P4444Xq : ProResProfile.P4444;
        return r.Quality switch
        {
            QualityLevel.VeryHigh or QualityLevel.High => ProResProfile.Hq,
            QualityLevel.AboveNormal or QualityLevel.Normal => ProResProfile.Standard,
            QualityLevel.BelowNormal or QualityLevel.Low => ProResProfile.Lt,
            _ => ProResProfile.Proxy,
        };
    }

    public static DnxhrProfile DnxFor(VideoEncodeRequest r)
    {
        if (r.Pro.Dnxhr != DnxhrProfile.Auto) return r.Pro.Dnxhr;
        if (r.Pro.Chroma == ChromaFormat.Yuv444) return DnxhrProfile.P444;
        if (r.Pro.BitDepth >= 10) return DnxhrProfile.Hqx;
        return r.Quality switch
        {
            QualityLevel.VeryHigh => DnxhrProfile.Hqx,
            QualityLevel.High or QualityLevel.AboveNormal => DnxhrProfile.Hq,
            QualityLevel.Normal or QualityLevel.BelowNormal => DnxhrProfile.Sq,
            _ => DnxhrProfile.Lb,
        };
    }

    private static string ProResNumber(ProResProfile p) => p switch
    {
        ProResProfile.Proxy => "0", ProResProfile.Lt => "1", ProResProfile.Standard => "2",
        ProResProfile.Hq => "3", ProResProfile.P4444 => "4", _ => "5",
    };

    /// <summary>Lossless codecs: keep the source depth unless asked otherwise; chroma 4:2:0 unless asked.</summary>
    private static string LosslessPixFmt(VideoEncodeRequest r, int maxDepth)
    {
        int depth = r.Pro.BitDepth > 0 ? r.Pro.BitDepth : Math.Max(8, r.SourceBitDepth);
        depth = depth switch { <= 8 => 8, <= 10 => 10, <= 12 => 12, _ => 16 };
        depth = Math.Min(depth, maxDepth);
        string chroma = r.Pro.Chroma switch { ChromaFormat.Yuv422 => "422", ChromaFormat.Yuv444 => "444", _ => "420" };
        return depth == 8 ? $"yuv{chroma}p" : $"yuv{chroma}p{depth}le";
    }

    private static bool IsGpuUploaded(EncoderBackend b) => b is EncoderBackend.Vaapi or EncoderBackend.Vulkan;

    private static void AddProfileConstraints(List<string> a, VideoEncodeRequest r, string encoder)
    {
        int gop = Math.Max(1, (int)Math.Ceiling(r.FrameRate > 0 ? r.FrameRate : 24) * 2);
        string g = gop.ToString(CultureInfo.InvariantCulture);
        switch (r.Profile)
        {
            case ProfileKind.BlurayAac or ProfileKind.BlurayAc3:
                // Blu-ray spec: video max 40 Mb/s, VBV buffer 30 000 kbit, H.264 High@4.1.
                a.AddRange(["-profile:v", "high", "-level:v", "4.1", "-maxrate", "40000k", "-bufsize", "30000k"]);
                if (encoder == "libx264") a.AddRange(["-bluray-compat", "1"]);
                break;
            case ProfileKind.Streaming:
                if (r.Codec == VideoCodec.H264) a.AddRange(["-profile:v", "high", "-level:v", "4.1"]);
                if (r.Backend is not (EncoderBackend.Qsv or EncoderBackend.Vulkan)) a.AddRange(["-maxrate", "20000k", "-bufsize", "20000k"]);
                a.AddRange(["-g", g]);
                if (encoder is not ("libvpx-vp9" or "libsvtav1" or "libaom-av1" or "librav1e")) a.AddRange(["-keyint_min", g]);
                break;
            case ProfileKind.Workraw:
                a.AddRange(["-profile:v", "high", "-level:v", "4.1"]);
                if (encoder == "libx264") a.AddRange(["-tune", "fastdecode"]);
                if (r.Backend is not (EncoderBackend.Qsv or EncoderBackend.Vulkan)) a.AddRange(["-maxrate", "20000k", "-bufsize", "20000k"]);
                break;
            case ProfileKind.RemuxMp4:
                if (r.Codec == VideoCodec.H264) a.AddRange(["-profile:v", "high", "-level:v", "4.1"]);
                break;
        }
    }

    /// <summary>Global options that must precede the input (hardware device setup).</summary>
    public static List<string> GlobalArgs(EncoderBackend backend, string? vaapiDevice) => backend switch
    {
        EncoderBackend.Vaapi => ["-init_hw_device", $"vaapi=va:{vaapiDevice ?? DefaultVaapiDevice}", "-filter_hw_device", "va"],
        EncoderBackend.Vulkan => ["-init_hw_device", "vulkan=vk", "-filter_hw_device", "vk"],
        _ => [],
    };

    /// <summary>Filters that must end the video chain (e.g. upload to GPU surfaces), or null.</summary>
    public static string? FilterTail(EncoderBackend backend, VideoCodec codec, bool tenBit) => backend switch
    {
        EncoderBackend.Vaapi => (tenBit && Supports10Bit(codec, backend) ? "format=p010" : "format=nv12") + ",hwupload",
        EncoderBackend.Vulkan when codec is VideoCodec.FFV1 => "hwupload",
        EncoderBackend.Vulkan when codec is VideoCodec.ProRes => "format=yuv422p10le,hwupload",
        EncoderBackend.Vulkan => (tenBit && Supports10Bit(codec, backend) ? "format=p010" : "format=nv12") + ",hwupload",
        _ => null,
    };

    /// <summary>
    /// Suffixes of the FFmpeg filters that run on a backend's GPU ("scale_cuda", "vpp_qsv", "denoise_vaapi"…);
    /// empty = FFmpeg has no filters for it (AMF: use VCEEncC's --vpp-* instead).
    /// </summary>
    public static IReadOnlyList<string> GpuFilterSuffixes(EncoderBackend backend) => backend switch
    {
        EncoderBackend.Nvenc => ["_cuda", "_npp"],
        EncoderBackend.Qsv => ["_qsv"],
        EncoderBackend.Vaapi => ["_vaapi"],
        EncoderBackend.Vulkan => ["_vulkan"],
        EncoderBackend.VideoToolbox => ["_vt", "_videotoolbox"],
        _ => [],
    };

    /// <summary>A filter of the GPU chain that does not upload or download frames itself (offered in the editor).</summary>
    public static bool IsGpuFilter(string name, EncoderBackend backend) =>
        GpuFilterSuffixes(backend).Any(x => name.EndsWith(x, StringComparison.Ordinal))
        && !name.StartsWith("hwupload", StringComparison.Ordinal) && !name.StartsWith("hwdownload", StringComparison.Ordinal)
        || (backend == EncoderBackend.Vulkan && name == "libplacebo");

    /// <summary>
    /// What makes the GPU filters of <paramref name="backend"/> possible: global options (device for the filters) and the
    /// upload that puts the frames on the GPU, or null when the backend has none or the chain already uploads (VA-API, Vulkan).
    /// </summary>
    public static (IReadOnlyList<string> Global, string Upload)? GpuFilterUpload(EncoderBackend backend, bool tenBit) => backend switch
    {
        EncoderBackend.Nvenc => (["-init_hw_device", "cuda=cu", "-filter_hw_device", "cu"], (tenBit ? "format=p010le" : "format=nv12") + ",hwupload"),
        EncoderBackend.Qsv => (["-init_hw_device", "qsv=qs", "-filter_hw_device", "qs"], (tenBit ? "format=p010le" : "format=nv12") + ",hwupload=extra_hw_frames=64"),
        EncoderBackend.VideoToolbox => (["-init_hw_device", "videotoolbox=vt", "-filter_hw_device", "vt"], (tenBit ? "format=p010le" : "format=nv12") + ",hwupload"),
        _ => null,
    };

    public const string DefaultVaapiDevice = "/dev/dri/renderD128";

    /// <summary>
    /// Input options that decode on the GPU of <paramref name="backend"/> and copy the frames back to memory
    /// (no -hwaccel_output_format), so CPU filters, libplacebo and burned subtitles keep working. FFmpeg falls
    /// back to the CPU by itself when the GPU cannot decode that format.
    /// A picture of an odd size (853x481: VP9, AV1) is always decoded by the CPU: NVIDIA's decoder only gives even sizes, rounded
    /// down (https://ffmpeg.org/pipermail/ffmpeg-devel/2017-November/220832.html), while FFmpeg looks for the colours as if it were
    /// rounded up (libavcodec/nvdec.c). On a real card the picture was wrong, and a little off on AMD's too.
    /// AV1 is the one format with no way back to the CPU: asked for a card, FFmpeg takes its own "av1" decoder instead of dav1d
    /// (choose_decoder, fftools/ffmpeg_demux.c), and that one only works with a card that decodes AV1 (libavcodec/av1dec.c: "Your
    /// platform doesn't support hardware accelerated AV1 decoding"). So only the cards the hardware test saw decoding it
    /// (<paramref name="av1Decoding"/>) are asked; dav1d reads it otherwise.
    /// </summary>
    public static List<string> HwDecodeArgs(Settings.HardwareDecoding mode, EncoderBackend backend, string? vaapiDevice, Media.VideoStream video,
        IReadOnlyList<EncoderBackend>? av1Decoding = null)
    {
        if (mode == Settings.HardwareDecoding.Off || ((video.Width | video.Height) & 1) != 0) return [];
        if (video.CodecName == "av1" && av1Decoding?.Contains(backend) != true) return [];
        List<string> forBackend = backend switch
        {
            EncoderBackend.Nvenc => ["-hwaccel", "cuda"],
            EncoderBackend.VideoToolbox => ["-hwaccel", "videotoolbox"],
            EncoderBackend.Qsv or EncoderBackend.Amf when OperatingSystem.IsWindows() => D3d11DecodeArgs(backend),
            EncoderBackend.Qsv or EncoderBackend.Amf or EncoderBackend.Vaapi when OperatingSystem.IsLinux() =>
                ["-hwaccel", "vaapi", "-hwaccel_device", vaapiDevice ?? DefaultVaapiDevice],
            _ => [],
        };
        if (forBackend.Count > 0) return forBackend;
        return mode == Settings.HardwareDecoding.Always ? ["-hwaccel", "auto"] : [];
    }

    /// <summary>
    /// Direct3D 11 decoding on the card of the encoder's own maker. A bare "-hwaccel d3d11va" opens Windows' default
    /// adapter; with two cards that can be the other maker's, and FFmpeg hands that same device to the AMF encoder, which
    /// refuses it ("AMF failed to initialise on the given D3D11 device"). Quick Sync opens its own device and does not
    /// fail, but the other card decoded. vendor_id: ffmpeg.org/ffmpeg.html, -init_hw_device d3d11va.
    /// </summary>
    internal static List<string> D3d11DecodeArgs(EncoderBackend backend) =>
        ["-init_hw_device", "d3d11va=dec:,vendor_id=" + (backend == EncoderBackend.Qsv ? "0x8086" : "0x1002"), "-hwaccel", "d3d11va", "-hwaccel_device", "dec"];

    private static readonly Dictionary<VideoCodec, double[]> VaapiQp = new()
    {
        [VideoCodec.H264] = [17, 19, 21, 23, 25, 28, 31, 38],
        [VideoCodec.HEVC] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.MPEG2] = [3, 4, 5, 6, 8, 10, 12, 16],
        [VideoCodec.AV1] = [72, 88, 100, 112, 124, 140, 156, 184],
        [VideoCodec.VP9] = [60, 76, 88, 100, 112, 128, 144, 176],
    };

    private static readonly Dictionary<VideoCodec, double[]> VulkanQp = new()
    {
        [VideoCodec.H264] = [17, 19, 21, 23, 25, 28, 31, 38],
        [VideoCodec.HEVC] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.AV1] = [72, 88, 100, 112, 124, 140, 156, 184],
    };

    private static readonly Dictionary<VideoCodec, double[]> NvencCq = new()
    {
        [VideoCodec.H264] = [16, 19, 21, 23, 25, 28, 31, 38],
        [VideoCodec.HEVC] = [18, 21, 23, 25, 27, 30, 33, 40],
        // Kept ≤ 51 so it also works on FFmpeg builds older than the 0..63 range fix (May 2024).
        [VideoCodec.AV1] = [20, 24, 27, 30, 33, 37, 41, 48],
    };

    private static readonly Dictionary<VideoCodec, double[]> QsvIcq = new()
    {
        [VideoCodec.H264] = [18, 20, 22, 24, 26, 29, 32, 38],
        [VideoCodec.HEVC] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.AV1] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.VP9] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.MPEG2] = [16, 18, 20, 22, 24, 27, 30, 36],
    };

    private static readonly double[] AmfQvbr = [36, 33, 31, 29, 27, 24, 21, 14];

    private static T Pick<T>(int index, params T[] values) => values[Math.Clamp(index, 0, values.Length - 1)];

    internal static string Num(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}
