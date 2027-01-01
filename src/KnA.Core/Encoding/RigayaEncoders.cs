using System.Globalization;
using System.Text.RegularExpressions;
using KnA.Core.Media;
using KnA.Core.Processing;

namespace KnA.Core.Encoding;

/// <summary>Which program encodes the video of a GPU job.</summary>
public enum EncoderProgram
{
    /// <summary>
    /// GPU first: rigaya's encoder of the chosen GPU when it is installed and makes the codec (AV1 only with hardware
    /// AV1), FFmpeg's GPU encoder otherwise.
    /// </summary>
    Auto,
    /// <summary>FFmpeg's own encoders (h264_nvenc, hevc_qsv, av1_amf…).</summary>
    FFmpeg,
    /// <summary>rigaya's standalone encoders: NVEncC (NVIDIA), QSVEncC (Intel), VCEEncC (AMD).</summary>
    Rigaya,
}

/// <summary>What the runner needs to encode the video with a rigaya encoder.</summary>
public sealed record RigayaPlan(EncoderBackend Backend, IReadOnlyList<string> EncoderArgs)
{
    /// <summary>
    /// Complete command when the encoder can read the source by itself (GPU decoding with --avhw, no FFmpeg filter):
    /// the fastest path, also for Dolby Vision / HDR10+ copy. Null = FFmpeg decodes and filters, y4m on a pipe.
    /// </summary>
    public IReadOnlyList<string>? NativeArgs { get; init; }
    /// <summary>Why the native path is not used (shown in the log).</summary>
    public string? PipeReason { get; init; }
    /// <summary>On the FFmpeg pipe: FFmpeg asks the card to decode (-hwaccel).</summary>
    public bool CardDecodes { get; init; }
    /// <summary>Where the video of the native path starts on the source timeline (a single trim done with --trim).</summary>
    public double TrimStart { get; init; }
}

/// <summary>
/// NVEncC / QSVEncC / VCEEncC (github.com/rigaya): the same hardware encoders FFmpeg uses, driven by their
/// vendors' SDKs directly. They read the source themselves with GPU decoding (--avhw: decode → encode never leaves
/// the GPU), copy Dolby Vision RPU and HDR10+ metadata, and split a file into parallel parts (--parallel), which is
/// why StaxRip is often faster with them. KnA uses them for the video only; audio, subtitles, chapters and the
/// final container are made by FFmpeg exactly as in the other paths.
/// Options checked against NVEncC_Options.en.md, QSVEncC_Options.en.md, VCEEncC_Options.en.md.
/// </summary>
public static class RigayaEncoders
{
    /// <summary>Component id (tools/&lt;id&gt;) of the encoder for a backend, or null.</summary>
    public static string? ToolId(EncoderBackend b) => b switch
    {
        EncoderBackend.Nvenc => "nvencc",
        EncoderBackend.Qsv => "qsvencc",
        EncoderBackend.Amf => "vceencc",
        _ => null,
    };

    public static string DisplayName(EncoderBackend b) => b switch
    {
        EncoderBackend.Nvenc => "NVEncC",
        EncoderBackend.Qsv => "QSVEncC",
        EncoderBackend.Amf => "VCEEncC",
        _ => b.Display(),
    };

    /// <summary>Codecs the encoder of a backend makes.</summary>
    public static bool Supports(VideoCodec codec, EncoderBackend b) =>
        ToolId(b) is not null && codec is VideoCodec.H264 or VideoCodec.HEVC or VideoCodec.AV1;

    /// <summary>rigaya encoders installed on this machine (set when the tools are found): what "Auto" picks from.</summary>
    public static IReadOnlyCollection<EncoderBackend> Installed { get; set; } = [];
    /// <summary>The hardware test of this machine (AV1 in hardware), for "Auto".</summary>
    public static Tools.FfmpegCapabilities? HostCapabilities { get; set; }

