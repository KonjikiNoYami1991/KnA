using System.Diagnostics;
using System.Globalization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>Which encoder of this computer makes the better picture at the same file size (<see cref="EncoderQuality"/>).</summary>
public sealed partial class HardwareCheck
{
    /// <summary>
    /// The quality levels measured: every encoder's weights then overlap, whatever its own scale, and the line between them is
    /// not drawn on too few points.
    /// </summary>
    private static readonly QualityLevel[] MeasuredLevels = [QualityLevel.VeryHigh, QualityLevel.AboveNormal, QualityLevel.BelowNormal, QualityLevel.VeryLow];

    /// <summary>A processor slower than this with ordinary steps would be busy for minutes with its most careful ones.</summary>
    private const double QualityProcessorFps = 25;
    private const double QualitySlowSeconds = 30;

    /// <summary>
    /// No Enhancement Gain: VMAF's own variant for judging encoders, which does not reward a picture made sharper than the
    /// original (Netflix/vmaf, resource/doc/models: "codec evaluation-friendly"). It is inside libvmaf since version 2.
    /// </summary>
    private const string QualityModel = "version=vmaf_v0.6.1neg";

    private static bool Comparable(EncoderBackend b, FfmpegCapabilities caps) => caps.IsUsable(VideoCodec.HEVC, b, true);

    private async Task QualityChecksAsync(FfmpegTools t, IReadOnlyList<EncoderBackend> backends, FfmpegCapabilities caps, CancellationToken ct)
    {
        var area = L.T("Quality at the same file size");
        var list = backends.Where(b => Comparable(b, caps) && (b != EncoderBackend.Software
            || _results.LastOrDefault(r => r is { Topic: CheckTopic.Speed, Backend: EncoderBackend.Software, Uhd: false })?.Fps >= QualityProcessorFps)).ToList();
        if (list.Count < 2)
        {
            Add(new CheckResult(area, L.T("Comparison"), CheckState.Skipped, L.T("only one encoder here makes HEVC at 10 bit in a bearable time: nothing to compare it with"), 0));
            return;
        }
        var compare = await QualityCheck.CompareToolAsync(_queue, t, ct);
        if (compare.Metric != "VMAF")
        {
            Add(new CheckResult(area, L.T("Comparison"), CheckState.Skipped, L.T("this FFmpeg cannot measure VMAF"), 0));
            return;
        }
        string? clip = null;
        await StepAsync(area, L.T("Test clip"), async () =>
        {
            var path = Path.Combine(_dir, "quality.mkv");
            await new QualityClip().WriteAsync(t.Ffmpeg, path, ct);
            clip = path;
            return (CheckState.Ok, L.T("three drawn scenes: night, movement, close-up"));
        }, ct);
        if (clip is null) return;
        var speeds = MachineProfiles.From(_results);
        foreach (var b in list) await QualityStepAsync(t, compare.Ffmpeg, b, clip, MachineProfiles.Steps(MachineProfiles.Best, b, speeds), ct);
    }

