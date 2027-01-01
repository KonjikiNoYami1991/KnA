using System.Globalization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>
/// The check's videos of every kind: what people really have on their disks (a DVD, a phone's video, something from the web, a
/// camera's or an editor's file), each made here, converted with nothing chosen by hand and then looked at next to its source.
/// </summary>
public sealed partial class HardwareCheck
{
    private const int SourceSeconds = 3;
    /// <summary>
    /// Pictures per second taken from the source; from the result many more, because which frame is on screen at an instant depends
    /// on the rounding of the times: the best one within a tenth of a second counts. The longer side they are compared at.
    /// </summary>
    internal const int LookRate = 4, LookFine = 15;
    private const int LookSide = 192;
    /// <summary>
    /// Mean difference (0-255) allowed between source and result: a good encode of these clips stays under 1, while swapped
    /// colours, a missing turn or half a second of delay are far above (HardwareCheckSourceTests). A full range taken for the
    /// limited one is the nearest, a little over 5; colours two rows too low gave 3.8 on a real card.
    /// </summary>
    internal const double LookTolerance = 3;
    /// <summary>The last comparison's largest difference, for the report.</summary>
    internal double LastLook { get; private set; }

    /// <param name="Name">What it is, for a person.</param>
    /// <param name="Encoder">FFmpeg's encoder that makes it; null: embedded, FFmpeg has none.</param>
    internal sealed record SourceClip(string Name, string File, string? Encoder)
    {
        public string Picture { get; init; } = "1280x720";
        public int Frames { get; init; } = 25;
        public string Filter { get; init; } = "";
        public IReadOnlyList<string> Video { get; init; } = [];
        public IReadOnlyList<string> Audio { get; init; } = [];
        /// <summary>Counter-clockwise degrees written in the file, as a phone does instead of turning the picture.</summary>
        public int Turn { get; init; }
        /// <summary>What the clip must be, or it does not test what it says.</summary>
        public Func<VideoStream, bool> Is { get; init; } = _ => true;
    }

    private const string PhoneColours = "scale=out_range=pc:out_color_matrix=bt601,format=yuv420p,";
    private static readonly string[] PhoneTags = ["-color_range", "pc", "-colorspace", "bt470bg", "-color_primaries", "bt470bg", "-color_trc", "smpte170m"];

    /// <summary>
    /// All from FFmpeg's own encoders except VC-1, which it only reads (ffmpeg.org/general.html, "Video Codecs"): that one was
    /// made with Windows' own encoder from the same test picture (build/make-vc1-sample.cs) and is embedded.
    /// </summary>
    internal static IReadOnlyList<SourceClip> SourceClips() =>
    [
        new(L.T("DVD (MPEG-2, wide picture in narrow pixels)"), "dvd.mpg", "mpeg2video")
        {
            Picture = "1024x576", Filter = "scale=720:576,setsar=64/45,", Video = ["-b:v", "8M", "-maxrate", "9M", "-bufsize", "1835k", "-g", "12", "-bf", "2"],
            Audio = ["-c:a", "ac3", "-b:a", "192k"], Is = v => v is { CodecName: "mpeg2video", SampleAspectRatio: > 1.4 and < 1.45 },
        },
        new(L.T("Phone held upright (turned picture, uneven frames)"), "phone.mp4", "libx264")
        {
            // Now and then a frame is missing, as phones do in poor light; full range and BT.601 colours in HD, as many of them write.
            Frames = 30, Filter = "select='not(eq(mod(n,7),3))'," + PhoneColours, Video = ["-preset", "veryfast", "-crf", "16", .. PhoneTags], Audio = ["-c:a", "aac"], Turn = -90,
            Is = v => v is { Rotation: 90, VariableFrameRate: true, ColorRange: "pc", ColorSpace: "bt470bg" },
        },
        new(L.T("Screen recording (variable frame rate)"), "screen.mp4", "libx264")
        {
            // The first half at 30 frames per second, then 10: as when nothing moves on the screen.
            Frames = 30, Filter = "select='lt(t,1.5)+not(mod(n,3))',", Video = ["-preset", "veryfast", "-crf", "16"], Audio = ["-c:a", "aac"], Is = v => v.VariableFrameRate,
        },
        new(L.T("From the web (VP9, odd size)"), "web.webm", "libvpx-vp9")
        {
            Picture = "854x482", Filter = "format=yuv444p,crop=853:481:0:0:exact=1,", Video = ["-deadline", "realtime", "-cpu-used", "8", "-row-mt", "1", "-b:v", "0", "-crf", "20"], Audio = ["-c:a", "libopus"],
            Is = v => v is { CodecName: "vp9", Width: 853, Height: 481 },
        },
        new(L.T("From the web (AV1)"), "web.mp4", "libsvtav1")
        {
            // The same colours, but read by the card itself: no turn, even frames.
            Filter = PhoneColours, Video = ["-preset", "10", "-crf", "24", .. PhoneTags], Audio = ["-c:a", "aac"], Is = v => v is { CodecName: "av1", ColorRange: "pc", ColorSpace: "bt470bg" },
        },
        new(L.T("Camera or video editing (ProRes 4:2:2)"), "camera.mov", "prores_ks")
        {
            Video = ["-profile:v", "2", "-pix_fmt", "yuv422p10le"], Audio = ["-c:a", "pcm_s16le"], Is = v => v is { CodecName: "prores", BitDepth: 10 },
        },
        new(L.T("Anime (H.264 at 10 bit)"), "anime.mkv", "libx264")
        {
            Video = ["-preset", "veryfast", "-crf", "16", "-pix_fmt", "yuv420p10le"], Audio = ["-c:a", "flac"], Is = v => v is { CodecName: "h264", BitDepth: 10 },
        },
        new(L.T("Old Blu-ray or Windows video (VC-1)"), "check.wmv", null) { Is = v => v.CodecName == "vc1" },
    ];

