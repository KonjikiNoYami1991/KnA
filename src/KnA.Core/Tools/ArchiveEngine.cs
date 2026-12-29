using System.Text.RegularExpressions;
using KnA.Core.Localization;
using KnA.Core.Processing;

namespace KnA.Core.Tools;

/// <summary>
/// Archives .NET cannot open (7-Zip, also split into .001/.002 volumes): 7-Zip's own console program, kept in
/// tools/archive (7zr.exe on Windows, the static 7zz on Linux, 7zz on macOS), from the author's releases (ip7z/7zip).
/// py7zr, used before, cannot read the BCJ2 filter 7-Zip applies to programs (py7zr's "unsupported compression method"),
/// so no PaddleOCR engine could be unpacked. Installed on first need (or from Settings → Components, "archive");
/// zip/tar.gz/tar.xz keep using the built-in extractors.
/// </summary>
public static partial class ArchiveEngine
{
    private const string Repo = "ip7z/7zip";
    private static string ExeFile => OperatingSystem.IsWindows() ? "7zr.exe" : "7zz";

    public static string Folder(string dataDirectory) => Path.Combine(Settings.AppPaths.Tools(dataDirectory), "archive");

    /// <summary>7-Zip: $KNA_SEVENZIP, the data folder's, the one shipped with the program, else the system's (Docker image).</summary>
    public static string? Locate(string dataDirectory)
    {
        if (Settings.AppEnv.Get("SEVENZIP") is { } forced && File.Exists(forced)) return forced;
        foreach (var p in new[] { Path.Combine(Folder(dataDirectory), ExeFile), Settings.AppPaths.Bundled("tools", "archive", ExeFile) })
            if (File.Exists(p)) return p;
        return FfmpegLocator.LocateTool(["7zz", "7z", "7za", "7zr"], dataDirectory);
    }

    public static bool IsInstalled(string dataDirectory) => Locate(dataDirectory) is not null;

    [GeneratedRegex(@"^7z\d+-(linux-x64|linux-arm64|mac)\.tar\.xz$")]
    private static partial Regex Package();

    /// <summary>The file of a 7-Zip release for a system: "7zr.exe" (Windows, any processor), "7z2606-linux-x64.tar.xz", "7z2606-mac.tar.xz".</summary>
    public static string? PickAsset(IEnumerable<string> names, bool windows, bool mac, string arch) =>
        windows ? names.FirstOrDefault(n => n == "7zr.exe")
            : names.FirstOrDefault(n => Package().Match(n) is { Success: true } m && m.Groups[1].Value == (mac ? "mac" : "linux-" + arch));

    /// <summary>Downloads 7-Zip's console program into tools/archive.</summary>
    public static async Task<string> InstallAsync(string dataDirectory, string temp, IProgress<double>? progress, IProgress<string>? log, CancellationToken ct)
    {
        var rel = await GitHubReleases.LatestAsync(Repo, ct) ?? throw new InvalidOperationException(L.T("No release found for {0}.", "7-Zip"));
        var name = PickAsset(rel.Assets.Select(a => a.Name), OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), ComponentManager.Arch)
                   ?? throw new InvalidOperationException(L.T("No download for this platform in {0} {1}.", "7-Zip", rel.Tag));
        Directory.CreateDirectory(temp);
        var file = Path.Combine(temp, name);
        log?.Report(L.T("Downloading {0}…", $"7-Zip {rel.Tag}"));
        await GitHubReleases.DownloadAsync(rel.Assets.First(a => a.Name == name).Url, file, progress, ct);
        var target = Folder(dataDirectory);
        Directory.CreateDirectory(target);
        var exe = Path.Combine(target, ExeFile);
        if (OperatingSystem.IsWindows()) ComponentManager.ReplaceFile(file, exe);
        else
        {
            var x = Path.Combine(temp, "7zip");
            await ComponentManager.ExtractAsync(file, x, ct);
            // Linux: 7zzs is the same program without shared libraries (7zz wants libstdc++)
            var bin = new[] { "7zzs", "7zz" }.Select(n => Path.Combine(x, n)).FirstOrDefault(File.Exists)
                      ?? throw new InvalidDataException(L.T("The archive did not contain {0}.", "7zz"));
            ComponentManager.ReplaceFile(bin, exe);
            if (File.Exists(Path.Combine(x, "License.txt"))) File.Copy(Path.Combine(x, "License.txt"), Path.Combine(target, "License.txt"), overwrite: true);
        }
        await File.WriteAllTextAsync(Path.Combine(target, "SOURCE.txt"),
            $"7-Zip {rel.Tag} by Igor Pavlov (LGPL-2.1 with the unRAR restriction, https://www.7-zip.org/license.txt), from https://github.com/{Repo}.\nKnA runs it as a separate program to open 7-Zip archives.\n", ct);
        // "i" lists the formats: it starts, and nothing is written
        var r = await ProcessRunner.RunAsync(exe, ["i"], timeout: TimeSpan.FromSeconds(30), ct: ct);
        if (r.ExitCode != 0) throw new InvalidOperationException(L.T("The installed program does not start: {0}", (r.StdErr + r.StdOut).Trim()));
        var old = Path.Combine(target, "lib");   // py7zr of the versions before
        try { if (Directory.Exists(Path.Combine(old, "py7zr"))) Directory.Delete(old, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return rel.Tag;
    }

    /// <summary>Extracts a .7z (or the first volume .7z.001: 7-Zip finds the others next to it) into <paramref name="destination"/>.</summary>
    public static async Task ExtractAsync(string dataDirectory, string archive, string destination, CancellationToken ct)
    {
        var exe = Locate(dataDirectory)
                  ?? throw new InvalidOperationException(L.T("7-Zip archives need the archive engine: install \"Archive engine\" in Settings → Components."));
        Directory.CreateDirectory(destination);
        var r = await ProcessRunner.RunAsync(exe, ["x", "-y", "-o" + destination, archive], timeout: TimeSpan.FromHours(2), ct: ct);
        if (r.ExitCode != 0)
            throw new InvalidOperationException("7-Zip: " + ((r.StdErr + "\n" + r.StdOut).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) ?? $"exit {r.ExitCode}"));
    }
}
