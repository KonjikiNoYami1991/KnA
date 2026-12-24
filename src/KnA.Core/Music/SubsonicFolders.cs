using System.Net;
using System.Text.Json.Serialization;
using KnA.Core.Localization;
using Renci.SshNet;
using Renci.SshNet.Common;
using SMBLibrary;
using SMBLibrary.Client;
using SmbFileAttributes = SMBLibrary.FileAttributes;

namespace KnA.Core.Music;

/// <summary>How KnA reaches a library's music folder it cannot mount: SFTP or SMB (2 / 3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubsonicRemoteKind>))]
public enum SubsonicRemoteKind { Sftp, Smb }

/// <summary>
/// A library's music folder reached by KnA's own client (no mount needed): SFTP (SSH.NET, MIT) or SMB 2/3
/// (SMBLibrary, LGPL-3.0-or-later, linked as its own assembly), both pure .NET on every platform of the packages.
/// The password is in the keychain on the desktop, in <see cref="Secret"/> on a KnA server (never sent to browsers).
/// </summary>
public sealed record SubsonicRemote
{
    public SubsonicRemoteKind Kind { get; init; } = SubsonicRemoteKind.Sftp;
    public string Host { get; init; } = "";
    /// <summary>SFTP only (0 = 22); SMB is always reached on 445 (SMBLibrary's client takes no port).</summary>
    public int Port { get; init; }
    public string User { get; init; } = "";
    /// <summary>SMB: the share ("music").</summary>
    public string? Share { get; init; }
    /// <summary>The library's folder: SFTP an absolute path ("/srv/music"), SMB a folder of the share ("" = its root).</summary>
    public string Folder { get; init; } = "";
    /// <summary>SFTP: the server's host key (SHA-256 fingerprint), pinned at the first connection.</summary>
    public string? HostKey { get; init; }
    /// <summary>The password; with an SSH key, its passphrase (none = the key is not encrypted).</summary>
    public string? Secret { get; init; }
    /// <summary>SFTP on a KnA server: the private key itself (OpenSSH, PEM or PuTTY), a secret like the password.</summary>
    public string? Key { get; init; }
    /// <summary>SFTP on the desktop: the private key's file, read when connecting and never copied. A server ignores it (<see cref="SubsonicAccounts.MergeRemote"/>).</summary>
    public string? KeyFile { get; init; }

    [JsonIgnore] public bool UsesKey => Kind == SubsonicRemoteKind.Sftp && (!string.IsNullOrEmpty(Key) || !string.IsNullOrEmpty(KeyFile));
    [JsonIgnore] public int EffectivePort => Kind == SubsonicRemoteKind.Smb ? 445 : Port > 0 ? Port : 22;
    [JsonIgnore] public string KeychainKey => KnA.Core.Remote.SecretStores.Key($"subsonic-{Kind.ToString().ToLowerInvariant()}:{Host}:{EffectivePort}", User);
    [JsonIgnore] public string Display => Kind == SubsonicRemoteKind.Sftp
        ? $"sftp://{User}@{Host}{(Port > 0 && Port != 22 ? ":" + Port : "")}{Folder}"
        : $"\\\\{Host}\\{Share}{(Folder.Length > 0 ? "\\" + Folder.Replace('/', '\\') : "")}";
}

/// <summary>A file or a folder inside a library's music folder.</summary>
public readonly record struct SubsonicFolderEntry(string Name, bool IsFolder, long Size);

/// <summary>A library's music folder KnA writes into: a local / mounted folder, or one reached over SFTP / SMB.</summary>
public interface ISubsonicFolder : IAsyncDisposable
{
    /// <summary>"\\nas\music", "sftp://…", "/mnt/music": for messages and the log.</summary>
    string Display { get; }
    /// <summary>Where these path parts are, said for the log and the job ("/mnt/music/A/b.opus", "sftp://…/A/b.opus").</summary>
    string PathOf(IReadOnlyList<string> parts);
    /// <summary>Connects and checks that KnA can write there (a temporary file made and removed): null, or why not.</summary>
    Task<string?> TestAsync(CancellationToken ct);
    /// <summary>The size of a file below the folder (path parts), or null when there is none.</summary>
    Task<long?> SizeAsync(IReadOnlyList<string> parts, CancellationToken ct);
    /// <summary>What a folder holds (path parts; none = the music folder itself); empty when it cannot be read.</summary>
    Task<IReadOnlyList<SubsonicFolderEntry>> ListAsync(IReadOnlyList<string> parts, CancellationToken ct);
    /// <summary>Up to <paramref name="count"/> bytes of a file from <paramref name="offset"/> (fewer at its end).</summary>
    Task<byte[]> ReadAsync(IReadOnlyList<string> parts, long offset, int count, CancellationToken ct);
    /// <summary>
    /// Copies a local file to <paramref name="parts"/> under a temporary name, then renames it; an existing file is
    /// replaced only with <paramref name="overwrite"/> (otherwise <see cref="IOException"/>).
    /// </summary>
    Task WriteAsync(string localFile, IReadOnlyList<string> parts, bool overwrite, CancellationToken ct);
}