    internal async Task<string> SourceClipAsync(FfmpegTools t, SourceClip c, CancellationToken ct)
    {
        var folder = Path.Combine(_dir, "sources");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, c.File), made = c.Turn == 0 ? path : Path.Combine(folder, "straight-" + c.File);
        if (c.Encoder is null)
        {
            await File.WriteAllBytesAsync(path, Asset(c.File), ct);
            return path;
        }
        var seconds = SourceSeconds.ToString(CultureInfo.InvariantCulture);
        // The whole picture moves, a sixth of its width every second: a result out of time does not look like its source.
        var move = string.Create(CultureInfo.InvariantCulture, $"scroll=horizontal={1.0 / 6 / c.Frames:0.######},");
        List<string> pixels = c.Video.Contains("-pix_fmt") ? [] : ["-pix_fmt", "yuv420p"];
        await FfmpegAsync(t, ["-f", "lavfi", "-i", $"testsrc2=size={c.Picture}:rate={c.Frames}:duration={seconds}", "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds}",
            "-map", "0:v", "-map", "1:a", "-vf", move + c.Filter + "noise=alls=3:allf=t", "-fps_mode", c.Filter.StartsWith("select", StringComparison.Ordinal) ? "vfr" : "auto",
            "-c:v", c.Encoder!, .. c.Video, .. pixels, .. c.Audio, "-ac", "2", made], ct);
        if (c.Turn != 0) await FfmpegAsync(t, ["-display_rotation:v:0", c.Turn.ToString(CultureInfo.InvariantCulture), "-i", made, "-map", "0", "-c", "copy", path], ct);
        return path;
    }

    private async Task SourceChecksAsync(FfmpegTools t, IReadOnlyList<EncoderBackend> backends, FfmpegCapabilities caps, CancellationToken ct)
    {
        var area = L.T("Videos of every kind");
        var tag = new CheckTag(CheckTopic.Sources);
        var compiled = (await HardwareDetector.DescribeAsync(t.Ffmpeg, false, null, ct)).Encoders;
        foreach (var c in SourceClips())
        {
            if (c.Encoder is { } e && !compiled.Contains(e))
            {
                Add(new CheckResult(area, c.Name, CheckState.Skipped, L.T("this FFmpeg cannot make the test video ({0})", e), 0) { Topic = CheckTopic.Sources });
                continue;
            }
            foreach (var b in backends)
                await StepAsync(area, backends.Count > 1 ? $"{c.Name} · {b.Display()}" : c.Name, async () =>
                {
                    var path = Path.Combine(_dir, "sources", c.File);
                    if (!File.Exists(path)) await SourceClipAsync(t, c, ct);
                    var source = await new MediaProber(t.Ffprobe).ProbeAsync(path, ct);
                    // The sample itself first: a wrong clip must not be blamed on KnA.
                    if (source.PrimaryVideo is not { } v || !c.Is(v)) return (CheckState.Failed, L.T("the test video did not come out as it should") + $" ({source.PrimaryVideo?.CodecName} {source.PrimaryVideo?.Width}x{source.PrimaryVideo?.Height})");
                    var codec = TestDepth(caps, VideoCodec.HEVC, b) is null ? VideoCodec.H264 : VideoCodec.HEVC;
                    bool ten = codec == VideoCodec.HEVC && TestDepth(caps, codec, b) == true;
                    var job = await EncodeAsync(path, Settings(b, codec, ten, EncoderProgram.Auto), new JobEdit(), "source-" + (_results.Count + 1).ToString(CultureInfo.InvariantCulture), ct);
                    _lastLog = job.Log;
                    if (Failure(job) is { } failure) return failure;
                    var result = await new MediaProber(t.Ffprobe).ProbeAsync(job.OutputPath!, ct);
                    var wrong = new List<string>();
                    if (result.PrimaryVideo is not { } r) return (CheckState.Failed, L.T("The file has no video."));
                    int n = await FramesAsync(t, result.Path, ct);
                    var (state, detail) = await VerifyAsync(result.Path, codec, ten, n, r.Width, r.Height, ct);
                    if (state != CheckState.Ok) wrong.Add(detail);
                    if (result.Audio.Count != source.Audio.Count) wrong.Add(L.T("no audio"));
                    await CompareLookAsync(t, wrong, source, result, ct);
                    return Outcome(wrong, $"{v.CodecName} {v.Width}x{v.Height} → {r.CodecName} {r.Width}x{r.Height} (±{LastLook.ToString("0.0", CultureInfo.InvariantCulture)})");
                }, ct, tag with { Backend = b });
        }
    }

    /// <summary>
    /// The result seen next to its source, both as a player shows them (turned, in their own shape, each frame at its time):
    /// same shape, same pictures at the same moments, same length.
    /// </summary>
    internal async Task CompareLookAsync(FfmpegTools t, List<string> wrong, MediaInfo source, MediaInfo result, CancellationToken ct)
    {
        static double Shape(MediaInfo m) => FilterBuilder.Oriented(m.PrimaryVideo!, new VideoFilterSettings()).DisplayAspectRatio;
        double want = Shape(source), got = Shape(result);
        if (Math.Abs(got / want - 1) > 0.015) wrong.Add(string.Create(CultureInfo.InvariantCulture, $"{L.T("the shape of the picture changed")} ({got:0.00} ≠ {want:0.00})"));
        int width = Even(want >= 1 ? LookSide : LookSide * want), height = Even(want >= 1 ? LookSide / want : LookSide), size = width * height * 3;
        static int Even(double x) => Math.Max(2, (int)Math.Round(x / 2) * 2);
        // The frame on screen at each instant, counted from the start of the file (https://ffmpeg.org/ffmpeg-filters.html#fps-1).
        // A video that does not declare its colours is seen as players do, and as KnA's encoders are told: FFmpeg alone takes BT.601
        // at any size, and a right result in HD would be 9 levels away from its source.
        async Task<byte[]> Pictures(MediaInfo m)
        {
            var raw = Path.Combine(_dir, "look.rgb");
            await FfmpegAsync(t, ["-i", m.Path, "-map", "0:v:0", "-vf", $"fps={LookRate * LookFine}:start_time=0:round=up,scale={width}:{height}:flags=area:in_color_matrix={VideoColours.ScaleMatrix(m.PrimaryVideo!)},format=rgb24", "-f", "rawvideo", raw], ct);
            return await File.ReadAllBytesAsync(raw, ct);
        }
        // Both at the fine rate: at four pictures a second a length is only known to a quarter of a second.
        byte[] fine = await Pictures(source), b = await Pictures(result);
        double before = (double)fine.Length / size / LookRate / LookFine, after = (double)b.Length / size / LookRate / LookFine;
        var a = new byte[(fine.Length / size + LookFine - 1) / LookFine * size];
        for (int p = 0; p * size < a.Length; p++) Buffer.BlockCopy(fine, p * LookFine * size, a, p * size, size);
        if (Math.Abs(before - after) > 0.3) wrong.Add(string.Create(CultureInfo.InvariantCulture, $"{L.T("the length changed")} ({after:0.0} s ≠ {before:0.0} s)"));
        var worst = LookDifference(a, b, size);
        LastLook = worst;
        if (worst > LookTolerance) wrong.Add(L.T("the picture is not the same as in the original") + string.Create(CultureInfo.InvariantCulture, $" ({worst:0.0} / 255)"));
    }

    /// <summary>
    /// The largest mean difference between a picture of the source and the result at that moment, give or take a tenth of a
    /// second; nothing to compare is the largest of all.
    /// </summary>
    internal static double LookDifference(byte[] source, byte[] result, int size)
    {
        const int reach = LookRate * LookFine / 10;
        int last = result.Length / size - 1;
        double worst = last < 0 || source.Length < size ? 255 : 0;
        for (int p = 0; p < source.Length / size && p * LookFine <= last; p++)
        {
            long least = long.MaxValue;
            for (int q = Math.Max(0, p * LookFine - reach); q <= Math.Min(last, p * LookFine + reach); q++)
            {
                long sum = 0;
                for (int i = 0; i < size; i++) sum += Math.Abs(source[p * size + i] - result[q * size + i]);
                least = Math.Min(least, sum);
            }
            worst = Math.Max(worst, (double)least / size);
        }
        return worst;
    }
}
