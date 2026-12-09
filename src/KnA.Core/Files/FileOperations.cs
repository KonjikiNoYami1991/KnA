using System.Collections.Concurrent;
using System.Text.Json;
using KnA.Core.Localization;
using KnA.Core.Settings;

namespace KnA.Core.Files;

/// <summary>An item of a folder as the file manager shows it.</summary>
public sealed record FileItem(string Name, string Path, bool IsDirectory, long Size, string Kind = "other", DateTime? Modified = null);

/// <summary>Something put in the trash: where it was, when, and where it waits.</summary>
public sealed record TrashItem(string Id, string Name, string Original, DateTimeOffset Deleted, bool IsDirectory, long Size, string Holder);

public enum FileOpKind { Copy, Move, Trash, Restore, Empty }

/// <summary>A copy / move / trash operation running in the background, with its progress.</summary>
public sealed class FileOperation
{
    public Guid Id { get; } = Guid.NewGuid();
    public required FileOpKind Kind { get; init; }
    public required Guid Owner { get; init; }
    public required string Title { get; init; }
    public long TotalBytes { get; internal set; }
    public long DoneBytes { get; internal set; }
    public int TotalItems { get; internal set; }
    public int DoneItems { get; internal set; }
    public string? Current { get; internal set; }
    public bool Finished { get; internal set; }
    public string? Error { get; internal set; }
    /// <summary>Items that got another name because the destination already had one ("name (2).mkv").</summary>
    public List<string> Renamed { get; } = [];
    public double Percent => TotalBytes > 0 ? Math.Round(DoneBytes * 100.0 / TotalBytes, 1) : TotalItems > 0 ? Math.Round(DoneItems * 100.0 / TotalItems, 1) : Finished ? 100 : 0;
    internal CancellationTokenSource Cancel { get; } = new();
}

/// <summary>
/// The file manager's operations on real folders (the server's, or this computer's in the desktop app): rename, new
/// folder, copy and move (in the background, with progress, never overwriting: "name (2)"), a trash folder per root
/// (".kna-trash", restore and empty, kept 30 days) and search. The caller checks what may be read or written.
/// </summary>
public sealed class FileOperations
{
    public const string TrashFolderName = ".kna-trash";
    private const string TrashInfo = ".kna-trash.json";
    public static readonly TimeSpan TrashKept = TimeSpan.FromDays(30);
    private sealed record TrashInfoFile(string Original, DateTimeOffset Deleted);

    private readonly ConcurrentDictionary<Guid, FileOperation> _ops = new();
    private readonly SemaphoreSlim _one = new(1);
    private readonly string? _placesPath;
    private readonly HashSet<string> _places = new(StringComparer.Ordinal);

    /// <param name="stateDirectory">Where the list of trash folders in use is kept (trash-places.json).</param>
    public FileOperations(string? stateDirectory = null)
    {
        if (stateDirectory is null) return;
        _placesPath = Path.Combine(stateDirectory, "trash-places.json");
        try
        {
            if (File.Exists(_placesPath))
                foreach (var x in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_placesPath)) ?? []) _places.Add(x);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    private void RememberPlace(string trashFolder)
    {
        lock (_places)
        {
            if (!_places.Add(trashFolder) || _placesPath is null) return;
            try { File.WriteAllText(_placesPath, JsonSerializer.Serialize(_places.ToList())); } catch (IOException) { }
        }
    }

    /// <summary>An operation started, advanced or ended.</summary>
    public event Action<FileOperation>? Changed;

    public IReadOnlyList<FileOperation> Operations(Guid owner) =>
        _ops.Values.Where(o => o.Owner == owner && (!o.Finished || o.Error is not null)).OrderBy(o => o.Title).ToList();

    public bool CancelOperation(Guid id, Guid owner)
    {
        if (!_ops.TryGetValue(id, out var o) || o.Owner != owner) return false;
        o.Cancel.Cancel();
        return true;
    }

    // ------------------------------------------------------------------ listing

