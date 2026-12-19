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
    /// The original of <paramref name="apiPath"/> in the folder: the API's path, or its end (servers give it relative to
    /// a library root that may sit deeper or higher than the folder KnA sees), with the same size. Returns its path
    /// parts below the folder. <paramref name="skip"/> keeps the number of leading folders dropped by the first match.
    /// </summary>
    public static async Task<(IReadOnlyList<string>? Parts, int? Skip)> LocateAsync(ISubsonicFolder folder, string? apiPath, long size, int? skip, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiPath)) return (null, skip);
        var parts = apiPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return (null, skip);
        IEnumerable<int> tries = skip is { } k && k < parts.Length ? [k, .. Enumerable.Range(0, parts.Length).Where(i => i != k)] : Enumerable.Range(0, parts.Length);
        foreach (var i in tries)
        {
            var candidate = parts[i..];
            if (await folder.SizeAsync(candidate, ct) is { } found && (size <= 0 || found == size)) return (candidate, i);
        }
        return (null, skip);
    }

    /// <summary>
    /// Writes <paramref name="output"/> next to the original (<paramref name="original"/>: its parts below the folder),
    /// with the output's file name, through a temporary name. Never over the original; an existing file only with
    /// <paramref name="overwrite"/>. One writer per file. Returns the parts written, or throws <see cref="IOException"/>.
    /// </summary>
    public static async Task<IReadOnlyList<string>> WriteAsync(ISubsonicFolder folder, string output, IReadOnlyList<string> original, bool overwrite, CancellationToken ct)
    {
        string[] dest = [.. original.Take(original.Count - 1), Path.GetFileName(output)];
        if (string.Equals(dest[^1], original[^1], StringComparison.OrdinalIgnoreCase))
            throw new IOException(L.T("Not written back: it would replace the original (choose another format or name)."));
        var gate = Locks.GetOrAdd(folder.Display + "|" + string.Join('/', dest), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { await folder.WriteAsync(output, dest, overwrite, ct); }
        finally { gate.Release(); }
        return dest;
    }
}
