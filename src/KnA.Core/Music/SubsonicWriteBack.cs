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

    /// <summary>An original to look for: the copy KnA downloaded, and the path the API gave.</summary>
    public sealed record Wanted(string Downloaded, string? ApiPath);

    /// <summary>
    /// The originals the API's path does not lead to, looked for in the folder by their content. Navidrome gives a path made up from the
    /// tags unless "Report Real Path" is on (off by default; server/subsonic/helpers.go, fakePath), so this is the normal
    /// case with it. A file is the original when its extension, its size and samples of its bytes are those of the copy downloaded.
    /// Folders named as in the API's path come first, and the search ends as soon as everything is found.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Wanted, IReadOnlyList<string>>> SearchAsync(ISubsonicFolder folder, IReadOnlyCollection<Wanted> wanted, CancellationToken ct)
    {
        var found = new Dictionary<Wanted, IReadOnlyList<string>>();
        var left = wanted.Where(w => File.Exists(w.Downloaded)).Select(w => (Wanted: w, Size: new FileInfo(w.Downloaded).Length)).Where(w => w.Size > 0).ToList();
        var hints = left.SelectMany(w => (w.Wanted.ApiPath ?? "").Split('/', '\\').SkipLast(1)).Select(Letters).Where(h => h.Length > 0).ToHashSet();
        bool Likely(string name) => Letters(name) is { Length: > 0 } n && hints.Any(h => n.Contains(h) || h.Contains(n));
        var next = new Stack<IReadOnlyList<string>>();
        next.Push([]);
        while (left.Count > 0 && next.TryPop(out var at))
        {
            ct.ThrowIfCancellationRequested();
            var entries = await folder.ListAsync(at, ct);
            foreach (var f in entries.Where(e => !e.IsFolder))
            {
                string[] parts = [.. at, f.Name];
                foreach (var w in left.Where(w => w.Size == f.Size && string.Equals(Path.GetExtension(w.Wanted.Downloaded), Path.GetExtension(f.Name), StringComparison.OrdinalIgnoreCase)).ToList())
                    if (await SameAsync(folder, parts, w.Wanted.Downloaded, w.Size, ct))
                    {
                        found[w.Wanted] = parts;
                        left.Remove(w);
                    }
            }
            // a link that leads back to a folder above would never end
            if (at.Count < 16)
                foreach (var d in entries.Where(e => e.IsFolder && !e.Name.StartsWith('.')).OrderBy(e => Likely(e.Name)).ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase))
                    next.Push([.. at, d.Name]);   // the last pushed is the first looked at
        }
        return found;
    }

    private static string Letters(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>The start, the middle and the end are the same bytes.</summary>
    private static async Task<bool> SameAsync(ISubsonicFolder folder, IReadOnlyList<string> parts, string local, long size, CancellationToken ct)
    {
        const int Part = 64 * 1024;
        await using var mine = File.OpenRead(local);
        foreach (var offset in new[] { 0, Math.Max(0, size / 2 - Part / 2), Math.Max(0, size - Part) }.Distinct())
        {
            byte[] theirs;
            try { theirs = await folder.ReadAsync(parts, offset, Part, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            var ours = await ReadPartAsync(mine, offset, Part, ct);
            if (!theirs.AsSpan().SequenceEqual(ours)) return false;
        }
        return true;
    }

    /// <summary>Up to <paramref name="count"/> bytes of a stream from <paramref name="offset"/>.</summary>
    internal static async Task<byte[]> ReadPartAsync(Stream stream, long offset, int count, CancellationToken ct)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        var bytes = new byte[count];
        var read = await stream.ReadAtLeastAsync(bytes, count, throwOnEndOfStream: false, ct);
        return bytes[..read];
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
