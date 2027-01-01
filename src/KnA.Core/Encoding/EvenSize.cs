using System.Globalization;
using KnA.Core.Media;

namespace KnA.Core.Encoding;

/// <summary>
/// The one rule for pictures with an odd width or height (853x481 from the web). 4:2:0 keeps one colour for every two columns and
/// two rows, 4:2:2 one for every two columns, 4:4:4 one for each pixel: so the first needs both even, the second the width, the
/// third nothing. x264, x265, NVENC, Quick Sync and AMF refuse the rest. VP9 and AV1 can hold an odd size, but hardware decoders
/// get it wrong, so it is not written there either.
/// What is missing is added: the last column and row once more. Nothing is cut, nothing is resampled and the pixels keep their shape;
/// measured in 4:2:0, 4:2:2 and 4:4:4 every source pixel comes out the same, while the resize used before changed the whole picture
/// (42 dB) for one column.
/// </summary>
public static class EvenSize
{
    /// <summary>The size a picture takes for an output in <paramref name="pixelFormat"/> (null = 4:2:0, the delivery codecs).</summary>
    public static (int Width, int Height) For(int width, int height, string? pixelFormat)
    {
        var (x, y) = pixelFormat is null ? (2, 2) : Chroma(pixelFormat);
        return (Up(width, Math.Min(x, 2)), Up(height, Math.Min(y, 2)));
    }

    /// <summary>The same picture with the size it has after <see cref="Filter"/>.</summary>
    public static VideoStream Resized(VideoStream v, int width, int height) => new()
    {
        Index = v.Index, CodecName = v.CodecName, Kind = v.Kind, Width = width, Height = height,
        SampleAspectRatio = v.SampleAspectRatio, FrameRate = v.FrameRate, FrameRateRational = v.FrameRateRational, FrameCount = v.FrameCount,
        VariableFrameRate = v.VariableFrameRate, FieldOrder = v.FieldOrder, Scan = v.Scan, PixelFormat = v.PixelFormat, BitDepth = v.BitDepth,
        Hdr = v.Hdr, ColorTransfer = v.ColorTransfer, ColorPrimaries = v.ColorPrimaries, ColorSpace = v.ColorSpace, ColorRange = v.ColorRange,
        Rotation = v.Rotation,
    };

    /// <summary>
    /// The FFmpeg filters that repeat the edge of <paramref name="v"/> up to the given size. pad alone rounds an odd 4:2:0 picture down
    /// and paints over its last column of colours, so each plane is treated by itself, where nothing is halved
    /// (https://ffmpeg.org/ffmpeg-filters.html#extractplanes, #mergeplanes, #fillborders). mergeplanes does not hand on the
    /// colours the frames declare: they are said again.
    /// </summary>
    public static string Filter(VideoStream v, int width, int height, VideoStream colours)
    {
        string format = v.PixelFormat ?? "yuv420p";
        var (sx, sy) = Chroma(format);
        bool planes = (sx, sy) is (2, 1 or 2) && format.StartsWith("yuv", StringComparison.Ordinal) && !format.StartsWith("yuva", StringComparison.Ordinal)
            && format.Contains('p', StringComparison.Ordinal);
        if (!planes)
        {
            // Not halved: pad is right. A layout of its own (4:1:1, NV12, an alpha channel) is first made into 4:4:4.
            string whole = (sx, sy) == (1, 1) ? "" : $"format={(v.BitDepth > 8 ? "yuv444p10le" : "yuv444p")},";
            return whole + Edge(v.Width, v.Height, width, height);
        }
        string chroma = Edge((v.Width + sx - 1) / sx, (v.Height + sy - 1) / sy, (width + sx - 1) / sx, (height + sy - 1) / sy);
        var said = new List<string>();
        void Say(string name, string? value) { if (value is not null and not ("unknown" or "reserved" or "unspecified")) said.Add(name + "=" + value); }
        Say("range", v.ColorRange ?? colours.ColorRange);
        Say("colorspace", v.ColorSpace ?? colours.ColorSpace);
        Say("color_primaries", v.ColorPrimaries ?? colours.ColorPrimaries);
        Say("color_trc", v.ColorTransfer ?? colours.ColorTransfer);
        return $"format={format},extractplanes=y+u+v[ky][ku][kv];[ky]{Edge(v.Width, v.Height, width, height)}[ky2];[ku]{chroma}[ku2];[kv]{chroma}[kv2];"
            + $"[ky2][ku2][kv2]mergeplanes=map1s=1:map2s=2:format={format}" + (said.Count > 0 ? ",setparams=" + string.Join(':', said) : "");
    }

    private static string Edge(int w, int h, int width, int height) => w == width && h == height ? "null"
        : string.Create(CultureInfo.InvariantCulture, $"pad={width}:{height},fillborders=right={width - w}:bottom={height - h}:mode=smear");

    /// <summary>How many columns and rows share one colour sample (the names of FFmpeg's pixel formats, libavutil/pixdesc.c).</summary>
    internal static (int X, int Y) Chroma(string format) => format switch
    {
        _ when Has(format, "444") || Has(format, "gbr") || Has(format, "rgb") || Has(format, "bgr") || Has(format, "gray") || Has(format, "mono") || Has(format, "ayuv")
            || format is "pal8" or "ya8" or "0rgb" or "argb" or "abgr" => (1, 1),
        _ when Has(format, "422") || format.StartsWith("p21", StringComparison.Ordinal) || format is "nv16" or "y210le" or "y212le" => (2, 1),
        _ when Has(format, "440") => (1, 2),
        _ when Has(format, "411") => (4, 1),
        _ when Has(format, "410") => (4, 4),
        _ => (2, 2),
    };

    private static bool Has(string format, string part) => format.Contains(part, StringComparison.Ordinal);
    private static int Up(int v, int step) => (v + step - 1) / step * step;
}
