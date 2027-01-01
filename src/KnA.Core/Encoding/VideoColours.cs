using KnA.Core.Media;

namespace KnA.Core.Encoding;

/// <summary>
/// The colours an SDR video is encoded with, as NVEncC / QSVEncC / VCEEncC take them: what the source declares, and for
/// what it leaves out the guess every player makes. The picture is not converted, so a wrong tag is a wrong colour.
/// </summary>
public static class VideoColours
{
    // The names both FFprobe and the encoders know (--colormatrix, --colorprim, --transfer in VCEEncC_Options.en.md).
    private static readonly HashSet<string> Matrices = ["bt709", "smpte170m", "bt470bg", "smpte240m", "fcc", "bt2020nc", "bt2020c"];
    private static readonly HashSet<string> Primaries = ["bt709", "smpte170m", "bt470m", "bt470bg", "smpte240m", "film", "bt2020"];
    private static readonly HashSet<string> Transfers = ["bt709", "smpte170m", "bt470m", "bt470bg", "smpte240m", "linear", "log100", "log316",
        "iec61966-2-4", "bt1361e", "iec61966-2-1", "bt2020-10", "bt2020-12", "smpte428"];

    /// <summary>A size players take for BT.709 when nothing is declared (mpv's mp_csp_guess_colorspace, video/csputils.c).</summary>
    public static bool IsHd(VideoStream v) => v.Width >= 1280 || v.Height > 576 || v.Height == 0;

    /// <summary>The matrix the picture was made with: declared, or guessed from the size.</summary>
    public static string Matrix(VideoStream v) => v.ColorSpace is { } m && Matrices.Contains(m) ? m : IsHd(v) ? "bt709" : "smpte170m";

    /// <summary>The same for FFmpeg's scale filter (in_color_matrix, https://ffmpeg.org/ffmpeg-filters.html#scale-1).</summary>
    public static string ScaleMatrix(VideoStream v) => Matrix(v) switch { "bt2020nc" or "bt2020c" => "bt2020", var m => m };

    public static bool FullRange(VideoStream v) => v.ColorRange == "pc";

    /// <summary>--colorprim, --transfer, --colormatrix, --colorrange.</summary>
    public static IReadOnlyList<string> RigayaArgs(VideoStream v, bool fullRange)
    {
        var matrix = Matrix(v);
        // What is not declared follows the matrix.
        string guess = matrix switch { "bt709" => "bt709", "bt470bg" => "bt470bg", "smpte240m" => "smpte240m", "bt2020nc" or "bt2020c" => "bt2020", _ => "smpte170m" };
        string transfer = guess switch { "bt470bg" => "smpte170m", "bt2020" => "bt2020-10", _ => guess };
        return ["--colorprim", v.ColorPrimaries is { } p && Primaries.Contains(p) ? p : guess,
            "--transfer", v.ColorTransfer is { } t && Transfers.Contains(t) ? t : transfer,
            "--colormatrix", matrix, "--colorrange", fullRange ? "full" : "limited"];
    }
}
