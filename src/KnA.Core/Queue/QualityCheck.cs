using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>One measured sample: where it is, its score and what it weighs.</summary>
public sealed record QualitySample(double Start, double Seconds, double Score, double Worst, long Bytes);

/// <summary>Result of a quality check: VMAF (0–100) when the FFmpeg build has libvmaf, SSIM (0–1) otherwise.</summary>
public sealed record QualityReport(string Metric, double Score, double Worst, double VideoKbps, IReadOnlyList<QualitySample> Samples, string? Note)
{
    public bool IsVmaf => Metric == "VMAF";

    /// <summary>A rule of thumb for the number (the usual VMAF / SSIM readings, not a promise).</summary>
    public string Verdict => IsVmaf
        ? Score >= 95 ? L.T("indistinguishable from the source") : Score >= 90 ? L.T("excellent") : Score >= 80 ? L.T("good")
          : Score >= 70 ? L.T("fair: visible losses") : L.T("poor: clearly damaged")
        : Score >= 0.99 ? L.T("indistinguishable from the source") : Score >= 0.98 ? L.T("excellent") : Score >= 0.95 ? L.T("good")
          : Score >= 0.90 ? L.T("fair: visible losses") : L.T("poor: clearly damaged");

    private string F(double v) => v.ToString(IsVmaf ? "0.0" : "0.0000", CultureInfo.CurrentCulture);

    public string Describe() =>
        L.T("{0} {1} ({2}); worst sample {3}; video ≈ {4} kb/s, measured on {5} samples of {6} s.",
            Metric, F(Score), Verdict, F(Worst), Math.Round(VideoKbps), Samples.Count,
            Samples.Count > 0 ? Math.Round(Samples.Average(s => s.Seconds), 1) : 0)
        + (Note is { Length: > 0 } n ? " " + n : "");
}

