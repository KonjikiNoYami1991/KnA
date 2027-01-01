using System.Globalization;
using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;

namespace KnA.Core.Queue;

/// <summary>
/// Whether an encoded video lasts as long as its source: the times of the first and the last frames of both, read at the two
/// ends of the files. An encoder that reads the source itself can lose them (uneven frames) and still say that all went well.
/// </summary>
internal static class VideoLength
{
    /// <param name="Seconds">From the first frame kept to the last.</param>
    /// <param name="Tolerance">Half a second, and the time the last picture stays on the screen.</param>
    internal sealed record Wanted(double Seconds, double Tolerance);

    /// <summary>What the video must last, or null where the source does not say: a script, a disc, a stream, times that jump.</summary>
    internal static async Task<Wanted?> WantedAsync(string ffprobe, string file, MediaInfo media, JobEdit edit, double delay, CancellationToken ct)
    {
        if (Frameserver.KindOf(file) != FrameserverKind.None || Media.Discs.DiscSource.IsTitlePath(file) || Remote.StreamRelay.IsStreamed(file) || media.PrimaryVideo is not { } v) return null;
        if (edit.IsTrimmed && v.VariableFrameRate) return null;   // where the cut falls between two frames is not known
        if (await EndsAsync(ffprobe, file, v.Index, media.StartTime, media.Duration.TotalSeconds, ct) is not { } e) return null;
        double first = e.First - media.StartTime, last = e.Last - media.StartTime, length = media.Duration.TotalSeconds;
        // Joined recordings start their times over: the file's own length is then another one.
        if (last <= first || Math.Abs(last - length) > Math.Max(2, length / 100)) return null;
        var parts = edit.KeptParts(length + Math.Max(0, delay));
        double seconds = parts.Count == 0 ? last - first
            : parts.Sum(p => Math.Max(0, Math.Min(p.End - delay, last) - Math.Max(p.Start - delay, first)));
        return new Wanted(seconds, 0.5 + e.Stays);
    }

    /// <summary>The seconds of <paramref name="file"/>, when they are not those wanted after the <paramref name="done"/> of an earlier run; null = right or not known.</summary>
    internal static async Task<double?> DiffersAsync(string ffprobe, string file, Wanted wanted, double done, CancellationToken ct)
    {
        double length = 0;
        try { length = (await new MediaProber(ffprobe).ProbeAsync(file, ct)).Duration.TotalSeconds; }
        catch (InvalidOperationException) { return null; }
        if (await EndsAsync(ffprobe, file, 0, 0, length, ct) is not { } e) return null;
        double got = e.Last - e.First;
        return Math.Abs(got - (wanted.Seconds - done)) > wanted.Tolerance ? got : null;
    }

    private static async Task<(double First, double Last, double Stays)?> EndsAsync(string ffprobe, string file, int stream, double begin, double length, CancellationToken ct)
    {
        if (length <= 0) return null;
        static double? Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        async Task<List<(double Time, double Stays)>> Read(string interval)
        {
            var r = await ProcessRunner.RunAsync(ffprobe, ["-v", "error", "-select_streams", stream.ToString(CultureInfo.InvariantCulture), "-read_intervals", interval,
                "-show_entries", "packet=pts_time,dts_time,duration_time", "-of", "default=nk=0:nw=1", file], timeout: TimeSpan.FromMinutes(2), ct: ct);
            var list = new List<(double, double)>();
            double? pts = null, dts = null;
            // One packet = its three lines, the duration last. Without its own time (.wmv) the decoding one.
            foreach (var line in r.StdOut.Split('\n'))
                if (line.Trim().Split('=') is [var key, var value])
                {
                    if (key == "pts_time") pts = Number(value);
                    else if (key == "dts_time") dts = Number(value);
                    else if (key == "duration_time") { if ((pts ?? dts) is { } t) list.Add((t, Number(value) ?? 0)); pts = dts = null; }
                }
            return list;
        }
        // The first packets: enough for the frames shown before the one decoded first.
        var head = await Read("%+#40");
        if (head.Count == 0) return null;
        // Seeking goes to the keyframe before; short files and those whose video ends early are read from further back.
        foreach (double back in (double[])[10, 120])
        {
            var tail = await Read(length <= back ? "%" : CommandBuilder.Sec(begin + length - back) + "%");
            if (tail.Count > 0) { var last = tail.MaxBy(p => p.Time); return (head.Min(p => p.Time), last.Time, last.Stays); }
        }
        return null;
    }
}