    /// <summary>
    /// The job encodes with a rigaya encoder that can make this codec: chosen explicitly, or "Auto" (the default, GPU
    /// first) with the encoder of the chosen GPU installed — AV1 only where the hardware test found hardware AV1.
    /// </summary>
    public static bool Wanted(JobSettings s, IReadOnlyCollection<EncoderBackend>? installed = null, Tools.FfmpegCapabilities? caps = null)
    {
        if (!s.ProfileDefinition.EncodesVideo || s.ProfileDefinition.IsImages || !s.ProfileDefinition.AllowsHardware
            || !Supports(s.EffectiveCodec, s.Backend)) return false;
        return s.Encoder.Program switch
        {
            EncoderProgram.Rigaya => true,
            EncoderProgram.Auto => (installed ?? Installed).Contains(s.Backend)
                                   && (s.EffectiveCodec != VideoCodec.AV1 || (caps ?? HostCapabilities) is not { IsCurrent: true } c
                                       || RigayaProfiles.Av1InHardware(s.Backend, c)),
            _ => false,
        };
    }

    /// <summary>The program that really encodes ("Auto" resolved), for the explicit fields of the editor.</summary>
    public static EncoderProgram Resolve(JobSettings s, IReadOnlyCollection<EncoderBackend>? installed = null, Tools.FfmpegCapabilities? caps = null) =>
        s.Encoder.Program != EncoderProgram.Auto ? s.Encoder.Program : Wanted(s, installed, caps) ? EncoderProgram.Rigaya : EncoderProgram.FFmpeg;

    /// <summary>Pseudo encoder name used by the advanced settings ("nvencc"…).</summary>
    public static bool IsName(string? encoder) => encoder is "nvencc" or "qsvencc" or "vceencc";

    private static string Codec(VideoCodec c) => c switch { VideoCodec.H264 => "h264", VideoCodec.HEVC => "hevc", _ => "av1" };

    /// <summary>Constant-quality option of each encoder and its range (for the UI); lower = better except VCEEncC QVBR.</summary>
    public static (string Option, double Min, double Max, string Label)? QualityOption(string encoder, VideoCodec codec) => encoder switch
    {
        "nvencc" => ("--qvbr", 0, codec == VideoCodec.AV1 ? 63 : 51, "QVBR (CQ)"),
        "qsvencc" => ("--icq", 1, 51, "ICQ"),
        "vceencc" when codec == VideoCodec.HEVC => ("--cqp", 0, 51, "QP"),
        "vceencc" => ("--qvbr", 1, 51, "QVBR (51 = best)"),
        _ => null,
    };

    public static IReadOnlyList<string> SpeedValues(string encoder) => encoder switch
    {
        "nvencc" => ["P1", "P2", "P3", "P4", "P5", "P6", "P7"],
        "qsvencc" => ["fastest", "faster", "fast", "balanced", "high", "higher", "best"],
        "vceencc" => ["fast", "balanced", "slow", "slower"],
        _ => [],
    };

    public static IReadOnlyList<string> TuneValues(string encoder, VideoCodec codec) => encoder switch
    {
        "nvencc" => codec == VideoCodec.H264 ? ["hq"] : ["hq", "uhq"],
        _ => [],
    };

    /// <summary>The constant-quality value KnA uses for a quality level (what "automatic" means for this encoder).</summary>
    public static double DefaultQuality(string encoder, VideoCodec codec, QualityLevel quality)
    {
        int q = (int)quality;
        double v = encoder switch
        {
            "nvencc" => Pick(q, NvencQ[codec is VideoCodec.H264 or VideoCodec.HEVC or VideoCodec.AV1 ? codec : VideoCodec.HEVC]),
            "qsvencc" => Pick(q, QsvIcq[codec is VideoCodec.H264 or VideoCodec.HEVC or VideoCodec.AV1 ? codec : VideoCodec.HEVC]),
            _ when codec == VideoCodec.HEVC => Pick(q, 18, 20, 22, 24, 26, 29, 32, 38),
            _ => Pick(q, 36, 33, 31, 29, 27, 24, 21, 14),
        };
        return encoder == "nvencc" ? v : Math.Round(v);
    }