    public static string KindOf(string path, bool isDirectory)
    {
        if (isDirectory) return Media.Discs.DiscSource.Detect(path) is not null ? "disc" : "dir";
        var e = Path.GetExtension(path).ToLowerInvariant();
        if (e == ".iso") return Music.SacdImage.IsSacd(path) ? "audio" : "disc";   // a SACD image is music
        if (MediaExtensions.IsVideo(path)) return "video";
        if (Queue.DropClassifier.SubtitleExtensions.Contains(e) || e == ".mks") return "subtitle";
        if (Queue.DropClassifier.AudioExtensions.Contains(e)) return "audio";
        if (Encoding.TrackPlanner.IsFontFile(path)) return "font";
        if (e is ".png" or ".jpg" or ".jpeg" or ".webp" or ".tif" or ".tiff" or ".bmp" or ".gif") return "image";
        if (e is ".txt" or ".log" or ".json" or ".vpy" or ".avs" or ".nfo" or ".md") return "text";
        if (e is ".zip" or ".7z" or ".rar" or ".tar" or ".gz") return "archive";
        return "other";
    }

    public static FileItem Item(string path)
    {
        if (Directory.Exists(path))
        {
            DateTime? m = null;
            try { m = Directory.GetLastWriteTimeUtc(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new FileItem(Path.GetFileName(path.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : path, path, true, 0, KindOf(path, true), m);
        }
        var fi = new FileInfo(path);
        return new FileItem(fi.Name, path, false, fi.Exists ? fi.Length : 0, KindOf(path, false), fi.Exists ? fi.LastWriteTimeUtc : null);
    }

    /// <summary>Free and total bytes of the volume holding <paramref name="path"/> (null when unknown).</summary>
    public static (long Free, long Total)? Space(string path)
    {
        try
        {
            var d = new DriveInfo(path);
            return d.IsReady ? (d.AvailableFreeSpace, d.TotalSize) : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Items whose name contains every word of <paramref name="query"/> (or matches a * ? pattern), in the whole tree
    /// below <paramref name="folder"/>; at most <paramref name="limit"/>, for at most 15 s.
    /// </summary>
    public static IReadOnlyList<FileItem> Search(string folder, string query, bool showHidden, Func<string, bool> allowed, int limit = 500, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (q.Length == 0) return [];
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool wildcard = q.Contains('*') || q.Contains('?');
        var rx = wildcard ? new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(q).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase) : null;
        bool Match(string name) => rx?.IsMatch(name) ?? words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        var result = new List<FileItem>();
        var pending = new Stack<string>();
        pending.Push(folder);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = showHidden ? FileAttributes.System : FileAttributes.Hidden | FileAttributes.System };
        while (pending.Count > 0 && result.Count < limit && DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var dir = pending.Pop();
            IEnumerable<string> children;
            try { children = Directory.EnumerateFileSystemEntries(dir, "*", options).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var c in children)
            {
                var name = Path.GetFileName(c);
                if (name == TrashFolderName || !showHidden && name.StartsWith('.') || !allowed(c)) continue;
                bool isDir = Directory.Exists(c);
                if (isDir) pending.Push(c);
                if (Match(name)) result.Add(Item(c));
                if (result.Count >= limit) break;
            }
        }
        return result;
    }

    /// <summary>Size of a folder (all its files), counted for at most a few seconds; null when it took longer.</summary>
    public static long? FolderSize(string folder, TimeSpan? max = null)
    {
        var deadline = DateTime.UtcNow + (max ?? TimeSpan.FromSeconds(5));
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                if (DateTime.UtcNow > deadline) return null;
                try { total += new FileInfo(f).Length; } catch (IOException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return total;
    }

    // ------------------------------------------------------------------ simple changes

    /// <summary>A file or folder name that works on Windows, macOS and Linux (or a clear refusal).</summary>
    public static string CleanName(string name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0 || n is "." or "..") throw new ArgumentException(L.T("Enter a name."));
        if (n.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || n.Any(char.IsControl))
            throw new ArgumentException(L.T("A name can't contain / \\ : * ? \" < > |"));
        if (n.Length > 240) throw new ArgumentException(L.T("The name is too long."));
        return n;
    }

    public static string Rename(string path, string newName)
    {
        var clean = CleanName(newName);
        var dir = Path.GetDirectoryName(path.TrimEnd('/', '\\')) ?? throw new ArgumentException(L.T("A root can't be renamed."));
        var target = Path.Combine(dir, clean);
        if (string.Equals(target, path, StringComparison.Ordinal)) return path;
        bool caseOnly = string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target))) throw new IOException(L.T("\"{0}\" already exists here.", clean));
        if (Directory.Exists(path))
        {
            if (caseOnly) { var tmp = path + ".kna-rename"; Directory.Move(path, tmp); Directory.Move(tmp, target); }
            else Directory.Move(path, target);
        }
        else if (File.Exists(path)) File.Move(path, target);
        else throw new FileNotFoundException(L.T("Not found: {0}", path));
        return target;
    }