/// <summary>
/// Quality check (Pro): a few seconds spread over the kept part are encoded exactly as the job will (filters, encoder,
/// quality or size), and the same seconds are rendered losslessly before the encoder at the original size (same
/// filters, crop, deinterlacing and HDR handling) as the reference. The encoded pieces are brought back to the
/// reference size and compared frame by frame: VMAF with FFmpeg's libvmaf filter (first input distorted, second
/// reference: FFmpeg's filters documentation), SSIM where the build lacks it. The number tells what the encoder and
/// the resize lose, so presets, quality levels, sizes and filter settings can be compared with a figure.
/// </summary>
public static class QualityCheck
{
    public static async Task<QualityReport> RunAsync(QueueService queue, QueueJob job, JobSettings settings, JobEdit edit,
        int samples = 3, double sampleSeconds = 5, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var tools = queue.Tools ?? throw new InvalidOperationException(L.T("FFmpeg was not found. Configure it in Settings."));
        if (job.Media is null) throw new InvalidOperationException(L.T("The file has not been analysed yet."));
        if (!settings.ProfileDefinition.EncodesVideo) throw new InvalidOperationException(L.T("This profile does not encode the video."));

        var (sampleSettings, note) = SizeEstimator.ForSamples(settings);
        var baseCtx = JobRunner.BuildContext(job, queue.Settings, tools, queue.Store.DataDirectory) with { Settings = sampleSettings, Edit = edit };
        baseCtx = SizePlanner.Resolve(baseCtx);
        var probe = CommandBuilder.Compile(baseCtx);
        if (probe.HasErrors) throw new InvalidOperationException(probe.Issues.First(x => x.IsError).Message);
        var refCtx = baseCtx with { Settings = Reference(sampleSettings, probe.Hdr.Action) };

        var compare = await CompareToolAsync(queue, tools, ct);
        var parts = edit.KeptParts(job.Media.Duration.TotalSeconds);
        if (parts.Count == 0) parts = [(0, job.Media.Duration.TotalSeconds)];
        double total = parts.Sum(p => p.End - p.Start);
        if (total < 1) throw new InvalidOperationException(L.T("The kept part is too short to estimate."));
        samples = Math.Clamp((int)(total / sampleSeconds / 3), 1, samples);
        var dir = Path.Combine(queue.Store.TempDirectory, "quality-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var results = new List<QualitySample>();
        try
        {
            var group = new ProcessGroup();
            using var reg = ct.Register(group.KillAll);
            for (int i = 0; i < samples; i++)
            {
                double at = total * (i + 0.5) / samples;
                double start = SizeEstimator.At(parts, at), end = Math.Min(start + sampleSeconds, SizeEstimator.At(parts, Math.Min(total, at + sampleSeconds)) + 0.0001);
                if (end - start < 0.5) continue;
                progress?.Report(L.T("Sample {0} of {1}: encoding…", i + 1, samples));
                var dis = Path.Combine(dir, $"d{i}.mkv");
                await EncodeAsync(queue, tools, group, baseCtx, start, end, dis, dir, ct);
                progress?.Report(L.T("Sample {0} of {1}: reference…", i + 1, samples));
                var reference = Path.Combine(dir, $"r{i}.mkv");
                await EncodeAsync(queue, tools, group, refCtx, start, end, reference, dir, ct);
                progress?.Report(L.T("Sample {0} of {1}: comparing…", i + 1, samples));
                var (score, worst) = await CompareAsync(compare, tools, dis, reference, dir, i, ct);
                results.Add(new QualitySample(start, end - start, score, worst, new FileInfo(dis).Length));
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        if (results.Count == 0) throw new InvalidOperationException(L.T("The kept part is too short to estimate."));
        double seconds = results.Sum(r => r.Seconds);
        double mean = results.Sum(r => r.Score * r.Seconds) / seconds;
        double kbps = results.Sum(r => r.Bytes) * 8 / 1000.0 / seconds;
        if (compare.Metric == "SSIM")
            note = (note is null ? "" : note + " ") + L.T("This FFmpeg build has no libvmaf: SSIM is measured instead (1 = identical).");
        return new QualityReport(compare.Metric, mean, results.Min(r => r.Worst), kbps, results, note);
    }

    /// <summary>
    /// The reference: the same picture before the encoder, lossless (x265 lossless, 10-bit), at the original size; the
    /// HDR decision of the real encode is kept (tone-mapped there = tone-mapped here), so both sides show the same light.
    /// </summary>
    internal static JobSettings Reference(JobSettings s, HdrAction hdr) => s with
    {
        Profile = ProfileKind.UniversalMkv,
        Codec = VideoCodec.HEVC,
        Backend = EncoderBackend.Software,
        TenBit = true,
        Container = "mkv",
        Resolution = 0,
        Upscale = new UpscaleSettings(),
        Chunks = new ChunkSettings(),
        Hdr = hdr == HdrAction.ToneMap ? HdrMode.ToneMapSdr : hdr == HdrAction.Preserve ? HdrMode.Preserve : s.Hdr,
        Encoder = new EncoderOverrides { Program = EncoderProgram.FFmpeg, Speed = "ultrafast", Extra = "-x265-params lossless=1" },
    };

    private static async Task EncodeAsync(QueueService queue, FfmpegTools tools, ProcessGroup group, CompileContext ctx,
        double start, double end, string output, string dir, CancellationToken ct)
    {
        var c = CommandBuilder.Compile(ctx with { Chunk = new ChunkRequest(start, end), ForcedOutputPath = output });
        if (c.HasErrors) throw new InvalidOperationException(c.Issues.First(x => x.IsError).Message);
        var err = new System.Text.StringBuilder();
        int exit = await JobRunner.RunStreamingAsync(tools.Ffmpeg, c.Plan.Arguments, dir, group, queue.Settings.Priority, c.Pipe, tools.VsPipe,
            null, line => { if (err.Length < 8000) err.AppendLine(line); }, ct);
        ct.ThrowIfCancellationRequested();
        if (exit != 0 || !File.Exists(output)) throw new InvalidOperationException(JobRunner.LastError(err.ToString()) ?? $"FFmpeg exit {exit}");
    }

    internal sealed record CompareTool(string Ffmpeg, string Metric);

    /// <summary>An FFmpeg build with libvmaf (the main one or a custom one), else the main one with SSIM.</summary>
    internal static async Task<CompareTool> CompareToolAsync(QueueService queue, FfmpegTools tools, CancellationToken ct)
    {
        foreach (var ff in new[] { tools.Ffmpeg }.Concat(queue.Settings.CustomFfmpegBuilds).Where(File.Exists).Distinct())
        {
            try
            {
                if ((await ToolHelp.FfmpegFiltersAsync(ff, ct)).Any(f => f.Name == "libvmaf")) return new CompareTool(ff, "VMAF");
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
        }
        return new CompareTool(tools.Ffmpeg, "SSIM");
    }

    /// <summary>The filter graph: the encoded piece scaled to the reference size, both in the same pixel format.</summary>
    internal static string Graph(string metric, int width, int height, bool tenBit, string? logPath)
    {
        string fmt = tenBit ? "yuv420p10le" : "yuv420p";
        string head = $"[0:v]scale={width}:{height}:flags=bicubic,format={fmt},setpts=PTS-STARTPTS[d];[1:v]format={fmt},setpts=PTS-STARTPTS[r];[d][r]";
        if (metric == "SSIM") return head + "ssim";
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 32);
        // A bare file name in the working folder: nothing to escape in the filter graph (':' and '\\' would need it).
        return head + $"libvmaf=log_fmt=json:log_path={logPath}:n_threads={threads.ToString(CultureInfo.InvariantCulture)}";
    }

    private static async Task<(double Score, double Worst)> CompareAsync(CompareTool tool, FfmpegTools tools, string dis, string reference,
        string dir, int index, CancellationToken ct)
    {
        var (w, h, tenBit) = await GeometryAsync(tools.Ffprobe, reference, ct);
        var log = $"vmaf{index}.json";
        var r = await ProcessRunner.RunAsync(tool.Ffmpeg, ["-hide_banner", "-nostdin", "-i", dis, "-i", reference,
            "-lavfi", Graph(tool.Metric, w, h, tenBit, log), "-f", "null", "-"], workingDirectory: dir, ct: ct);
        if (r.ExitCode != 0) throw new InvalidOperationException(JobRunner.LastError(r.StdErr) ?? $"FFmpeg exit {r.ExitCode}");
        return tool.Metric == "VMAF" ? ParseVmaf(await File.ReadAllTextAsync(Path.Combine(dir, log), ct)) : ParseSsim(r.StdErr);
    }

    private static async Task<(int W, int H, bool TenBit)> GeometryAsync(string ffprobe, string file, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,pix_fmt", "-of", "csv=p=0", file], ct: ct);
        var f = r.StdOut.Trim().Split('\n')[0].Split(',');
        if (r.ExitCode != 0 || f.Length < 3 || !int.TryParse(f[0], out int w) || !int.TryParse(f[1], out int h))
            throw new InvalidOperationException(L.T("The reference sample could not be read."));
        return (w, h, f[2].Contains("10") || f[2].Contains("12") || f[2].Contains("16"));
    }

    /// <summary>libvmaf's JSON log: pooled_metrics.vmaf.mean (the score) and per-frame "vmaf" values (the worst frame).</summary>
    internal static (double Score, double Worst) ParseVmaf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double mean = root.GetProperty("pooled_metrics").GetProperty("vmaf").GetProperty("mean").GetDouble();
        double worst = mean;
        if (root.TryGetProperty("frames", out var frames))
            foreach (var fr in frames.EnumerateArray())
                if (fr.TryGetProperty("metrics", out var m) && m.TryGetProperty("vmaf", out var v)) worst = Math.Min(worst, v.GetDouble());
        return (mean, worst);
    }

    /// <summary>The score of every frame, in order.</summary>
    internal static List<double> VmafFrames(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("frames").EnumerateArray().Select(f => f.GetProperty("metrics").GetProperty("vmaf").GetDouble()).ToList();
    }

    /// <summary>The ssim filter's summary line: "SSIM Y:0.98… U:… V:… All:0.981234 (17.2…)"; worst = the Y value is not a frame, so All.</summary>
    internal static (double Score, double Worst) ParseSsim(string stderr)
    {
        var m = Regex.Matches(stderr, @"SSIM Y:[\d.]+.*?All:([\d.]+)");
        if (m.Count == 0) throw new InvalidOperationException(L.T("The comparison gave no result."));
        double all = double.Parse(m[^1].Groups[1].Value, CultureInfo.InvariantCulture);
        return (all, all);
    }
}