    /// <summary>The speed preset KnA uses for a quality level.</summary>
    public static string DefaultSpeed(string encoder, QualityLevel quality)
    {
        var speeds = SpeedValues(encoder);
        if (speeds.Count == 0) return "";
        int q = (int)quality;
        return speeds[Math.Clamp(speeds.Count - 1 - (int)Math.Round(q * (speeds.Count - 1) / 7.0), 0, speeds.Count - 1)];
    }

    /// <summary>
    /// Options KnA sets from its own fields (rate control, speed, structure, input/output, HDR copy, GPU filters):
    /// the parameter pages leave them out, so each one is set in exactly one place.
    /// </summary>
    public static bool IsOwnedOption(string name) => name is "-c" or "--codec" or "-i" or "--input" or "-o" or "--output"
        or "--avhw" or "--avsw" or "--y4m" or "--raw" or "--avs" or "--vpy" or "--vpy-mt" or "--input-format"
        or "--cqp" or "--qvbr" or "--icq" or "--la-icq" or "--vbr" or "--cbr" or "--avbr" or "--la" or "--la-hrd" or "--qvbr-quality"
        or "--max-bitrate" or "-u" or "--preset" or "--quality" or "--tune" or "--lookahead" or "--la-depth"
        or "--output-depth" or "--gop-len" or "-b" or "--bframes" or "--parallel"
        or "-h" or "-?" or "--help" or "-v" or "--version" or "--check-hw" or "--check-device" or "--check-features"
        or "--check-environment" or "--check-codecs" or "--check-decoders" or "--check-encoders" or "--check-profiles"
        or "--check-formats" or "--check-protocols" or "--check-filters" or "--check-avversion" or "--check-clinfo"
        or "--check-avcodec-dll" or "--check-features-html" or "--check-vppfeatures"
        || name.StartsWith("--vpp-", StringComparison.Ordinal);

