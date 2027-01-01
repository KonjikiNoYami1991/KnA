using System.Diagnostics;
using System.Text;

namespace KnA.Core.Processing;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    public bool TimedOut { get; init; }
    /// <summary>What a program stopped for taking too long had written until then (errors first).</summary>
    public string Partial { get; init; } = "";
}

/// <summary>Small helper to run a short-lived command and capture its output.</summary>
public static class ProcessRunner
{
    public static ProcessStartInfo CreateStartInfo(string fileName, IEnumerable<string> args, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        if (workingDirectory is not null) psi.WorkingDirectory = workingDirectory;
        // Programs unpacked from a .deb by KnA (NVEncC, QSVEncC, VCEEncC…) keep their private libraries in usr/lib.
        if (OperatingSystem.IsLinux() && PrivateLibraryPath(fileName) is { } libs)
            psi.Environment["LD_LIBRARY_PATH"] = libs + (Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") is { Length: > 0 } old ? ":" + old : "");
        // MoltenVK (Vulkan inside KnA's FFmpeg on a Mac) writes pages of information on stderr by default: errors only.
        if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("MVK_CONFIG_LOG_LEVEL") is null)
            psi.Environment["MVK_CONFIG_LOG_LEVEL"] = "1";
        // ArgumentList quotes every argument correctly: no more broken paths with spaces/quotes.
        var list = args as IReadOnlyCollection<string> ?? args.ToList();
        // A source streamed from a client (Remote.StreamRelay): its placeholder becomes the loopback URL the relay serves.
        var relay = Remote.StreamRelay.Current;
        foreach (var a in list) psi.ArgumentList.Add(relay?.UrlFor(a) ?? a);
        // KnA's portable VapourSynth (Linux/macOS): the programs that load it read its generated configuration.
        Tools.VapourSynthRuntime.Apply(psi, fileName, list);
        return psi;
    }

    /// <summary>Library folders under "usr/lib" next to a program unpacked from a package, or null.</summary>
    public static string? PrivateLibraryPath(string fileName)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(fileName));
            if (dir is null) return null;
            var root = Path.Combine(dir, "usr", "lib");
            if (!Directory.Exists(root)) return null;
            var dirs = Directory.EnumerateFiles(root, "*.so*", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName).OfType<string>().Distinct().ToList();
            return dirs.Count > 0 ? string.Join(':', dirs) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> args,
        string? workingDirectory = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var p = new Process { StartInfo = CreateStartInfo(fileName, args, workingDirectory) };
        p.Start();
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } t) cts.CancelAfter(t);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            ProcessControl.KillTree(p);
            if (ct.IsCancellationRequested) throw;
            string partial = "";
            // The streams end with the program; not waited for if something keeps them open.
            try { partial = string.Join('\n', (await Task.WhenAll(stderr, stdout).WaitAsync(TimeSpan.FromSeconds(2), ct))); }
            catch (Exception ex) when (ex is TimeoutException or IOException) { }
            return new ProcessResult(-1, "", "Timed out.") { TimedOut = true, Partial = partial };
        }
        return new ProcessResult(p.ExitCode, await stdout, await stderr);
    }
}
