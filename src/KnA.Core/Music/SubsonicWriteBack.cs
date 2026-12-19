using System.Collections.Concurrent;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>
/// Results written back into a Subsonic library's own folder, next to each original. The Subsonic API has no upload
/// (no endpoint nor OpenSubsonic extension for it, opensubsonic.github.io, 2026-12-19), so KnA needs the folder as it
/// sees it: a mounted share, a Docker volume, a local folder. The API's <c>path</c> is mapped to it by one match
/// checked by size; writing is tested first, atomic (temporary name, then rename), never two writers on one file.
/// </summary>
public static class SubsonicWriteBack
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether KnA can write into the folder: null when it can, otherwise why not (said plainly).</summary>
    public static string? Test(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return L.T("No music folder is set for this library.");
        if (!Directory.Exists(folder)) return L.T("The folder is not reachable from here: {0}", folder);
        var probe = Path.Combine(folder, MusicRunner.TempPrefix + "write-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            File.WriteAllBytes(probe, [0]);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return ex is UnauthorizedAccessException ? L.T("The folder is read-only for KnA: {0}", folder) : L.T("Cannot write into the folder: {0}", ex.Message);
        }
    }

    /// <summary>
    /// The original of <paramref name="apiPath"/> in <paramref name="folder"/>: the API's path, or its end (servers give
    /// it relative to a library root that may sit deeper or higher than the mounted folder), with the same size.
    /// <paramref name="skip"/> keeps the number of leading folders dropped by the first match, for the next songs.
    /// </summary>
    public static string? Locate(string folder, string? apiPath, long size, ref int? skip)
    {
        if (string.IsNullOrWhiteSpace(apiPath)) return null;
        var parts = apiPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        IEnumerable<int> tries = skip is { } k && k < parts.Length ? [k, .. Enumerable.Range(0, parts.Length).Where(i => i != k)] : Enumerable.Range(0, parts.Length);
        foreach (var i in tries)
        {
            var candidate = Path.Combine([folder, .. parts[i..]]);
            try
            {
                if (File.Exists(candidate) && (size <= 0 || new FileInfo(candidate).Length == size)) { skip = i; return candidate; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>
    /// Copies <paramref name="output"/> next to <paramref name="original"/> (same file name as the output) under a
    /// temporary name, then renames it. Never replaces the original; an existing file only with <paramref name="overwrite"/>.
    /// Returns where it went, or throws <see cref="IOException"/> saying why not.
    /// </summary>
    public static async Task<string> WriteAsync(string output, string original, bool overwrite, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(original)!;
        var dest = Path.Combine(dir, Path.GetFileName(output));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase))
            throw new IOException(L.T("Not written back: it would replace the original (choose another format or name)."));
        var gate = Locks.GetOrAdd(dest, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var temp = Path.Combine(dir, MusicRunner.TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(dest));
        try
        {
            if (File.Exists(dest) && !overwrite) throw new IOException(L.T("Not written back: {0} is already there.", Path.GetFileName(dest)));
            await using (var from = File.OpenRead(output))
            await using (var to = File.Create(temp))
                await from.CopyToAsync(to, ct);
            File.Move(temp, dest, overwrite);
            return dest;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            gate.Release();
        }
    }
}