    public static string CreateFolder(string parent, string name)
    {
        var target = Path.Combine(parent, CleanName(name));
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException(L.T("\"{0}\" already exists here.", Path.GetFileName(target)));
        Directory.CreateDirectory(target);
        return target;
    }

    /// <summary>"name.ext", or "name (2).ext" when it exists already: nothing is ever overwritten.</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        bool isDir = Directory.Exists(path);
        var stem = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        var ext = isDir ? "" : Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    // ------------------------------------------------------------------ copy and move (background, with progress)

    /// <summary>
    /// Copies or moves <paramref name="paths"/> into <paramref name="destination"/> in the background (one operation at
    /// a time). A move within one disk is instant; across disks it copies then deletes. Same names get " (2)".
    /// </summary>
    public FileOperation Transfer(IReadOnlyList<string> paths, string destination, bool move, Guid owner)
    {
        foreach (var p in paths)
        {
            var full = Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar);
            var dest = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
            if (Directory.Exists(full) && (dest == full || dest.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                throw new ArgumentException(L.T("A folder can't go inside itself: {0}", Path.GetFileName(full)));
        }
        var op = new FileOperation
        {
            Kind = move ? FileOpKind.Move : FileOpKind.Copy, Owner = owner,
            Title = (move ? L.T("Moving {0} item(s) to {1}", paths.Count, Path.GetFileName(destination.TrimEnd('/', '\\')))
                          : L.T("Copying {0} item(s) to {1}", paths.Count, Path.GetFileName(destination.TrimEnd('/', '\\')))),
            TotalItems = paths.Count,
        };
        Start(op, async ct =>
        {
            op.TotalBytes = paths.Sum(p => Directory.Exists(p) ? FolderSize(p, TimeSpan.FromSeconds(10)) ?? 0 : File.Exists(p) ? new FileInfo(p).Length : 0);
            foreach (var p in paths)
            {
                ct.ThrowIfCancellationRequested();
                var target = Unique(Path.Combine(destination, Path.GetFileName(p.TrimEnd('/', '\\'))));
                if (Path.GetFileName(target) != Path.GetFileName(p.TrimEnd('/', '\\'))) op.Renamed.Add(Path.GetFileName(target));
                op.Current = Path.GetFileName(p);
                Changed?.Invoke(op);
                if (move && TryInstantMove(p, target))
                {
                    op.DoneBytes += Directory.Exists(target) ? 0 : new FileInfo(target).Length;
                }
                else
                {
                    await CopyTreeAsync(p, target, op, ct);
                    if (move)
                    {
                        if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                        else File.Delete(p);
                    }
                }
                op.DoneItems++;
                Changed?.Invoke(op);
            }
        });
        return op;
    }

    private static bool TryInstantMove(string source, string target)
    {
        try
        {
            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target);
            return true;
        }
        catch (IOException) { return false; }   // another disk: copy, then delete
    }

    private async Task CopyTreeAsync(string source, string target, FileOperation op, CancellationToken ct)
    {
        if (Directory.Exists(source))
        {
            Directory.CreateDirectory(target);
            foreach (var d in Directory.EnumerateDirectories(source))
                await CopyTreeAsync(d, Path.Combine(target, Path.GetFileName(d)), op, ct);
            foreach (var f in Directory.EnumerateFiles(source))
                await CopyFileAsync(f, Path.Combine(target, Path.GetFileName(f)), op, ct);
            return;
        }
        await CopyFileAsync(source, target, op, ct);
    }

