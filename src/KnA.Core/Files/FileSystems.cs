using System.Text.Json;
using KnA.Core.Localization;
using KnA.Core.Remote;
using KnA.Core.Settings;

namespace KnA.Core.Files;

/// <summary>A folder as the file manager shows it.</summary>
public sealed record FolderView(string? Path, string? Parent, IReadOnlyList<FileItem> Items, IReadOnlyList<string> Roots, bool Writable,
    long? FreeBytes = null, long? TotalBytes = null);

/// <summary>The properties pane: dates, size, the media's streams.</summary>
public sealed record FileDetails(FileItem Item, long? FolderSize, DateTime? Created, string? MediaSummary, IReadOnlyList<string> Streams, string? MediaError, bool Writable);

/// <summary>A background copy / move / empty-trash as the file manager shows it.</summary>
public sealed record FileOpInfo(Guid Id, string Title, double Percent, int DoneItems, int TotalItems, long DoneBytes, long TotalBytes,
    string? Current, bool Finished, string? Error, IReadOnlyList<string> Renamed);

/// <summary>
/// The folders the desktop file manager works on: this computer's (<see cref="LocalFileSystem"/>) or a KnA server's
/// (<see cref="RemoteFileSystem"/>, the web UI's API). The window is the same for both.
/// </summary>
public interface IFileSystem
{
    string Name { get; }
    /// <summary>The trash is KnA's own (listed, put back, emptied here); otherwise it is the system's.</summary>
    bool HasOwnTrash { get; }
    Task<FolderView> BrowseAsync(string? path, bool hidden, CancellationToken ct = default);
    Task<string> CreateFolderAsync(string parent, string name);
    Task<string> RenameAsync(string path, string name);
    Task<int> TrashAsync(IReadOnlyList<string> paths);
    Task<IReadOnlyList<TrashItem>> TrashItemsAsync();
    Task<IReadOnlyList<string>> RestoreAsync(IReadOnlyList<string> ids);
    Task EmptyTrashAsync(IReadOnlyList<string>? ids);
    Task TransferAsync(IReadOnlyList<string> paths, string destination, bool move);
    /// <summary>Files of this computer copied (or, on a server, uploaded) into <paramref name="destination"/>.</summary>
    Task ImportAsync(IReadOnlyList<string> localPaths, string destination, IProgress<string>? status = null);
    Task<IReadOnlyList<FileItem>> SearchAsync(string folder, string query, bool hidden, CancellationToken ct = default);
    Task<FileDetails> DetailsAsync(string path, CancellationToken ct = default);
    /// <summary>A small picture of a video or image, as a local file (null when there is none).</summary>
    Task<string?> ThumbnailAsync(string path, int width, CancellationToken ct = default);
    Task CancelOperationAsync(Guid id);
    event Action<FileOpInfo>? OperationChanged;
}

/// <summary>This computer's disks; deleted items go to the system's trash (Recycle Bin, Finder, the desktop's trash).</summary>
public sealed class LocalFileSystem : IFileSystem
{
    private readonly FileOperations _ops = new();
    private readonly Func<Tools.FfmpegTools?> _tools;
    private readonly string _thumbs;
    private readonly Guid _me = Guid.NewGuid();

    public LocalFileSystem(Func<Tools.FfmpegTools?> tools, string dataDirectory)
    {
        _tools = tools;
        _thumbs = Path.Combine(dataDirectory, "thumbnails");
        _ops.Changed += o => OperationChanged?.Invoke(Info(o));
    }

    public string Name => L.T("This computer");
    public bool HasOwnTrash => false;
    public event Action<FileOpInfo>? OperationChanged;

    internal static FileOpInfo Info(FileOperation o) =>
        new(o.Id, o.Title, o.Percent, o.DoneItems, o.TotalItems, o.DoneBytes, o.TotalBytes, o.Current, o.Finished, o.Error, [.. o.Renamed]);

