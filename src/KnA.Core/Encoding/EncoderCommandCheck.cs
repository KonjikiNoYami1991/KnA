using System.Globalization;
using System.Text.RegularExpressions;
using KnA.Core.Tools;

namespace KnA.Core.Encoding;

/// <summary>
/// The commands KnA writes for an FFmpeg encoder, held against that encoder's own option table ("ffmpeg -h encoder=…":
/// names, ranges, named values, pixel formats). It needs no graphics card, so the encoders of every maker are checked
/// on any machine whose FFmpeg has them compiled in: a mistyped option, a value out of range or a name the encoder
/// does not know is found without the card. What it cannot say is whether the card then encodes well: that is the
/// real encode of the hardware check.
/// </summary>
public static partial class EncoderCommandCheck
{
    /// <summary>Options of the ffmpeg program itself, not of an encoder: nothing to look up.</summary>
    private static readonly HashSet<string> ProgramOptions = ["c", "codec", "q", "qscale", "tag", "vtag", "pix_fmt"];

    /// <summary>
    /// Every command KnA can write for one encoder: each quality level in 8 and 10 bit, then what the editor's fields
    /// add (a bitrate with and without a ceiling, every speed, every tune, keyframe distance, B-frames, lookahead).
    /// </summary>
    public static List<(string Name, List<string> Args)> Commands(VideoCodec codec, EncoderBackend backend, string encoder)
    {
        var list = new List<(string, List<string>)>();
        VideoEncodeRequest Request(QualityLevel q, bool ten) =>
            new(codec, backend, q, ten, codec.IsProfessional() ? ProfileKind.Professional : ProfileKind.UniversalMkv, 24, false) { Encoder = encoder };
        bool[] depths = VideoEncoders.Supports10Bit(codec, backend) && !codec.IsProfessional() ? [false, true] : [false];
        foreach (var ten in depths)
            foreach (var q in Enum.GetValues<QualityLevel>())
                list.Add(($"{q}{(ten ? " 10-bit" : "")}", VideoEncoders.BuildArgs(Request(q, ten))));

        var overrides = new List<(string, EncoderOverrides)>
        {
            ("bitrate", new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 5000 }),
            ("bitrate + maximum", new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 5000, MaxBitrateKbps = 8000 }),
            ("keyframes, B-frames, lookahead", new EncoderOverrides { KeyframeSeconds = 2, BFrames = 2, Lookahead = 20 }),
        };
        if (VideoEncoders.QualityOption(encoder) is { } qo)
        {
            overrides.Add(("best quality value", new EncoderOverrides { RateControl = RateControl.Quality, QualityValue = qo.Min }));
            overrides.Add(("worst quality value", new EncoderOverrides { RateControl = RateControl.Quality, QualityValue = qo.Max }));
        }
        foreach (var speed in VideoEncoders.SpeedOption(encoder)?.Values ?? []) overrides.Add(("speed " + speed, new EncoderOverrides { Speed = speed }));
        foreach (var tune in VideoEncoders.TuneValues(encoder)) overrides.Add(("tune " + tune, new EncoderOverrides { Tune = tune }));
        foreach (var (name, o) in overrides)
        {
            var args = VideoEncoders.BuildArgs(Request(QualityLevel.Normal, false));
            VideoEncoders.ApplyOverrides(args, o, 24);
            list.Add((name, args));
        }
        return list;
    }

    /// <summary>
    /// What the encoder would refuse in <paramref name="args"/> (the list <see cref="VideoEncoders.BuildArgs"/> makes):
    /// empty when every option exists, every number is inside its range, every name is one of the option's values and
    /// the pixel format is one the encoder takes. <paramref name="options"/>: the encoder's own options first, then
    /// the codec-wide ones (<see cref="ToolHelp.FfmpegEncoderAsync"/>).
    /// </summary>
    public static List<string> Problems(IReadOnlyList<string> args, IReadOnlyList<ToolOption> options, IReadOnlyList<string> pixelFormats)
    {
        var problems = new List<string>();
        for (int i = 0; i + 1 < args.Count; i += 2)
        {
            string raw = args[i], value = args[i + 1];
            if (!raw.StartsWith('-')) { problems.Add($"{raw}: not an option"); i--; continue; }
            var name = raw[1..].Split(':')[0];
            if (name == "pix_fmt")
            {
                if (pixelFormats.Count > 0 && !pixelFormats.Contains(value)) problems.Add($"-pix_fmt {value}: the encoder takes {string.Join(' ', pixelFormats)}");
                continue;
            }
            if (ProgramOptions.Contains(name)) continue;
            if (options.FirstOrDefault(o => o.Name == "-" + name) is not { } option) { problems.Add($"{raw}: no such option"); continue; }
            if (Refused(option, value) is { } why) problems.Add($"{raw} {value}: {why}");
        }
        return problems;
    }

    private static string? Refused(ToolOption o, string value)
    {
        switch (o.Argument)
        {
            case "boolean":
                return value is "0" or "1" or "true" or "false" or "auto" ? null : "not a yes / no value";
            case "flags":
                var flags = value.Split(['+', '-'], StringSplitOptions.RemoveEmptyEntries);
                return flags.FirstOrDefault(f => !o.Values.Contains(f)) is { } unknown ? $"no flag \"{unknown}\"" : null;
            case "int" or "int64" or "uint64" or "float" or "double":
                if (o.Values.Contains(value)) return null;
                if (Number(value) is not { } n) return o.Values.Count > 0 ? $"not one of {string.Join(", ", o.Values)}" : "not a number";
                if (Range().Match(o.Description) is { Success: true } r && Limit(r.Groups[1].Value) is { } min && Limit(r.Groups[2].Value) is { } max
                    && (n < min || n > max))
                    return $"outside {r.Groups[1].Value}…{r.Groups[2].Value}";
                return null;
            default:
                return null;   // strings, dictionaries, sizes: the encoder reads them itself
        }
    }

    /// <summary>"23", "18.5", "5000k", "2M": FFmpeg's numbers with their SI suffix.</summary>
    private static double? Number(string text)
    {
        double scale = 1;
        if (text.Length > 1 && text[^1] is 'k' or 'K') (scale, text) = (1e3, text[..^1]);
        else if (text.Length > 1 && text[^1] == 'M') (scale, text) = (1e6, text[..^1]);
        else if (text.Length > 1 && text[^1] == 'G') (scale, text) = (1e9, text[..^1]);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d * scale : null;
    }

    private static double? Limit(string text) => text switch
    {
        "INT_MAX" => int.MaxValue, "INT_MIN" => int.MinValue, "UINT32_MAX" => uint.MaxValue,
        "I64_MAX" => long.MaxValue, "I64_MIN" => long.MinValue, "FLT_MAX" => float.MaxValue, "-FLT_MAX" => float.MinValue,
        "DBL_MAX" => double.MaxValue, "-DBL_MAX" => double.MinValue,
        _ => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
    };

    /// <summary>"Supported pixel formats: nv12 p010le …" of "ffmpeg -h encoder=…"; empty when the encoder names none.</summary>
    public static IReadOnlyList<string> PixelFormats(string help) =>
        help.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Supported pixel formats:", StringComparison.Ordinal)) is { } line
            ? line[(line.IndexOf(':') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];

    [GeneratedRegex(@"\(from (\S+) to (\S+)\)")] private static partial Regex Range();
}