/// <summary>A folder of this machine (a local disk, a mounted share, a Docker volume).</summary>
public sealed class LocalSubsonicFolder(string root) : ISubsonicFolder
{
    public string Display => root;
    public string PathOf(IReadOnlyList<string> parts) => Path.Combine([root, .. parts]);
    public Task<string?> TestAsync(CancellationToken ct) => Task.FromResult(SubsonicWriteBack.Test(root));

    public Task<long?> SizeAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var f = Path.Combine([root, .. parts]);
        try { return Task.FromResult<long?>(File.Exists(f) ? new FileInfo(f).Length : null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<long?>(null); }
    }

    public Task<IReadOnlyList<SubsonicFolderEntry>> ListAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        try
        {
            return Task.FromResult<IReadOnlyList<SubsonicFolderEntry>>(new DirectoryInfo(Path.Combine([root, .. parts])).EnumerateFileSystemInfos()
                .Select(e => e is FileInfo f ? new SubsonicFolderEntry(f.Name, false, ((f.ResolveLinkTarget(true) as FileInfo) ?? f) is { Exists: true } real ? real.Length : 0) : new SubsonicFolderEntry(e.Name, true, 0)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<IReadOnlyList<SubsonicFolderEntry>>([]); }
    }

    public async Task<byte[]> ReadAsync(IReadOnlyList<string> parts, long offset, int count, CancellationToken ct)
    {
        await using var f = File.OpenRead(Path.Combine([root, .. parts]));
        return await SubsonicWriteBack.ReadPartAsync(f, offset, count, ct);
    }

    public async Task WriteAsync(string localFile, IReadOnlyList<string> parts, bool overwrite, CancellationToken ct)
    {
        var dest = Path.Combine([root, .. parts]);
        var dir = Path.GetDirectoryName(dest)!;
        if (File.Exists(dest) && !overwrite) throw new IOException(L.T("Not written back: {0} is already there.", Path.GetFileName(dest)));
        var temp = Path.Combine(dir, MusicRunner.TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(dest));
        try
        {
            await using (var from = File.OpenRead(localFile))
            await using (var to = File.Create(temp))
                await from.CopyToAsync(to, ct);
            File.Move(temp, dest, overwrite);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// A folder over SFTP (SSH.NET). The host key is pinned: with none yet the first one seen is accepted and reported
/// (<see cref="SeenHostKey"/>, to be saved), afterwards a different key refuses the connection (as KnA's client mode
/// does with a server's self-signed certificate).
/// </summary>
public sealed class SftpSubsonicFolder(SubsonicRemote remote, string password) : ISubsonicFolder
{
    private SftpClient? _client;
    public string Display => remote.Display;
    /// <summary>The SHA-256 fingerprint of the host key the server showed.</summary>
    public string? SeenHostKey { get; private set; }

    private Renci.SshNet.AuthenticationMethod SignIn()
    {
        if (!remote.UsesKey) return new PasswordAuthenticationMethod(remote.User, password);
        try
        {
            using Stream key = !string.IsNullOrEmpty(remote.Key) ? new MemoryStream(System.Text.Encoding.UTF8.GetBytes(remote.Key.Trim() + "\n")) : File.OpenRead(remote.KeyFile!);
            return new PrivateKeyAuthenticationMethod(remote.User, new PrivateKeyFile(key, string.IsNullOrEmpty(password) ? null : password));
        }
        catch (SshPassPhraseNullOrEmptyException) { throw new IOException(L.T("SFTP: this SSH key is protected: enter its passphrase.")); }
        catch (Exception ex) when (ex is SshException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException
            or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            throw new IOException(L.T("SFTP: the SSH key cannot be used (wrong passphrase, or not a private key): {0}", ex.Message));
        }
    }

    private async Task<SftpClient> ClientAsync(CancellationToken ct)
    {
        if (_client is { IsConnected: true }) return _client;
        var client = new SftpClient(new ConnectionInfo(remote.Host, remote.EffectivePort, remote.User, SignIn())
            { Timeout = TimeSpan.FromSeconds(20) });
        client.HostKeyReceived += (_, e) =>
        {
            SeenHostKey = e.FingerPrintSHA256;
            e.CanTrust = string.IsNullOrEmpty(remote.HostKey) || string.Equals(remote.HostKey, e.FingerPrintSHA256, StringComparison.Ordinal);
        };
        try { await client.ConnectAsync(ct); }
        catch (SshConnectionException) when (!string.IsNullOrEmpty(remote.HostKey) && SeenHostKey is { } seen && seen != remote.HostKey)
        {
            client.Dispose();
            throw new IOException(L.T("The SFTP server's host key has changed ({0}, was {1}): KnA does not connect. If the server was reinstalled, use “Forget the key” in the library's settings.", seen, remote.HostKey));
        }
        catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or SshOperationTimeoutException)
        {
            client.Dispose();
            throw new IOException(ex is SshAuthenticationException ? remote.UsesKey ? L.T("SFTP: the server does not accept this SSH key for {0}.", remote.User) : L.T("SFTP: wrong user name or password.") : L.T("SFTP: {0}", ex.Message));
        }
        _client = client;
        return client;
    }

    private string RemotePath(IReadOnlyList<string> parts) => (remote.Folder.TrimEnd('/') + "/" + string.Join('/', parts)).Replace("//", "/");
    public string PathOf(IReadOnlyList<string> parts) => $"sftp://{remote.Host}{RemotePath(parts)}";

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        try
        {
            var c = await ClientAsync(ct);
            var probe = RemotePath([MusicRunner.TempPrefix + "write-test-" + Guid.NewGuid().ToString("N")[..8]]);
            await c.UploadFileAsync(new MemoryStream([0]), probe, ct);
            await c.DeleteFileAsync(probe, ct);
            return null;
        }
        catch (Exception ex) when (ex is IOException or SshException or SftpPermissionDeniedException or SftpPathNotFoundException)
        {
            return ex switch
            {
                SftpPermissionDeniedException => L.T("The folder is read-only for KnA: {0}", remote.Display),
                SftpPathNotFoundException => L.T("The folder is not reachable from here: {0}", remote.Display),
                _ => ex.Message,
            };
        }
    }

    public async Task<long?> SizeAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var c = await ClientAsync(ct);
        try { var a = await c.GetAttributesAsync(RemotePath(parts), ct); return a.IsRegularFile ? a.Size : null; }
        catch (SftpPathNotFoundException) { return null; }
    }

    public async Task<IReadOnlyList<SubsonicFolderEntry>> ListAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var c = await ClientAsync(ct);
        var found = new List<SubsonicFolderEntry>();
        try
        {
            await foreach (var e in c.ListDirectoryAsync(RemotePath(parts), ct))
            {
                if (e.Name is "." or "..") continue;
                if (e.IsDirectory || e.IsRegularFile) found.Add(new(e.Name, e.IsDirectory, e.Length));
                else if (e.IsSymbolicLink)   // a list describes the link itself: ask what it leads to
                    try
                    {
                        var to = await c.GetAttributesAsync(RemotePath([.. parts, e.Name]), ct);
                        if (to.IsDirectory || to.IsRegularFile) found.Add(new(e.Name, to.IsDirectory, to.Size));
                    }
                    catch (Exception ex) when (ex is SftpPathNotFoundException or SftpPermissionDeniedException) { }
            }
        }
        catch (Exception ex) when (ex is SftpPathNotFoundException or SftpPermissionDeniedException) { }
        catch (SshException ex) { throw new IOException(L.T("SFTP: {0}", ex.Message), ex); }
        return found;
    }