    /// <summary>Encoding options (codec, rate control, speed, depth, GOP, colour and static HDR).</summary>
    /// <param name="nameProfile">False where the driver takes 10-bit HEVC only with the profile left to the encoder (<see cref="Tools.RigayaTenBit"/>).</param>
    /// <param name="colours">The stream whose colours the pictures have, when <paramref name="video"/> is a script's.</param>
    /// <param name="upscaled">Enlarged by FFmpeg or the AI model, which make the limited range.</param>
    public static List<string> EncoderArgs(EncoderBackend backend, VideoCodec codec, QualityLevel quality, bool tenBit,
        EncoderOverrides o, double frameRate, HdrPlan hdr, VideoStream video, bool native, HdrSideFiles? files = null, bool nameProfile = true,
        VideoStream? colours = null, bool upscaled = false)
    {
        var enc = ToolId(backend) ?? throw new NotSupportedException(backend.Display());
        int q = (int)quality;
        var a = new List<string> { "-c", Codec(codec) };

        // ---------------------------------------------------------------- rate control
        if (o.RateControl == RateControl.Bitrate && o.BitrateKbps is > 0 and var kb)
        {
            a.AddRange(["--vbr", kb.ToString(CultureInfo.InvariantCulture)]);
            if (o.MaxBitrateKbps is > 0 and var mx) a.AddRange(["--max-bitrate", Math.Max(mx, kb).ToString(CultureInfo.InvariantCulture)]);
        }
        else
        {
            var qo = QualityOption(enc, codec)!.Value;
            double value = o.RateControl == RateControl.Quality && o.QualityValue is { } qv
                ? Math.Clamp(qv, qo.Min, qo.Max)
                : DefaultQuality(enc, codec, quality);
            string v = VideoEncoders.Num(enc == "nvencc" ? value : Math.Round(value));
            if (qo.Option == "--cqp")
            {
                // I < P < B, as the documentation recommends.
                int i = (int)Math.Round(value);
                a.AddRange(["--cqp", $"{i}:{Math.Min(51, i + 2)}:{Math.Min(51, i + 4)}"]);
            }
            else a.AddRange([qo.Option, v]);
            if (o.MaxBitrateKbps is > 0 and var mx && enc == "nvencc") a.AddRange(["--max-bitrate", mx.ToString(CultureInfo.InvariantCulture)]);
        }

        // ---------------------------------------------------------------- speed / tune
        var speeds = SpeedValues(enc);
        string speed = o.Speed is { Length: > 0 } sp && speeds.Contains(sp) ? sp : DefaultSpeed(enc, quality);
        a.AddRange(["-u", speed]);
        if (enc == "nvencc")
        {
            a.AddRange(["--tune", o.Tune is { Length: > 0 } t && TuneValues(enc, codec).Contains(t) ? t : "hq"]);
            a.AddRange(["--aq", "--lookahead", (o.Lookahead is >= 0 and var la ? la : 32).ToString(CultureInfo.InvariantCulture)]);
        }
        else if (enc == "qsvencc" && o.Lookahead is > 0 and var qla) a.AddRange(["--la-depth", qla.ToString(CultureInfo.InvariantCulture)]);

        // ---------------------------------------------------------------- structure
        a.AddRange(["--output-depth", tenBit ? "10" : "8"]);
        if (tenBit && codec == VideoCodec.HEVC && nameProfile) a.AddRange(["--profile", "main10"]);
        if (o.KeyframeSeconds is > 0 and var ks)
            a.AddRange(["--gop-len", Math.Max(1, (int)Math.Round(ks * (frameRate > 0 ? frameRate : 25))).ToString(CultureInfo.InvariantCulture)]);
        if (o.BFrames is >= 0 and var bf) a.AddRange(["-b", bf.ToString(CultureInfo.InvariantCulture)]);
        // NVIDIA's P1–P3 presets take one B-frame in H.264, which NVEncC cannot write (AvoidOneBFrame): 3, as from P4 up.
        else if (enc == "nvencc" && codec == VideoCodec.H264 && speed is "P1" or "P2" or "P3") a.AddRange(["-b", "3"]);

        // ---------------------------------------------------------------- colour / HDR
        if (hdr.Action == HdrAction.Preserve)
        {
            // Explicit values except when the encoder reads the source itself (--avhw/--avsw: "copy"/"auto" then work);
            // a script or the y4m pipe carries no colour data at all.
            var h = video.Hdr;
            bool p5 = hdr.DolbyVisionProfile is "5.0" or "10.0";
            string trc = h.IsHlg ? "arib-std-b67" : "smpte2084";
            if (!p5)
            {
                a.AddRange(["--colorprim", "bt2020", "--transfer", trc, "--colormatrix", "bt2020nc", "--colorrange", VideoColours.FullRange(video) && !upscaled ? "full" : "limited"]);
                if (native) a.AddRange(["--chromaloc", "auto"]);
                else if (video.ChromaLocationIndex is { } cl) a.AddRange(["--chromaloc", cl.ToString(CultureInfo.InvariantCulture)]);
            }
            if (codec != VideoCodec.H264 && !h.IsHlg && !p5)
            {
                if (native) a.AddRange(["--master-display", "copy", "--max-cll", "copy"]);
                else
                {
                    if (h.Mastering is { } md) a.AddRange(["--master-display", md.ToX265()]);
                    if (h.MaxCll is > 0) a.AddRange(["--max-cll", $"{h.MaxCll.Value.ToString(CultureInfo.InvariantCulture)},{(h.MaxFall ?? 0).ToString(CultureInfo.InvariantCulture)}"]);
                }
            }
            if (h.IsHlg && codec == VideoCodec.HEVC) a.AddRange(["--atc-sei", "arib-std-b67"]);
            // Dolby Vision: the RPU extracted by KnA (edited for the trim / crop) is read from a file in every path.
            if (hdr.DolbyVision == HdrCarry.Encoder && codec != VideoCodec.H264)
                a.AddRange(["--dolby-vision-rpu", files?.DolbyVisionRpu ?? "RPU.bin", "--dolby-vision-profile", hdr.DolbyVisionProfile ?? "8.1"]);
        }
        else if (hdr.Action == HdrAction.ToneMap)
            a.AddRange(["--colorprim", "bt709", "--transfer", "bt709", "--colormatrix", "bt709", "--colorrange", "limited"]);
        else a.AddRange(VideoColours.RigayaArgs(colours ?? video, VideoColours.FullRange(colours ?? video) && !upscaled));

        var extra = ToolArguments.Combine(o.GpuFilters, o.Extra);
        if (!string.IsNullOrWhiteSpace(extra))
            foreach (var (opt, value) in VideoEncoders.ParseExtra(extra))
            {
                int i = a.IndexOf(opt);
                if (value is null) { if (i < 0) a.Add(opt); }
                else if (i >= 0 && i + 1 < a.Count && !a[i + 1].StartsWith('-')) a[i + 1] = value;
                else a.AddRange([opt, value]);
            }
        if (enc == "nvencc" && codec != VideoCodec.AV1) AvoidOneBFrame(a);
        return a;
    }