    public static IReadOnlyList<string> LocalRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>();
        if (home.Length > 0) list.Add(home);
        foreach (var special in new[] { Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.Desktop })
            if (Environment.GetFolderPath(special) is { Length: > 0 } p && Directory.Exists(p)) list.Add(p);
        var downloads = Path.Combine(home, "Downloads");
        if (Directory.Exists(downloads)) list.Add(downloads);
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network))
            {
                var root = d.RootDirectory.FullName;
                if (!OperatingSystem.IsWindows() && (root.StartsWith("/proc") || root.StartsWith("/sys") || root.StartsWith("/dev") || root.StartsWith("/run")
                                                     || root.StartsWith("/snap") || root.StartsWith("/boot") || root.StartsWith("/var/lib"))) continue;
                list.Add(root);
            }
        }
        catch (IOException) { }
        return list.Distinct().ToList();
    }

    public Task<FolderView> BrowseAsync(string? path, bool hidden, CancellationToken ct = default) => Task.Run(() =>
    {
        var roots = LocalRoots();
        if (string.IsNullOrWhiteSpace(path))
            return new FolderView(null, null, roots.Select(r => FileOperations.Item(r) with { Kind = "root", Name = r }).ToList(), roots, false);
        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException(L.T("Not found: {0}", full));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = hidden ? 0 : FileAttributes.Hidden | FileAttributes.System };
        var items = Directory.EnumerateFileSystemEntries(full, "*", options)
            .Where(e => hidden || !Path.GetFileName(e).StartsWith('.'))
            .Select(e => { try { return FileOperations.Item(e); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } })
            .OfType<FileItem>().ToList();
        var space = FileOperations.Space(full);
        bool writable;
        try { writable = !new DirectoryInfo(full).Attributes.HasFlag(FileAttributes.ReadOnly); } catch (IOException) { writable = false; }
        return new FolderView(full, Path.GetDirectoryName(full.TrimEnd(Path.DirectorySeparatorChar)) is { } parent && full != Path.GetPathRoot(full) ? parent : "",
            items, roots, writable, space?.Free, space?.Total);
    }, ct);

    public Task<string> CreateFolderAsync(string parent, string name) => Task.FromResult(FileOperations.CreateFolder(parent, name));
    public Task<string> RenameAsync(string path, string name) => Task.FromResult(FileOperations.Rename(path, name));
    public Task<int> TrashAsync(IReadOnlyList<string> paths) => Task.Run(() => SystemTrash.Move(paths));
    public Task<IReadOnlyList<TrashItem>> TrashItemsAsync() => Task.FromResult<IReadOnlyList<TrashItem>>([]);
    public Task<IReadOnlyList<string>> RestoreAsync(IReadOnlyList<string> ids) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task EmptyTrashAsync(IReadOnlyList<string>? ids) => Task.CompletedTask;
    public Task TransferAsync(IReadOnlyList<string> paths, string destination, bool move) { _ops.Transfer(paths, destination, move, _me); return Task.CompletedTask; }
    public Task ImportAsync(IReadOnlyList<string> localPaths, string destination, IProgress<string>? status = null) => TransferAsync(localPaths, destination, move: false);
    public Task<IReadOnlyList<FileItem>> SearchAsync(string folder, string query, bool hidden, CancellationToken ct = default) =>
        Task.Run(() => FileOperations.Search(folder, query, hidden, _ => true, ct: ct), ct);
    public Task CancelOperationAsync(Guid id) { _ops.CancelOperation(id, _me); return Task.CompletedTask; }

    public async Task<FileDetails> DetailsAsync(string path, CancellationToken ct = default)
    {
        var item = FileOperations.Item(path);
        long? folderSize = item.IsDirectory ? await Task.Run(() => FileOperations.FolderSize(path), ct) : null;
        DateTime? created = null;
        try { created = item.IsDirectory ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        string? summary = null, error = null;
        var streams = new List<string>();
        if (item.Kind is "video" or "audio" or "subtitle" && _tools() is { } tools)
        {
            try
            {
                var m = await Media.MediaProber.For(tools).ProbeAsync(path, ct, requireVideo: false);
                summary = m.Summary;
                streams.AddRange(m.AllStreams.Select(s => $"{s.Kind} {s.CodecName}" + (s.Language is { } l ? " · " + l : "") + (s.Title is { Length: > 0 } t ? " · " + t : "")));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { error = ex.Message; }
        }
        return new FileDetails(item, folderSize, created, summary, streams, error, true);
    }

    public async Task<string?> ThumbnailAsync(string path, int width, CancellationToken ct = default) =>
        _tools() is { } tools ? await FileThumbnails.GetAsync(tools.Ffmpeg, path, width, _thumbs, ct) : null;
}

/// <summary>The system's own trash: Windows' Recycle Bin, the Finder's trash, the desktop's (gio) on Linux.</summary>
public static class SystemTrash
{
    public static int Move(IReadOnlyList<string> paths)
    {
        int n = 0;
        foreach (var p in paths)
        {
            if (!File.Exists(p) && !Directory.Exists(p)) continue;
            if (OperatingSystem.IsWindows()) Windows(p);
            else if (OperatingSystem.IsMacOS()) Run("osascript", ["-e", $"tell application \"Finder\" to delete POSIX file \"{p.Replace("\\", "\\\\").Replace("\"", "\\\"")}\""]);
            else Run("gio", ["trash", "--", p]);
            n++;
        }
        return n;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Windows(string p)
    {
        // The shell's own Recycle Bin (Microsoft.VisualBasic ships with .NET on Windows).
        if (Directory.Exists(p))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    private static void Run(string exe, string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        System.Diagnostics.Process? proc;
        try { proc = System.Diagnostics.Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { throw new IOException(L.T("The system's trash can't be reached ({0} is missing).", exe)); }
        using var p = proc!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(30_000);
        if (p.ExitCode != 0) throw new IOException(L.T("The system's trash refused it: {0}", err.Trim()));
    }
}

/// <summary>A KnA server's folders (the account's allowed ones), through the same API as the web UI's file manager.</summary>
public sealed class RemoteFileSystem : IFileSystem, IDisposable
{
    private sealed record Browse(string? Path, string? Parent, List<FileItem> Entries, List<string> Roots, bool Writable, long? FreeBytes, long? TotalBytes);
    private sealed record OpDto(Guid Id, string Title, double Percent, int DoneItems, int TotalItems, long DoneBytes, long TotalBytes, string? Current,
        bool Finished, string? Error, List<string>? Renamed);
    private sealed record Info(FileItem Item, long? FolderSize, DateTime? Created, Remote.MediaFile? Media, string? MediaError, bool Writable);
    private sealed record TrashDto(string Id, string Name, string Original, DateTimeOffset Deleted, bool IsDirectory, long Size);

    private readonly KnaClient _client;
    private readonly string _thumbs;
    private readonly Dictionary<Guid, OpDto> _running = [];
    private readonly CancellationTokenSource _life = new();
    private Task? _poll;

    public RemoteFileSystem(KnaClient client, string name, string cacheDirectory)
    {
        _client = client;
        Name = name;
        _thumbs = Path.Combine(cacheDirectory, "thumbnails");
    }

    public string Name { get; }
    public bool HasOwnTrash => true;
    public event Action<FileOpInfo>? OperationChanged;

    public async Task<FolderView> BrowseAsync(string? path, bool hidden, CancellationToken ct = default)
    {
        var b = await _client.GetAsync<Browse>("api/browse?mode=all&hidden=" + (hidden ? "true" : "false") + (path is null ? "" : "&path=" + Uri.EscapeDataString(path)), ct);
        return new FolderView(b.Path, b.Parent, b.Entries, b.Roots, b.Writable, b.FreeBytes, b.TotalBytes);
    }

    private async Task<string> PathOf(HttpMethod m, string url, object body) =>
        (await _client.SendJsonAsync<JsonElement>(m, url, body, CancellationToken.None)).GetProperty("path").GetString()!;

    public Task<string> CreateFolderAsync(string parent, string name) => PathOf(HttpMethod.Post, "api/files/folder", new { parent, name });
    public Task<string> RenameAsync(string path, string name) => PathOf(HttpMethod.Post, "api/files/rename", new { path, name });
    public async Task<int> TrashAsync(IReadOnlyList<string> paths) =>
        (await _client.SendJsonAsync<JsonElement>(HttpMethod.Post, "api/files/trash", new { paths }, CancellationToken.None)).GetProperty("trashed").GetInt32();

    public async Task<IReadOnlyList<TrashItem>> TrashItemsAsync() =>
        (await _client.GetAsync<List<TrashDto>>("api/files/trash", CancellationToken.None))
            .Select(t => new TrashItem(t.Id, t.Name, t.Original, t.Deleted, t.IsDirectory, t.Size, "")).ToList();

    public async Task<IReadOnlyList<string>> RestoreAsync(IReadOnlyList<string> ids) =>
        (await _client.SendJsonAsync<JsonElement>(HttpMethod.Post, "api/files/trash/restore", new { ids }, CancellationToken.None))
            .GetProperty("paths").EnumerateArray().Select(x => x.GetString()!).ToList();

    public async Task EmptyTrashAsync(IReadOnlyList<string>? ids) => Track(await _client.SendJsonAsync<OpDto>(HttpMethod.Post, "api/files/trash/empty", new { ids }, CancellationToken.None));

    public async Task TransferAsync(IReadOnlyList<string> paths, string destination, bool move) =>
        Track(await _client.SendJsonAsync<OpDto>(HttpMethod.Post, "api/files/transfer", new { paths, destination, move }, CancellationToken.None));

    public async Task ImportAsync(IReadOnlyList<string> localPaths, string destination, IProgress<string>? status = null)
    {
        foreach (var p in localPaths.Where(File.Exists))
        {
            status?.Report(L.T("Uploading {0} to the server…", Path.GetFileName(p)));
            await _client.UploadFileAsync(p, CancellationToken.None, destination);
        }
    }

    public Task<IReadOnlyList<FileItem>> SearchAsync(string folder, string query, bool hidden, CancellationToken ct = default) =>
        _client.GetAsync<IReadOnlyList<FileItem>>($"api/files/search?path={Uri.EscapeDataString(folder)}&q={Uri.EscapeDataString(query)}&hidden={(hidden ? "true" : "false")}", ct);

    public async Task<FileDetails> DetailsAsync(string path, CancellationToken ct = default)
    {
        var i = await _client.GetAsync<Info>("api/files/info?path=" + Uri.EscapeDataString(path), ct);
        var streams = i.Media?.Streams.Select(s => $"{s.Kind} {s.Codec}" + (s.Language is { } l ? " · " + l : "") + (s.Details is { } d ? " · " + d : "")
                                                    + (s.Title is { Length: > 0 } t ? " · " + t : "")).ToList() ?? [];
        return new FileDetails(i.Item, i.FolderSize, i.Created, i.Media?.Summary, streams, i.MediaError, i.Writable);
    }

    public async Task<string?> ThumbnailAsync(string path, int width, CancellationToken ct = default)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path + "|" + width)))[..24];
        var file = Path.Combine(_thumbs, key + ".jpg");
        if (File.Exists(file)) return file;
        try { return await _client.SaveToFileAsync($"api/files/thumb?path={Uri.EscapeDataString(path)}&w={width}", file, ct); }
        catch (RemoteException) { return null; }
    }

    public Task CancelOperationAsync(Guid id) => _client.PostAsync($"api/files/ops/{id}/cancel", null, CancellationToken.None);

    private static FileOpInfo Map(OpDto o) => new(o.Id, o.Title, o.Percent, o.DoneItems, o.TotalItems, o.DoneBytes, o.TotalBytes, o.Current, o.Finished, o.Error, o.Renamed ?? []);

    /// <summary>The server's progress is read every second while an operation runs; its end is reported once.</summary>
    private void Track(OpDto op)
    {
        lock (_running) _running[op.Id] = op;
        OperationChanged?.Invoke(Map(op));
        lock (_running) _poll ??= Task.Run(PollAsync);
    }

    private async Task PollAsync()
    {
        while (!_life.IsCancellationRequested)
        {
            await Task.Delay(800, _life.Token).ContinueWith(_ => { });
            List<OpDto> now;
            try { now = await _client.GetAsync<List<OpDto>>("api/files/ops", _life.Token); }
            catch (Exception ex) when (ex is RemoteException or OperationCanceledException or HttpRequestException) { continue; }
            List<OpDto> ended;
            lock (_running)
            {
                foreach (var o in now) _running[o.Id] = o;
                ended = _running.Values.Where(o => now.All(n => n.Id != o.Id) || now.First(n => n.Id == o.Id).Finished).ToList();
                foreach (var e in ended) _running.Remove(e.Id);
            }
            foreach (var o in now.Where(o => !o.Finished)) OperationChanged?.Invoke(Map(o));
            foreach (var e in ended)
            {
                var fin = now.FirstOrDefault(n => n.Id == e.Id) ?? e with { Finished = true, Percent = 100, Current = null };
                OperationChanged?.Invoke(Map(fin with { Finished = true }));
            }
            lock (_running) if (_running.Count == 0) { _poll = null; return; }
        }
    }

    public void Dispose() => _life.Cancel();
}
