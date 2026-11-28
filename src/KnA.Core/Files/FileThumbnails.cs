using System.Security.Cryptography;
using KnA.Core.Processing;

namespace KnA.Core.Files;

/// <summary>
/// Small pictures of videos and images for the file manager's icon view and properties pane: one frame (a tenth into
/// the video, or its first frame) scaled by FFmpeg, cached by path, size and date.
/// </summary>
public static class FileThumbnails
{
    public static async Task<string?> GetAsync(string ffmpeg, string path, int width, string cacheDirectory, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;
        var fi = new FileInfo(path);
        width = Math.Clamp(width, 64, 640);
        var key = Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{width}")))[..24];
        Directory.CreateDirectory(cacheDirectory);
        var target = Path.Combine(cacheDirectory, key + ".jpg");
        if (File.Exists(target)) return target;
        var kind = FileOperations.KindOf(path, false);
        if (kind is not ("video" or "image" or "disc") || path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return null;
        string[] Args(string? seek) => [
            "-v", "error", "-y", .. (seek is null ? Array.Empty<string>() : ["-ss", seek]), "-i", path, "-frames:v", "1",
            "-vf", $"thumbnail=12,scale={width}:-2:flags=bicubic", "-q:v", "5", "-update", "1", target];
        // A tenth into the film skips black openings and logos; short clips fall back to their first frames.
        foreach (var seek in kind == "video" ? new[] { "60", "8", null } : [null])
        {
            var r = await ProcessRunner.RunAsync(ffmpeg, Args(seek), timeout: TimeSpan.FromSeconds(30), ct: ct);
            if (r.ExitCode == 0 && File.Exists(target) && new FileInfo(target).Length > 0) return target;
        }
        return null;
    }

    /// <summary>Keeps the cache small: the oldest pictures go beyond <paramref name="maxFiles"/>.</summary>
    public static void Trim(string cacheDirectory, int maxFiles = 4000)
    {
        try
        {
            var files = new DirectoryInfo(cacheDirectory).GetFiles("*.jpg").OrderByDescending(f => f.LastAccessTimeUtc).Skip(maxFiles);
            foreach (var f in files) f.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