    public async Task<byte[]> ReadAsync(IReadOnlyList<string> parts, long offset, int count, CancellationToken ct)
    {
        var c = await ClientAsync(ct);
        try
        {
            await using var f = await c.OpenAsync(RemotePath(parts), FileMode.Open, FileAccess.Read, ct);
            return await SubsonicWriteBack.ReadPartAsync(f, offset, count, ct);
        }
        catch (SshException ex) { throw new IOException(L.T("SFTP: {0}", ex.Message), ex); }
    }

    public async Task WriteAsync(string localFile, IReadOnlyList<string> parts, bool overwrite, CancellationToken ct)
    {
        var c = await ClientAsync(ct);
        var dest = RemotePath(parts);
        var temp = RemotePath([.. parts.Take(parts.Count - 1), MusicRunner.TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(dest)]);
        try
        {
            if (await c.ExistsAsync(dest, ct))
            {
                if (!overwrite) throw new IOException(L.T("Not written back: {0} is already there.", parts[^1]));
                await using (var f = File.OpenRead(localFile)) await c.UploadFileAsync(f, temp, ct);
                await c.DeleteFileAsync(dest, ct);
            }
            else await using (var f = File.OpenRead(localFile)) await c.UploadFileAsync(f, temp, ct);
            // SFTP's own rename never replaces a file (draft-ietf-secsh-filexfer-02, SSH_FXP_RENAME)
            await c.RenameFileAsync(temp, dest, ct);
        }
        catch (SshException ex) { throw new IOException(L.T("SFTP: {0}", ex.Message), ex); }
        finally
        {
            try { if (await c.ExistsAsync(temp, ct)) await c.DeleteFileAsync(temp, ct); } catch (SshException) { }
        }
    }