    private async Task CopyFileAsync(string source, string target, FileOperation op, CancellationToken ct)
    {
        var part = target + ".kna-copy";
        var last = DateTime.UtcNow;
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4 << 20, useAsync: true))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 4 << 20, useAsync: true))
            {
                var buffer = new byte[4 << 20];
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    op.DoneBytes += n;
                    if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(400)) { last = DateTime.UtcNow; Changed?.Invoke(op); }
                }
            }
            File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(source));
            File.Move(part, target);
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { }
            throw;
        }
    }

    private void Start(FileOperation op, Func<CancellationToken, Task> work)
    {
        _ops[op.Id] = op;
        Changed?.Invoke(op);
        _ = Task.Run(async () =>
        {
            await _one.WaitAsync();
            try { await work(op.Cancel.Token); }
            catch (OperationCanceledException) { op.Error = L.T("Stopped."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { op.Error = ex.Message; }
            finally
            {
                op.Finished = true;
                op.Current = null;
                _one.Release();
                Changed?.Invoke(op);
                if (op.Error is null) _ops.TryRemove(op.Id, out _);
            }
        });
    }

    // ------------------------------------------------------------------ trash

    /// <summary>
    /// Moves items into the trash of the folder each one is under (<paramref name="trashRootOf"/>: the root that
    /// holds it), instantly (same disk); they can be put back for <see cref="TrashKept"/>.
    /// </summary>
    public int Trash(IEnumerable<string> paths, Func<string, string> trashRootOf)
    {
        int n = 0;
        foreach (var p in paths)
        {
            var path = p.TrimEnd('/', '\\');
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            // The root's trash; when it can't be written or is on another disk (a mount inside the root), the trash
            // of the item's own folder: putting in the trash is always an instant move, never a copy.
            try { TrashInto(path, trashRootOf(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { TrashInto(path, Path.GetDirectoryName(path)!); }
            n++;
        }
        return n;
    }

    private void TrashInto(string path, string root)
    {
        var trash = Path.Combine(root, TrashFolderName);
        var holder = Path.Combine(trash, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(holder);
        HideOnWindows(trash);
        File.WriteAllText(Path.Combine(holder, TrashInfo), JsonSerializer.Serialize(new TrashInfoFile(path, DateTimeOffset.Now), SettingsStore.Json));
        var target = Path.Combine(holder, Path.GetFileName(path));
        try
        {
            if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
        }
        catch
        {
            try { Directory.Delete(holder, true); } catch (IOException) { }
            throw;
        }
        RememberPlace(trash);
    }

    private static void HideOnWindows(string dir)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What waits in the trash of these roots (items older than <see cref="TrashKept"/> are deleted on the way).</summary>
    public IReadOnlyList<TrashItem> TrashItems(IEnumerable<string> roots, Func<string, bool> allowed)
    {
        var items = new List<TrashItem>();
        List<string> places;
        lock (_places) places = [.. roots.Select(r => Path.Combine(r, TrashFolderName)), .. _places.Where(allowed)];
        foreach (var trash in places.Distinct())
        {
            if (!Directory.Exists(trash)) continue;
            foreach (var holder in Directory.EnumerateDirectories(trash))
            {
                try
                {
                    var info = JsonSerializer.Deserialize<TrashInfoFile>(File.ReadAllText(Path.Combine(holder, TrashInfo)), SettingsStore.Json)!;
                    var item = Directory.EnumerateFileSystemEntries(holder).FirstOrDefault(e => Path.GetFileName(e) != TrashInfo);
                    if (item is null || DateTimeOffset.Now - info.Deleted > TrashKept) { Directory.Delete(holder, true); continue; }
                    bool dir = Directory.Exists(item);
                    items.Add(new TrashItem(Path.GetFileName(holder), Path.GetFileName(item), info.Original, info.Deleted, dir,
                        dir ? 0 : new FileInfo(item).Length, holder));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentNullException) { }
            }
        }
        return items.OrderByDescending(i => i.Deleted).ToList();
    }

    /// <summary>Puts trash items back where they were (" (2)" when that name is taken again); returns where each went.</summary>
    public static IReadOnlyList<string> Restore(IEnumerable<TrashItem> items)
    {
        var back = new List<string>();
        foreach (var t in items)
        {
            var item = Path.Combine(t.Holder, t.Name);
            if (!File.Exists(item) && !Directory.Exists(item)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(t.Original)!);
            var target = Unique(t.Original);
            if (Directory.Exists(item)) Directory.Move(item, target); else File.Move(item, target);
            Directory.Delete(t.Holder, true);
            back.Add(target);
        }
        return back;
    }

    /// <summary>Deletes trash items for good (in the background: a folder of films takes a moment).</summary>
    public FileOperation Empty(IReadOnlyList<TrashItem> items, Guid owner)
    {
        var op = new FileOperation { Kind = FileOpKind.Empty, Owner = owner, Title = L.T("Emptying the trash ({0} item(s))", items.Count), TotalItems = items.Count };
        Start(op, ct =>
        {
            foreach (var t in items)
            {
                ct.ThrowIfCancellationRequested();
                op.Current = t.Name;
                if (Directory.Exists(t.Holder)) Directory.Delete(t.Holder, true);
                op.DoneItems++;
                Changed?.Invoke(op);
            }
            return Task.CompletedTask;
        });
        return op;
    }
}
