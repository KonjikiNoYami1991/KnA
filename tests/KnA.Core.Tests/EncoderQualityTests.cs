using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Which encoder makes the better picture is asked at the same file size, and only a clear answer counts.</summary>
public class EncoderQualityTests
{
    private static readonly double[] Weights = [8000, 4000, 2000, 1000];

    /// <summary>An encoder that gains six points for every doubling of the weight; <paramref name="better"/>: its points above the plain one.</summary>
    internal static ProfileQuality Line(EncoderBackend b, double better, double weight = 1, Func<int, double>? scene = null) => new(b, QualityClip.Version,
        [.. from w in Weights from s in Enumerable.Range(0, QualityClip.Scenes) select new QualityPoint(s, w * weight, 70 + 6 * Math.Log2(w * weight / 1000) + (scene?.Invoke(s) ?? better))], 24);

    [Fact]
    public void Bigger_files_alone_are_not_a_better_picture()
    {
        // The same encoder at other levels: every one of its files scores higher, and it is no better.
        var gap = EncoderQuality.Compare(Line(EncoderBackend.Nvenc, 0, weight: 1.7), Line(EncoderBackend.Amf, 0))!;
        Assert.Equal(0, gap.Points, 6);
        Assert.False(gap.Better || gap.Worse);
    }

    [Fact]
    public void A_better_picture_at_the_same_size_is_seen_and_told_as_size()
    {
        var gap = EncoderQuality.Compare(Line(EncoderBackend.Nvenc, 6), Line(EncoderBackend.Amf, 0, weight: 1.3))!;
        Assert.True(gap.Better);
        Assert.Equal(6, gap.Points, 6);
        Assert.Equal(0.5, gap.Size!.Value, 6);
        var back = EncoderQuality.Compare(Line(EncoderBackend.Amf, 0), Line(EncoderBackend.Nvenc, 6))!;
        Assert.True(back.Worse);
        Assert.Equal(2, back.Size!.Value, 6);
    }

    [Fact]
    public void Within_the_error_or_against_one_scene_nobody_wins()
    {
        Assert.False(EncoderQuality.Compare(Line(EncoderBackend.Nvenc, 0.9), Line(EncoderBackend.Amf, 0))!.Sure);
        Assert.False(EncoderQuality.Compare(Line(EncoderBackend.Nvenc, 0, scene: s => s == 0 ? -1 : 5), Line(EncoderBackend.Amf, 0))!.Sure);
    }

    [Fact]
    public void What_cannot_be_compared_is_not()
    {
        var one = Line(EncoderBackend.Nvenc, 6);
        Assert.Null(EncoderQuality.Compare(one, null));
        Assert.Null(EncoderQuality.Compare(one, Line(EncoderBackend.Amf, 0) with { Clip = QualityClip.Version + 1 }));
        Assert.Null(EncoderQuality.Compare(one, Line(EncoderBackend.Amf, 0, weight: 20)));
        Assert.Null(EncoderQuality.Compare(one, one with { Points = one.Points.Where(p => p.Scene > 0).ToList() }));
        Assert.Null(EncoderQuality.Compare(one, one with { Points = [] }));
    }

    [Fact]
    public void The_clip_is_the_same_everywhere_and_moves()
    {
        byte[] a = new byte[320 * 180 * 3 / 2], b = new byte[a.Length], c = new byte[a.Length];
        new QualityClip(320, 180).Draw(40, a);
        new QualityClip(320, 180).Draw(40, b);
        new QualityClip(320, 180).Draw(41, c);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        // Limited range, and a night that is dark.
        Assert.All(a, v => Assert.InRange(v, 16, 240));
        new QualityClip(320, 180).Draw(0, c);
        Assert.InRange(c.Take(320 * 180).Average(v => (double)v), 20, 70);
    }

    [FfmpegFact]
    public async Task An_encoder_is_measured_at_four_weights()
    {
        var dir = Directory.CreateTempSubdirectory("kna-same-size-").FullName;
        try
        {
            var tools = FfmpegLocator.Locate(null, dir)!;
            if (!(await ToolHelp.FfmpegFiltersAsync(tools.Ffmpeg, default)).Any(f => f.Name == "libvmaf")) Assert.Skip("This FFmpeg has no libvmaf.");
            using var check = new HardwareCheck(new SettingsStore(Path.Combine(dir, "data")), dir, TextWriter.Null);
            await check.RunQualityAsync(new QualityClip(640, 360));
            var r = Assert.Single(check.Results);
            Assert.True(r.State == CheckState.Ok, r.Detail + r.Log);
            var q = r.Quality!;
            Assert.Equal(4 * QualityClip.Scenes, q.Points.Count);
            Assert.True(q.Fps > 0);
            // Scene by scene, a lighter file is a worse picture: sizes and scores belong to the same pictures.
            foreach (var s in q.Points.GroupBy(p => p.Scene))
            {
                Assert.Equal(s.OrderByDescending(p => p.Kbps), s);
                Assert.Equal(s.OrderByDescending(p => p.Score), s);
            }
            Assert.Equal(0, EncoderQuality.Compare(q, q)!.Points);
        }
        finally { Directory.Delete(dir, true); }
    }
}