    public ValueTask DisposeAsync()
    {
        try { _client?.Disconnect(); } catch (SshException) { }
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A folder of an SMB 2 / 3 share (SMBLibrary): NTLM sign-in, writes through a temporary name and a rename.</summary>
public sealed class SmbSubsonicFolder(SubsonicRemote remote, string password) : ISubsonicFolder
{
    private SMB2Client? _client;
    private ISMBFileStore? _share;
    public string Display => remote.Display;

    private ISMBFileStore Share()
    {
        if (_share is not null && _client is { IsConnected: true }) return _share;
        var client = new SMB2Client();
        bool connected = IPAddress.TryParse(remote.Host, out var ip)
            ? client.Connect(ip, SMBTransportType.DirectTCPTransport)
            : client.Connect(remote.Host, SMBTransportType.DirectTCPTransport);
        if (!connected) throw new IOException(L.T("SMB: {0} cannot be reached.", remote.Host));
        var (domain, user) = remote.User.Contains('\\') ? (remote.User.Split('\\')[0], remote.User.Split('\\')[1]) : ("", remote.User);
        var login = client.Login(domain, user, password);
        if (login != NTStatus.STATUS_SUCCESS)
        {
            client.Disconnect();
            throw new IOException(login is NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_ACCESS_DENIED ? L.T("SMB: wrong user name or password.") : L.T("SMB: sign-in refused ({0}).", login));
        }
        var share = client.TreeConnect(remote.Share ?? "", out var status);
        if (status != NTStatus.STATUS_SUCCESS || share is null)
        {
            client.Logoff();
            client.Disconnect();
            throw new IOException(L.T("SMB: the share {0} cannot be opened ({1}).", remote.Share ?? "", status));
        }
        _client = client;
        return _share = share;
    }

    private string RemotePath(IReadOnlyList<string> parts) =>
        string.Join('\\', new[] { remote.Folder.Replace('/', '\\').Trim('\\') }.Concat(parts).Where(p => p.Length > 0));
    public string PathOf(IReadOnlyList<string> parts) => $"\\\\{remote.Host}\\{remote.Share}\\{RemotePath(parts)}";

    private static void Check(NTStatus status, string what)
    {
        if (status == NTStatus.STATUS_SUCCESS) return;
        throw new IOException(status switch
        {
            NTStatus.STATUS_ACCESS_DENIED => L.T("SMB: no permission to write {0}.", what),
            NTStatus.STATUS_OBJECT_NAME_COLLISION => L.T("Not written back: {0} is already there.", what),
            NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_OBJECT_NAME_NOT_FOUND => L.T("The folder is not reachable from here: {0}", what),
            _ => L.T("SMB: {0} ({1}).", what, status),
        });
    }

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        try
        {
            var probe = MusicRunner.TempPrefix + "write-test-" + Guid.NewGuid().ToString("N")[..8];
            await WriteBytesAsync([0], [probe], false, ct);
            var share = Share();
            Check(share.CreateFile(out var h, out _, RemotePath([probe]), AccessMask.DELETE, SmbFileAttributes.Normal, ShareAccess.None,
                CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_DELETE_ON_CLOSE, null), probe);
            share.CloseFile(h);
            return null;
        }
        catch (IOException ex) { return ex.Message; }
    }

    public Task<long?> SizeAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var share = Share();
        var status = share.CreateFile(out var h, out _, RemotePath(parts), AccessMask.GENERIC_READ, SmbFileAttributes.Normal, ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE, null);
        if (status != NTStatus.STATUS_SUCCESS) return Task.FromResult<long?>(null);
        try
        {
            return Task.FromResult<long?>(share.GetFileInformation(out var info, h, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS
                && info is FileStandardInformation std && !std.Directory ? std.EndOfFile : null);
        }
        finally { share.CloseFile(h); }
    }

    public Task<IReadOnlyList<SubsonicFolderEntry>> ListAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var share = Share();
        if (share.CreateFile(out var h, out _, RemotePath(parts), AccessMask.GENERIC_READ, SmbFileAttributes.Directory, ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, null) != NTStatus.STATUS_SUCCESS)
            return Task.FromResult<IReadOnlyList<SubsonicFolderEntry>>([]);
        try
        {
            // ends with STATUS_NO_MORE_FILES, the list filled all the same
            share.QueryDirectory(out var all, h, "*", FileInformationClass.FileDirectoryInformation);
            return Task.FromResult<IReadOnlyList<SubsonicFolderEntry>>((all ?? []).OfType<FileDirectoryInformation>().Where(e => e.FileName is not ("." or ".."))
                .Select(e => new SubsonicFolderEntry(e.FileName, e.FileAttributes.HasFlag(SmbFileAttributes.Directory), e.EndOfFile)).ToList());
        }
        finally { share.CloseFile(h); }
    }

