using KnA.Core.Files;

namespace KnA.Core.Queue;

/// <summary>A finished job in the web page's overview; sizes are null when the file is no longer there (or is a folder).</summary>
/// <param name="Comparable">The result holds the whole source, so the two sizes say what the encode saved.</param>
public sealed record FinishedJob(Guid Id, string Name, JobStatus Status, DateTimeOffset? Finished, double? Seconds,
    long? SourceBytes, long? OutputBytes, bool Comparable, bool Downloadable);

/// <summary>A disk holding one or more of the folders KnA works in.</summary>
public sealed record DiskRoom(IReadOnlyList<string> Folders, long Free, long Total)
{
    /// <summary>Under 5% or 10 GB: an encode may not fit (never over a quarter free, for small disks).</summary>
    public bool Low => Free < Math.Min(Math.Max(Total / 20, 10L << 30), Total / 4);
}

/// <summary>The figures of the web page's overview.</summary>
public static class ServerOverview
{
    public static IReadOnlyList<FinishedJob> Recent(IEnumerable<QueueJob> jobs, int count) =>
        [.. jobs.Where(j => j.Status is JobStatus.Done or JobStatus.Warning && j.OutputPath is not null)
            .OrderByDescending(j => j.FinishedAt ?? DateTimeOffset.MinValue).Take(count)
            .Select(j =>
            {
                long? source = Size(j.SourcePath), output = Size(j.OutputPath!);
                bool whole = source is not null && output is not null && !j.IsMusic && !j.Edit.IsTrimmed && !j.LostSomething
                    && Encoding.Profiles.Get(j.Settings.Profile) is { EncodesVideo: true, IsImages: false };
                return new FinishedJob(j.Id, j.FileName, j.Status, j.FinishedAt, j.Elapsed?.TotalSeconds, source, output, whole,
                    !j.ReturnPieces && (output is not null || Directory.Exists(j.OutputPath)));
            })];

    private static long? Size(string path)
    {
        try { return new FileInfo(path) is { Exists: true } f ? f.Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>The disks of these folders, each once: two folders of the same disk do not count its room twice.</summary>
    public static IReadOnlyList<DiskRoom> Disks(IEnumerable<string> folders)
    {
        string[] mounts;
        try { mounts = [.. DriveInfo.GetDrives().Select(d => d.Name)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { mounts = []; }
        return [.. folders.Distinct().GroupBy(f => MountOf(f, mounts), StringComparer.Ordinal)
            .Select(g => (Folders: g.ToList(), Room: FileOperations.Space(OperatingSystem.IsWindows() ? g.Key : g.First())))
            .Where(x => x.Room is { Total: > 0 })
            .Select(x => new DiskRoom(x.Folders, x.Room!.Value.Free, x.Room.Value.Total))];
    }

    /// <summary>The deepest mount point holding <paramref name="folder"/> (the folder itself when none is known).</summary>
    public static string MountOf(string folder, IEnumerable<string> mounts)
    {
        var compare = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var path = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return mounts.Where(m => path.StartsWith(Path.TrimEndingDirectorySeparator(m) is var t && t.EndsWith(Path.DirectorySeparatorChar) ? t : t + Path.DirectorySeparatorChar, compare))
            .OrderByDescending(m => m.Length).FirstOrDefault() ?? folder;
    }
}