    /// <summary>
    /// With exactly one B-frame NVEncC (9.46 and all before it) stops at the first one in H.264 and HEVC: "Failed to write video
    /// frame: Invalid argument". NVEncUtil.cpp counts no reordering delay for it (videoDelay = (frameIntervalP - 2 > 0) + …), so the
    /// file gets the decoding times 0, 2, 1. Two B-frames, the nearest number it writes, are used instead. True = changed.
    /// </summary>
    internal static bool AvoidOneBFrame(List<string> args)
    {
        bool changed = false;
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i] is "-b" or "--bframes" && args[i + 1] == "1") { args[i + 1] = "2"; changed = true; }
        return changed;
    }

    /// <summary>The user asked for the one B-frame <see cref="AvoidOneBFrame"/> changes.</summary>
    internal static bool AsksOneBFrame(EncoderBackend backend, VideoCodec codec, EncoderOverrides o) =>
        backend == EncoderBackend.Nvenc && codec != VideoCodec.AV1
        && (VideoEncoders.ParseExtra(o.Extra ?? "").LastOrDefault(x => x.Option is "-b" or "--bframes").Value ?? o.BFrames?.ToString(CultureInfo.InvariantCulture)) == "1";

    /// <summary>The same command without B-frames: frames are written in the order they are shown, no time can go back.</summary>
    internal static List<string> WithoutBFrames(IReadOnlyList<string> args)
    {
        var a = args.ToList();
        for (int i = a.Count - 2; i >= 0; i--)
            if (a[i] is "-b" or "--bframes") a.RemoveRange(i, 2);
        a.InsertRange(a.Count - 2, ["-b", "0"]);   // before "-o file"
        return a;
    }

    /// <summary>NVEncC's own muxer refused a frame's time (not a full disk, which has another message).</summary>
    internal static bool IsFrameOrderError(string line) => line.Contains("Failed to write video frame: Invalid argument", StringComparison.Ordinal);

    /// <summary>
    /// Command for the native path: the encoder opens the source (--avhw GPU decoding, --avsw CPU decoding) or the
    /// script (--vpy / --avs) and runs the --vpp-* filters in <paramref name="encoderArgs"/> on the GPU. Dolby Vision
    /// RPU comes from KnA's file (edited for trim/crop), HDR10+ is copied (AV1) or injected afterwards (HEVC); --parallel splits the file between the GPU's
    /// encoder engines when nothing forbids it (the encoder turns it off by itself with --trim or --vpp-subburn).
    /// </summary>
    public static List<string> NativeArgs(string source, string reader, IReadOnlyList<string> encoderArgs, VideoStream video, HdrPlan hdr,
        VideoCodec codec, VideoFilterSettings filters, string output, bool parallel)
    {
        var a = new List<string> { reader, "-i", source };
        a.AddRange(encoderArgs);
        // HDR10+ in AV1: copied while the encoder reads the source (a JSON file would need rigaya's hdr10plus_gen module).
        // In HEVC it is injected after encoding, Dolby Vision comes from KnA's RPU file (EncoderArgs).
        if (hdr.Hdr10Plus == HdrCarry.Copy && reader is "--avhw" or "--avsw") a.AddRange(["--dhdr10-info", "copy"]);
        if (parallel) a.AddRange(["--parallel", "auto"]);
        a.AddRange(["-o", output]);
        return a;
    }

    /// <summary>Command for the pipe path: y4m frames from FFmpeg (decoded, filtered, trimmed) on stdin.</summary>
    public static List<string> PipeArgs(IReadOnlyList<string> encoderArgs, string output) =>
        ["--y4m", "-i", "-", .. encoderArgs, "-o", output];

    /// <summary>
    /// The native command without the first <paramref name="frames"/> frames of its output, encoded by an earlier run:
    /// --trim counts the frames read, one for one with those written (<see cref="Queue.RigayaRunner"/> checks it).
    /// </summary>
    public static List<string> SkipFrames(IReadOnlyList<string> nativeArgs, long frames)
    {
        var a = nativeArgs.ToList();
        if (frames <= 0) return a;
        int i = a.IndexOf("--trim");
        if (i < 0)
        {
            a.InsertRange(a.Count - 2, ["--trim", frames.ToString(CultureInfo.InvariantCulture) + ":0"]);   // before "-o file"; ":0" = to the end
            return a;
        }
        var range = a[i + 1].Split(':');
        a[i + 1] = (long.Parse(range[0], CultureInfo.InvariantCulture) + frames).ToString(CultureInfo.InvariantCulture) + ":" + range[1];
        return a;
    }

    /// <summary>Source formats the GPU decoders of --avhw read (NVEncC table; QSV/VCE read the same set or less).</summary>
    public static bool HwDecodable(string? codecName) =>
        codecName is "mpeg1video" or "mpeg2video" or "h264" or "hevc" or "vp9" or "av1" or "vc1";

    private static readonly Regex Progress = new(@"^\s*(?:\[(?<pct>[\d.]+)%\]\s*)?(?<frames>\d+)\s+frames:\s*(?<fps>[\d.]+)\s*fps(?:,\s*(?<kbps>[\d.]+)\s*kb/s)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Status line of the encoders ("[42.1%] 12345 frames: 245.67 fps, 5432 kb/s, remain 0:01:23, …"), or null.
    /// </summary>
    public static EncodeProgress? ParseProgress(string? line, TimeSpan duration, double frameRate)
    {
        if (line is null || Progress.Match(line) is not { Success: true } m) return null;
        long frames = long.Parse(m.Groups["frames"].Value, CultureInfo.InvariantCulture);
        double fps = double.Parse(m.Groups["fps"].Value, CultureInfo.InvariantCulture);
        TimeSpan pos = m.Groups["pct"].Success && duration > TimeSpan.Zero
            ? TimeSpan.FromSeconds(duration.TotalSeconds * double.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture) / 100)
            : TimeSpan.FromSeconds(frameRate > 0 ? frames / frameRate : 0);
        double kbps = m.Groups["kbps"].Success ? double.Parse(m.Groups["kbps"].Value, CultureInfo.InvariantCulture) : 0;
        return new EncodeProgress(pos, duration, fps, frameRate > 0 ? fps / frameRate : 0,
            (long)(kbps * 125 * pos.TotalSeconds), frames, false);
    }

    private static readonly Dictionary<VideoCodec, double[]> NvencQ = new()
    {
        [VideoCodec.H264] = [16, 19, 21, 23, 25, 28, 31, 38],
        [VideoCodec.HEVC] = [18, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.AV1] = [20, 24, 27, 30, 33, 37, 41, 48],
    };

    private static readonly Dictionary<VideoCodec, double[]> QsvIcq = new()
    {
        [VideoCodec.H264] = [18, 20, 22, 24, 26, 29, 32, 38],
        [VideoCodec.HEVC] = [19, 21, 23, 25, 27, 30, 33, 40],
        [VideoCodec.AV1] = [19, 21, 23, 25, 27, 30, 33, 40],
    };

    private static T Pick<T>(int index, params T[] values) => values[Math.Clamp(index, 0, values.Length - 1)];
}
