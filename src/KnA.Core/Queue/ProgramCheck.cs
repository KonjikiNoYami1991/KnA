using System.Runtime.InteropServices;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>A program of the package and how to see that it starts.</summary>
/// <param name="Path">Null: not found.</param>
/// <param name="Expected">Every package of this platform has it.</param>
/// <param name="For">Only of use with a graphics card of this maker.</param>
public sealed record KnaProgram(string Name, string? Path, string Argument, bool Expected, GpuMaker? For = null);

/// <summary>Whether the programs KnA ships are there and start: for the compatibility test and for KnA's own daily check.</summary>
public static class ProgramCheck
{
    public static IReadOnlyList<KnaProgram> List(FfmpegTools t, string dataDirectory)
    {
        // The GPU encoders exist for x64 only (rigaya publishes no Windows on Arm build).
        bool rigaya = RuntimeInformation.OSArchitecture == Architecture.X64 && !OperatingSystem.IsMacOS();
        return
        [
            new("dovi_tool", t.DoviTool, "--version", true), new("hdr10plus_tool", t.Hdr10PlusTool, "--version", true), new("mkvmerge", t.Mkvmerge, "--version", true),
            new("vspipe", t.VsPipe, "--version", true), new("tesseract", Ocr.SubtitleOcr.LocateTesseract(dataDirectory), "--version", true), new("fdkaac", t.Fdkaac, "--help", false),
            new("NVEncC", t.NvencC, "--version", rigaya, GpuMaker.Nvidia), new("QSVEncC", t.QsvencC, "--version", rigaya, GpuMaker.Intel),
            new("VCEEncC", t.VceencC, "--version", rigaya, GpuMaker.Amd),
        ];
    }

    /// <summary>Starts it: the first line it writes, or why it did not start.</summary>
    public static async Task<(bool Ok, string Text)> StartsAsync(KnaProgram p, CancellationToken ct = default)
    {
        try
        {
            var r = await ProcessRunner.RunAsync(p.Path!, [p.Argument], timeout: TimeSpan.FromMinutes(1), ct: ct);
            var text = (r.StdOut + "\n" + r.StdErr).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            // Some print their help with an exit code of their own: what counts is that they start and answer.
            // vspipe answers also when its Python does not load, but then no script would run.
            bool ok = text.Length > 0 && r.StdErr != "Timed out." && (p.Name != "vspipe" || r.ExitCode == 0);
            return (ok, ok ? text : $"exit {r.ExitCode} {text}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return (false, ex.Message); }
    }
}