    private Task QualityStepAsync(FfmpegTools t, string vmaf, EncoderBackend b, string clip, string steps, CancellationToken ct) =>
        StepAsync(L.T("Quality at the same file size"), b.Display(), async () =>
        {
            var s = MachineProfiles.Settings(MachineProfiles.Best, b, true, steps) with { Subtitles = SubtitleMode.None, VideoFilters = new VideoFilterSettings { AutoCrop = false } };
            // FFmpeg's encoders take their speed from the quality level: here only the weight may change, not the care.
            if (s.Encoder.Speed is null && !RigayaEncoders.Wanted(s))
                s = s with { Encoder = s.Encoder with { Speed = VideoEncoders.AutoValues(new VideoEncodeRequest(s.Codec, b, s.Quality, true, s.Profile, QualityClip.Rate, false)).Speed } };
            var points = new List<QualityPoint>();
            double seconds = 0;
            foreach (var level in MeasuredLevels)
            {
                var job = await EncodeAsync(clip, s with { Quality = level }, new JobEdit(), $"quality-{b}-{level}", ct);
                _lastLog = job.Log;
                if (job.Status is not (JobStatus.Done or JobStatus.Warning) || job.OutputPath is null) throw new InvalidOperationException(job.Message ?? job.Status.ToString());
                var took = (job.FinishedAt - job.StartedAt)?.TotalSeconds ?? 0;
                seconds += took;
                if (took > QualitySlowSeconds) return (CheckState.Skipped, L.T("too slow with its most careful steps: not measured"));
                points.AddRange(await MeasureAsync(t, vmaf, job.OutputPath, clip, ct));
                try { File.Delete(job.OutputPath); } catch (IOException) { }
            }
            _lastQuality = new ProfileQuality(b, QualityClip.Version, points, MeasuredLevels.Length * QualityClip.Frames / Math.Max(0.05, seconds));
            return (CheckState.Ok, string.Join(" · ", points.Chunk(QualityClip.Scenes).Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Average(p => p.Kbps):0} kb/s: VMAF {c.Average(p => p.Score):0.0}"))));
        }, ct, new CheckTag(CheckTopic.Technical, b));

    /// <summary>The weight and the quality of each scene. The pictures are matched by number: two containers may round their times differently.</summary>
    internal async Task<List<QualityPoint>> MeasureAsync(FfmpegTools t, string vmaf, string file, string clip, CancellationToken ct)
    {
        var packets = await ProcessRunner.RunAsync(t.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,size", "-of", "csv=p=0", file], timeout: TimeSpan.FromMinutes(1), ct: ct);
        var sizes = packets.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(','))
            .Select(f => (Time: double.Parse(f[0], CultureInfo.InvariantCulture), Bytes: long.Parse(f[1], CultureInfo.InvariantCulture))).OrderBy(p => p.Time).Select(p => p.Bytes).ToList();
        if (sizes.Count != QualityClip.Frames) throw new InvalidOperationException($"{sizes.Count} frames ≠ {QualityClip.Frames}");
        var log = $"quality-{Guid.NewGuid():N}.json";
        string same = "format=yuv420p10le,setpts=N/24/TB";
        var r = await ProcessRunner.RunAsync(vmaf, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-i", clip, "-lavfi",
            $"[0:v]{same}[d];[1:v]{same}[r];[d][r]libvmaf=model='{QualityModel}':log_fmt=json:log_path={log}:n_threads={Math.Clamp(Environment.ProcessorCount, 1, 32).ToString(CultureInfo.InvariantCulture)}",
            "-f", "null", "-"], workingDirectory: _dir, timeout: TimeSpan.FromMinutes(5), ct: ct);
        if (r.ExitCode != 0) throw new InvalidOperationException(JobRunner.LastError(r.StdErr) ?? $"FFmpeg exit {r.ExitCode}");
        var scores = QualityCheck.VmafFrames(await File.ReadAllTextAsync(Path.Combine(_dir, log), ct));
        if (scores.Count != QualityClip.Frames) throw new InvalidOperationException($"VMAF: {scores.Count} frames ≠ {QualityClip.Frames}");
        const int n = QualityClip.SceneFrames;
        return Enumerable.Range(0, QualityClip.Scenes).Select(i => new QualityPoint(i,
            Math.Round(sizes.Skip(i * n).Take(n).Sum() * 8 / 1000.0 * QualityClip.Rate / n, 1), Math.Round(scores.Skip(i * n).Take(n).Average(), 2))).ToList();
    }

    private ProfileQuality? _lastQuality;

    /// <summary>The measure alone, on the processor with a small clip and quick steps (tests).</summary>
    internal async Task RunQualityAsync(QualityClip pictures, CancellationToken ct = default)
    {
        await _queue.DetectHardwareAsync(null, ct);
        var t = _queue.Tools!;
        var clip = Path.Combine(_dir, "quality.mkv");
        await pictures.WriteAsync(t.Ffmpeg, clip, ct);
        await QualityStepAsync(t, (await QualityCheck.CompareToolAsync(_queue, t, ct)).Ffmpeg, EncoderBackend.Software, clip, MachineProfiles.Fast, ct);
    }
}
