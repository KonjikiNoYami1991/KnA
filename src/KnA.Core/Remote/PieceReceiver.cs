using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.Core.Remote;

/// <summary>
/// This computer's side of a result sent back while it is written (<see cref="ResultPieces"/>): takes every finished
/// piece of the encoded video, checks it (size and SHA-256) and only then lets the server delete it. What is here
/// stays across a lost connection or a restart; pieces of an encode that started over are thrown away.
/// </summary>
public sealed class PieceReceiver(KnaClient client, Guid job, string folder)
{
    /// <summary>How often the server is asked for new pieces (settable for tests).</summary>
    public static TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(3);

    public string Folder { get; } = folder;
    private string SessionPath => Path.Combine(Folder, "session.txt");

    /// <summary>Where the pieces of a job wait on this computer: KnA's hidden work folder next to the result.</summary>
    public static string FolderFor(string outputFolder, Guid job) =>
        Path.Combine(outputFolder, WorkFolders.FolderName, "in-" + job.ToString("N")[..12]);

    /// <summary>One look at the server: takes what is ready. The video when all of it is here, null when there is more to come.</summary>
    public async Task<ReceivedVideo?> TakeAsync(CancellationToken ct)
    {
        var view = await client.PiecesAsync(job, ct);
        Prepare(view.Session);
        foreach (var p in view.Pieces)
        {
            var file = PathOf(p.Index);
            if (!await IsWholeAsync(file, p, ct))
            {
                if (p.Collected) throw new PiecesLostException();
                await DownloadAsync(p, file, ct);
            }
            if (!p.Collected) await client.PieceCollectedAsync(job, view.Session, p.Index, ct);
        }
        return view.Complete && view.Pieces.Count > 0
            ? new ReceivedVideo([.. view.Pieces.OrderBy(p => p.Index).Select(p => PathOf(p.Index))], view.Start, Folder) : null;
    }

    private string PathOf(int index) => Path.Combine(Folder, $"piece_{index:00000}.mkv");

    private void Prepare(string session)
    {
        if (File.Exists(SessionPath) && File.ReadAllText(SessionPath) == session) return;
        if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
        var root = Directory.GetParent(Folder)!;
        bool existed = root.Exists;
        Directory.CreateDirectory(Folder);
        if (!existed && OperatingSystem.IsWindows()) root.Attributes |= FileAttributes.Hidden;
        File.WriteAllText(SessionPath, session);
    }

    private readonly HashSet<int> _checked = [];

    /// <summary>The piece is here and intact (its checksum is read once per run, its size every time).</summary>
    private async Task<bool> IsWholeAsync(string file, ResultPiece p, CancellationToken ct)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != p.Bytes) return false;
        if (_checked.Contains(p.Index)) return true;
        if (await HashAsync(file, ct) != p.Sha256) return false;
        _checked.Add(p.Index);
        return true;
    }

    private async Task DownloadAsync(ResultPiece p, string file, CancellationToken ct)
    {
        var part = file + ".part";
        // A piece cut by a lost connection goes on from where it was; if it doesn't add up, it is taken again whole.
        for (int attempt = 0; ; attempt++)
        {
            await client.DownloadPieceAsync(job, p.Index, part, ct);
            if (new FileInfo(part).Length == p.Bytes && await HashAsync(part, ct) == p.Sha256) break;
            File.Delete(part);
            if (attempt >= 2) throw new InvalidDataException(L.T("a piece of the video arrives damaged"));
        }
        File.Move(part, file, overwrite: true);
        _checked.Add(p.Index);
    }

    private static async Task<string> HashAsync(string file, CancellationToken ct)
    {
        await using var s = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct));
    }

    /// <summary>The file is made: the pieces go, and the work folder when nothing else is in it.</summary>
    public void Clean()
    {
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            var root = Path.GetDirectoryName(Folder)!;
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The job's edits as this computer sees them: the server's placeholder is the local source, and the files added
    /// to the job on the server (subtitles, audio, fonts) are brought here.
    /// </summary>
    public async Task<JobEdit> LocalEditAsync(JobEdit edit, string serverSource, string localSource, string outputFolder, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal) { [serverSource] = localSource };
        var files = edit.ExternalFiles.Concat(edit.Tracks?.Select(t => t.File) ?? []).Where(f => f.Length > 0 && f != serverSource).Distinct().ToList();
        for (int i = 0; i < files.Count; i++)
        {
            // Numbered folders: two files with the same name stay two files with their own name.
            var name = files[i].Split('/', '\\')[^1];
            var local = Path.Combine(Folder, "ext", i.ToString(System.Globalization.CultureInfo.InvariantCulture), name);
            if (!File.Exists(local)) await client.SaveToFileAsync("api/files/download?path=" + Uri.EscapeDataString(files[i]), local, ct);
            map[files[i]] = local;
        }
        return edit with
        {
            OutputFolder = outputFolder,
            ExternalFiles = [.. edit.ExternalFiles.Select(f => map.GetValueOrDefault(f, f))],
            Tracks = edit.Tracks?.Select(t => t with { File = map.GetValueOrDefault(t.File, t.File) }).ToList(),
        };
    }
}

/// <summary>Pieces the server already deleted are no longer on this computer: only a new encode brings them back.</summary>
public sealed class PiecesLostException() : Exception(L.T("Pieces of the video already taken from the server are no longer on this computer."));
