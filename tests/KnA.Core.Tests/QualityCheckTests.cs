using KnA.Core.Encoding;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>Quality check: encoded samples compared with a lossless reference (VMAF, or SSIM without libvmaf).</summary>
public sealed class QualityCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-quality-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Vmaf_log_and_ssim_line_are_read()
    {
        const string json = """
            { "version": "3.0.0", "frames": [ { "frameNum": 0, "metrics": { "vmaf": 97.5 } }, { "frameNum": 1, "metrics": { "vmaf": 88.25 } } ],
              "pooled_metrics": { "vmaf": { "min": 88.25, "max": 97.5, "mean": 92.875, "harmonic_mean": 92.6 } } }
            """;
        Assert.Equal((92.875, 88.25), QualityCheck.ParseVmaf(json));
        var ssim = QualityCheck.ParseSsim("[Parsed_ssim_4 @ 0x5] SSIM Y:0.991234 (20.5) U:0.995 (23.1) V:0.996 (24.0) All:0.992851 (21.4)\n");
        Assert.Equal(0.992851, ssim.Score, 6);
        Assert.Throws<InvalidOperationException>(() => QualityCheck.ParseSsim("nothing"));
    }

    [Fact]
    public void The_graph_brings_the_encode_to_the_reference_size_with_the_distorted_input_first()
    {
        var vmaf = QualityCheck.Graph("VMAF", 1920, 1080, true, "vmaf0.json");
        Assert.StartsWith("[0:v]scale=1920:1080:flags=bicubic,format=yuv420p10le", vmaf);
        Assert.Contains("[d][r]libvmaf=log_fmt=json:log_path=vmaf0.json", vmaf);
        Assert.EndsWith("[d][r]ssim", QualityCheck.Graph("SSIM", 640, 360, false, null));
    }

    [Fact]
    public void The_reference_keeps_the_picture_and_the_hdr_decision_but_not_the_size()
    {
        var s = new JobSettings { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Backend = EncoderBackend.Nvenc, Resolution = 720,
            VideoFilters = new VideoFilterSettings { Denoise = FilterStrength.Light },
            Encoder = new EncoderOverrides { RateControl = RateControl.TargetSize, TargetSizeMB = 20 } };
        var r = QualityCheck.Reference(s, HdrAction.ToneMap);
        Assert.Equal((VideoCodec.HEVC, EncoderBackend.Software, 0, HdrMode.ToneMapSdr), (r.Codec, r.Backend, r.Resolution, r.Hdr));
        Assert.Equal(FilterStrength.Light, r.VideoFilters.Denoise);
        Assert.Contains("lossless=1", r.Encoder.Extra);
        Assert.Equal(RateControl.Auto, r.Encoder.RateControl);
    }

    [Fact]
    public async Task A_better_quality_level_scores_higher_on_real_samples()
    {
        var tools = FfmpegLocator.Locate(null, _dir);
        if (tools is null) return;
        var src = Path.Combine(_dir, "q.mkv");
        var g = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=24",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", src]);
        Assert.Equal(0, g.ExitCode);
        using var q = new QueueService(new SettingsStore(Path.Combine(_dir, "data")), restoreQueue: false);
        q.Settings.VapourSynthForEncodes = false;
        var good = new JobSettings { Profile = ProfileKind.Streaming, Codec = VideoCodec.H264, Quality = QualityLevel.VeryHigh, Resolution = 0, Subtitles = SubtitleMode.None };
        var job = Assert.Single(q.AddPaths([src], good));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (job.Media is null && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(50);

        var high = await QualityCheck.RunAsync(q, job, good, job.Edit, samples: 2, sampleSeconds: 2);
        var low = await QualityCheck.RunAsync(q, job, good with { Encoder = new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 60 } }, job.Edit, samples: 2, sampleSeconds: 2);
        Assert.Equal(2, high.Samples.Count);
        Assert.True(high.Score > low.Score, $"{high.Describe()} vs {low.Describe()}");
        Assert.InRange(high.Score, high.IsVmaf ? 80 : 0.9, high.IsVmaf ? 100 : 1);
        Assert.True(low.VideoKbps < high.VideoKbps);
        Assert.False(string.IsNullOrWhiteSpace(high.Describe()));
    }
}
