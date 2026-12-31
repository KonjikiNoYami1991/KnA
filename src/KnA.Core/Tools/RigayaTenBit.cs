using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;

namespace KnA.Core.Tools;

/// <summary>What rigaya's encoder did when asked for 10 bit on this card.</summary>
/// <param name="Mode">How it makes a true 10-bit video: "main10" (the profile named) or "auto" (left to the encoder); null = it does not.</param>
/// <param name="Found">What came out of the last try, as read back from the file, or the encoder's reason.</param>
/// <param name="Log">The commands and all they said, for the hardware check's report.</param>
public sealed record RigayaTenBitResult(string? Mode, string Found, string Log);

/// <summary>
/// 10 bit where FFmpeg's encoder refuses it (seen with AMF: "encoder->Init() failed") and rigaya's encoder of the same card may
/// not. The exit code proves nothing and neither does the card's own list: the file is opened again, and must be 10 bit, carry the
/// profile that says so and decode without an error. VCEEncC leaves "Main" on a 10-bit stream when the driver does not list Main 10
/// (vce_core.cpp); Main is 8 bit by definition (H.265, A.3.2), and players that trust it show a broken picture or none.
/// </summary>
public static class RigayaTenBit
{
    private const int Frames = 24;

    public static async Task<RigayaTenBitResult> TestAsync(FfmpegTools tools, string exe, EncoderBackend backend, VideoCodec codec,
        FfmpegCapabilities? caps, CancellationToken ct)
    {
        var log = new System.Text.StringBuilder();
        string found = "?";
        var dir = Directory.CreateTempSubdirectory("kna-ten-").FullName;
        try
        {
            var clip = Path.Combine(dir, "ten.y4m");
            var made = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size=1280x720:rate={Frames}:duration=1",
                "-pix_fmt", "yuv420p10le", "-strict", "-1", "-f", "yuv4mpegpipe", clip], timeout: TimeSpan.FromMinutes(1), ct: ct);
            if (made.ExitCode != 0) return new(null, made.StdErr.Trim(), made.StdErr);
            var source = new VideoStream { Index = 0, Kind = "video", CodecName = "rawvideo", Width = 1280, Height = 720, FrameRate = Frames, BitDepth = 10 };
            var overrides = RigayaProfiles.Apply(new EncoderOverrides { Program = EncoderProgram.Rigaya }, RigayaProfiles.Recommended(backend, codec, QualityLevel.Normal, caps));
            // Only HEVC has a profile of its own for 10 bit; AV1's Main covers both depths.
            foreach (var mode in codec == VideoCodec.HEVC ? new[] { "main10", "auto" } : ["auto"])
            {
                var output = Path.Combine(dir, mode + ".mkv");
                // The options of a real job, not a simpler command that could pass where the job fails.
                List<string> args = ["--y4m", "-i", clip, .. RigayaEncoders.EncoderArgs(backend, codec, QualityLevel.Normal, true, overrides, Frames, new HdrPlan(), source, false, nameProfile: mode == "main10"), "-o", output];
                var r = await ProcessRunner.RunAsync(exe, args, workingDirectory: dir, timeout: TimeSpan.FromSeconds(45), ct: ct);
                log.AppendLine(new EncodePlan(args, output).CommandLine(RigayaEncoders.DisplayName(backend))).AppendLine($"exit {r.ExitCode}").AppendLine((r.StdErr + r.StdOut).Trim());
                string? wrong;
                if (r.ExitCode != 0 || !File.Exists(output))
                {
                    found = Queue.JobRunner.LastError(r.StdErr + "\n" + r.StdOut) ?? $"exit {r.ExitCode}";
                    wrong = found;
                }
                else (found, wrong) = await ReadBackAsync(tools, output, codec, ct);
                log.AppendLine("→ " + found + (wrong is null ? "" : " ✕")).AppendLine();
                if (wrong is null) return new(mode, found, log.ToString());
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            found = ex.Message;
            log.AppendLine(ex.Message);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        return new(null, found, log.ToString());
    }

    private static async Task<(string Found, string? Wrong)> ReadBackAsync(FfmpegTools tools, string file, VideoCodec codec, CancellationToken ct)
    {
        if ((await new MediaProber(tools.Ffprobe).ProbeAsync(file, ct)).PrimaryVideo is not { } v) return ("no video", "no video");
        var found = $"{v.CodecName}, {v.BitDepth} bit, {v.Profile}";
        var d = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-map", "0:v:0", "-f", "null", "-"], timeout: TimeSpan.FromMinutes(1), ct: ct);
        if (d.ExitCode != 0 || d.StdErr.Trim().Length > 0) return (found + ", " + d.StdErr.Trim().Split('\n')[0], "decode");
        return (found, v.CodecName == (codec == VideoCodec.HEVC ? "hevc" : "av1") && Is10Bit(v) ? null : "not 10 bit");
    }

    /// <summary>10-bit samples, and for HEVC a profile that allows them.</summary>
    internal static bool Is10Bit(VideoStream v) => v.BitDepth >= 10 && (v.CodecName != "hevc" || v.Profile != "Main");

    /// <summary>
    /// Asks rigaya's encoders for the depth FFmpeg refused: only where 8 bit works (the card is there) and 10 does not.
    /// </summary>
    public static async Task<FfmpegCapabilities> CompleteAsync(FfmpegCapabilities caps, FfmpegTools tools, IReadOnlyDictionary<EncoderBackend, string> installed,
        IProgress<string>? log, CancellationToken ct)
    {
        var encoders = caps.Encoders.ToList();
        foreach (var (backend, exe) in installed)
            foreach (var codec in new[] { VideoCodec.HEVC, VideoCodec.AV1 })
            {
                if (caps.Resolve(codec, backend, true) is not null) continue;
                int i = encoders.FindIndex(e => e.Codec == codec && e.Backend == backend && e.Works8Bit);
                if (i < 0) continue;
                var r = await TestAsync(tools, exe, backend, codec, caps, ct);
                log?.Report($"  {RigayaEncoders.DisplayName(backend)} {codec.Short()}: 10-bit {(r.Mode is null ? "no" : "OK")} ({r.Found})");
                encoders[i] = encoders[i] with { Rigaya10 = r.Mode };
            }
        return caps with { Encoders = encoders };
    }
}