    public Task<byte[]> ReadAsync(IReadOnlyList<string> parts, long offset, int count, CancellationToken ct)
    {
        var share = Share();
        Check(share.CreateFile(out var h, out _, RemotePath(parts), AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, SmbFileAttributes.Normal, ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), parts[^1]);
        try
        {
            var got = new List<byte>(count);
            while (got.Count < count)
            {
                ct.ThrowIfCancellationRequested();
                var status = share.ReadFile(out var data, h, offset + got.Count, (int)Math.Min(share.MaxReadSize, count - got.Count));
                if (status == NTStatus.STATUS_END_OF_FILE || data is null or { Length: 0 }) break;
                Check(status, parts[^1]);
                got.AddRange(data);
            }
            return Task.FromResult(got.ToArray());
        }
        finally { share.CloseFile(h); }
    }

    public async Task WriteAsync(string localFile, IReadOnlyList<string> parts, bool overwrite, CancellationToken ct) =>
        await WriteBytesAsync(await File.ReadAllBytesAsync(localFile, ct), parts, overwrite, ct);

    private Task WriteBytesAsync(byte[] bytes, IReadOnlyList<string> parts, bool overwrite, CancellationToken ct)
    {
        var share = Share();
        var dest = RemotePath(parts);
        var temp = RemotePath([.. parts.Take(parts.Count - 1), MusicRunner.TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(parts[^1])]);
        Check(share.CreateFile(out var h, out _, temp, AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE, SmbFileAttributes.Normal, ShareAccess.None,
            CreateDisposition.FILE_CREATE, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), temp);
        bool renamed = false;
        try
        {
            int max = (int)Math.Min(share.MaxWriteSize, 1 << 20);
            for (long offset = 0; offset < bytes.Length;)
            {
                ct.ThrowIfCancellationRequested();
                var chunk = bytes.AsSpan((int)offset, (int)Math.Min(max, bytes.Length - offset)).ToArray();
                Check(share.WriteFile(out var written, h, offset, chunk), temp);
                offset += written;
            }
            // the rename is the commit: the name appears only complete (MS-FSCC 2.4.42, FileRenameInformation)
            Check(share.SetFileInformation(h, new FileRenameInformationType2 { FileName = dest, ReplaceIfExists = overwrite }), parts[^1]);
            renamed = true;
        }
        finally
        {
            if (!renamed) share.SetFileInformation(h, new FileDispositionInformation { DeletePending = true });
            share.CloseFile(h);
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _share?.Disconnect();
            if (_client is { IsConnected: true }) { _client.Logoff(); _client.Disconnect(); }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        return ValueTask.CompletedTask;
    }
}

public static class SubsonicFolders
{
    /// <summary>The music folder of a library: its SFTP / SMB folder (with the password or an SSH key), else its local one; null without either.</summary>
    public static ISubsonicFolder? Of(string? localFolder, SubsonicRemote? remote, string? remotePassword) =>
        remote is { Host.Length: > 0 } r && (r.UsesKey || !string.IsNullOrEmpty(remotePassword))
            ? r.Kind == SubsonicRemoteKind.Sftp ? new SftpSubsonicFolder(r, remotePassword ?? "") : new SmbSubsonicFolder(r, remotePassword!)
            : !string.IsNullOrWhiteSpace(localFolder) ? new LocalSubsonicFolder(localFolder) : null;
}
