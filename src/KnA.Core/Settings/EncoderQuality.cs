using KnA.Core.Encoding;

namespace KnA.Core.Settings;

/// <summary>One scene of the test clip as an encoder made it: what it weighs and how close it is to the original (VMAF, 0–100).</summary>
public sealed record QualityPoint(int Scene, double Kbps, double Score);

/// <summary>
/// The most careful steps of one encoder on the test clip, at several weights. <paramref name="Clip"/>: which pictures
/// (<see cref="Queue.QualityClip.Version"/>); <paramref name="Fps"/>: how fast, in Full HD, the start of the programs included.
/// </summary>
public sealed record ProfileQuality(EncoderBackend Backend, int Clip, List<QualityPoint> Points, double Fps);

/// <summary>
/// One encoder against another at the same file size. <paramref name="Points"/>: VMAF points more (or fewer) than the other;
/// <paramref name="Size"/>: how much its files weigh for the same quality (0.8 = a fifth less), null when it cannot be told;
/// <paramref name="Sure"/>: the difference is larger than what the measure can get wrong.
/// </summary>
public sealed record QualityGap(double Points, double? Size, bool Sure)
{
    public bool Better => Sure && Points > 0;
    public bool Worse => Sure && Points < 0;
}

/// <summary>
/// Which encoder is better is asked at the same size: each one makes the clip at several quality levels, which give a line
/// (weight → quality) for every scene, and the lines are compared where they overlap (the idea of the Bjøntegaard delta, with straight
/// lines on a logarithmic scale of weights). One point for each encoder would compare nothing: their levels do not weigh the same.
/// </summary>
public static class EncoderQuality
{
    /// <summary>
    /// Under this many VMAF points the two are called equal. The measure itself errs by far less (x265 against itself at other
    /// levels: 0.05 points; its "slower" against its "medium": 0.4), but a real film is not this clip, and between drawn and
    /// filmed pictures the same two encoders moved by about a point. A difference must also be there in every scene: a tie
    /// otherwise, and the faster card is used as before.
    /// </summary>
    public const double LeastPoints = 1;

    /// <summary>The lines must share at least this much, in doublings of the weight.</summary>
    private const double LeastOverlap = 0.5;
    private const int Steps = 50;

    /// <summary>Null when they cannot be compared: other pictures, a scene missing, weights too far apart.</summary>
    public static QualityGap? Compare(ProfileQuality? one, ProfileQuality? other)
    {
        if (one is null || other is null || one.Clip != other.Clip) return null;
        var scenes = one.Points.Concat(other.Points).Select(p => p.Scene).Distinct().ToList();
        if (scenes.Count == 0) return null;
        var gaps = new List<double>();
        var sizes = new List<double?>();
        foreach (var s in scenes)
        {
            var (a, b) = (Line(one, s), Line(other, s));
            if (Mean(a, b, LeastOverlap) is not { } gap) return null;
            gaps.Add(gap);
            // The same lines read the other way round: the weight a quality needs.
            sizes.Add(Mean(Turned(a), Turned(b), 1));
        }
        double mean = gaps.Average();
        bool sure = Math.Abs(mean) >= LeastPoints && gaps.All(g => Math.Sign(g) == Math.Sign(mean));
        double? size = sizes.All(x => x is not null) ? Math.Pow(2, sizes.Average()!.Value) : null;
        // Both readings must tell the same story, or the percentage would contradict the sentence around it.
        return new QualityGap(mean, size is { } f && Math.Sign(1 - f) == Math.Sign(mean) ? size : null, sure);
    }

    private static List<(double X, double Y)> Line(ProfileQuality q, int scene) =>
        q.Points.Where(p => p.Scene == scene && p.Kbps > 0).Select(p => (X: Math.Log2(p.Kbps), Y: p.Score)).OrderBy(p => p.X).ToList();

    private static List<(double X, double Y)> Turned(List<(double X, double Y)> line) => line.Select(p => (X: p.Y, Y: p.X)).OrderBy(p => p.X).ToList();

    /// <summary>The average height of one line over the other where both are defined; null where they share too little.</summary>
    private static double? Mean(List<(double X, double Y)> a, List<(double X, double Y)> b, double least)
    {
        if (a.Count < 2 || b.Count < 2) return null;
        double from = Math.Max(a[0].X, b[0].X), to = Math.Min(a[^1].X, b[^1].X);
        if (to - from < least) return null;
        return Enumerable.Range(0, Steps).Average(i => from + (to - from) * (i + 0.5) / Steps is var x ? At(a, x) - At(b, x) : 0);
    }

    private static double At(List<(double X, double Y)> line, double x)
    {
        int i = Math.Clamp(line.FindIndex(p => p.X >= x), 1, line.Count - 1);
        var (p, q) = (line[i - 1], line[i]);
        return q.X - p.X < 1e-9 ? q.Y : p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X);
    }
}
