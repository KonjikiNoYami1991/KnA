namespace KnA.Core.Arr;

/// <summary>
/// The *arr and KnA often see the same folder under different names (Docker volumes, a NAS share). KnA finds the file by
/// itself: the same path, a folder learnt before, or the end of the path below one of its own folders — always with the
/// same size. Each match teaches the pair of folders.
/// </summary>
public static class ArrPaths
{
    private static string[] Parts(string p) => p.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    private static bool IsWindowsPath(string p) => p.Contains('\\') || p.Length > 1 && p[1] == ':';

    /// <summary>The local path of <paramref name="remote"/> through a known pair of folders; null when it is not below it.</summary>
    public static string? ToLocal(string remote, ArrPath map)
    {
        var cmp = IsWindowsPath(remote) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var (r, m) = (Parts(remote), Parts(map.Remote));
        if (m.Length > r.Length || m.Where((s, i) => !s.Equals(r[i], cmp)).Any() || r.Any(s => s is ".." or ".")) return null;
        return Path.Combine([map.Local, .. r[m.Length..]]);
    }

    /// <summary>The *arr's name of a local path; null when it is not below the pair's local folder.</summary>
    public static string? ToRemote(string local, ArrPath map)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = map.Local.TrimEnd('/', '\\');
        if (!local.StartsWith(root + Path.DirectorySeparatorChar, cmp) && !local.Equals(root, cmp)) return null;
        var sep = IsWindowsPath(map.Remote) ? '\\' : '/';
        var rest = Parts(local[root.Length..]);
        return rest.Length == 0 ? map.Remote : map.Remote.TrimEnd('/', '\\') + sep + string.Join(sep, rest);
    }

    /// <summary>
    /// Finds the *arr's file (or folder, <paramref name="size"/> = -1) on this machine. <paramref name="Learnt"/> is a pair of folders to
    /// remember when it was found in a new place.
    /// </summary>
    public static (string? Local, ArrPath? Learnt) Find(string remote, long size, IReadOnlyList<ArrPath> known, IReadOnlyList<string> roots, Func<string, bool> allowed)
    {
        bool Is(string p)
        {
            try { return allowed(p) && (size < 0 ? Directory.Exists(p) || File.Exists(p) : new FileInfo(p) is { Exists: true } f && f.Length == size); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        }
        foreach (var m in known.OrderByDescending(m => m.Remote.Length))
            if (ToLocal(remote, m) is { } p && Is(p)) return (p, null);
        if (Path.IsPathFullyQualified(remote) && Is(remote)) return (Path.GetFullPath(remote), null);
        var parts = Parts(remote);
        if (parts.Any(s => s is ".." or ".")) return (null, null);
        // the longest end of the path that exists below one of KnA's folders, or one level below; the bare name is not enough
        // (two films may both have "movie.mkv"): the file's own folder must match too
        foreach (var root in roots.Concat(roots.SelectMany(Below)).Distinct())
            for (int from = 1; from <= parts.Length - 2; from++)
            {
                var p = Path.Combine([root, .. parts[from..]]);
                if (!Is(p)) continue;
                var sep = IsWindowsPath(remote) ? "\\" : "/";
                var head = (remote.StartsWith('/') || remote.StartsWith("\\\\", StringComparison.Ordinal) ? remote.StartsWith('/') ? "/" : "\\\\" : "") + string.Join(sep, parts[..from]);
                return (p, new ArrPath(head, root));
            }
        return (null, null);
    }

    private static IEnumerable<string> Below(string root)
    {
        try { return Directory.EnumerateDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.')).Take(200).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
