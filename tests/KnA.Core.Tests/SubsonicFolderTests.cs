using KnA.Core.Music;
using Xunit;

namespace KnA.Core.Tests;

/// <summary>
/// Writing back over SFTP and SMB against real servers, when the environment names one (skipped otherwise):
/// KNA_TEST_SFTP / KNA_TEST_SMB = "host|port|user|password|folder|local folder" (SMB: folder = "share/path"; the local
/// folder is where that folder is on this machine, to check what was written).
/// </summary>
public class SubsonicFolderTests
{
    private static (SubsonicRemote Remote, string Password, string Local)? Server(string variable, SubsonicRemoteKind kind)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } v) return null;
        var p = v.Split('|');
        var share = kind == SubsonicRemoteKind.Smb ? p[4].Split('/', 2) : null;
        return (new SubsonicRemote
        {
            Kind = kind, Host = p[0], Port = int.Parse(p[1]), User = p[2], Share = share?[0],
            Folder = kind == SubsonicRemoteKind.Smb ? share!.Length > 1 ? share[1] : "" : p[4],
        }, p[3], p[5]);
    }

    private static async Task RoundTrip(SubsonicRemote remote, string password, string local, Func<ISubsonicFolder, Task>? more = null)
    {
        var album = Path.Combine(local, "Artist " + Guid.NewGuid().ToString("N")[..6], "Album");
        Directory.CreateDirectory(album);
        if (!OperatingSystem.IsWindows())   // the server's user writes there, as the library's own user would
            foreach (var d in new[] { album, Path.GetDirectoryName(album)! }) File.SetUnixFileMode(d, (UnixFileMode)0b111_111_111);
        await File.WriteAllBytesAsync(Path.Combine(album, "01 Song.flac"), new byte[123]);
        var parts = new[] { Path.GetFileName(Path.GetDirectoryName(album)!), "Album" };
        var output = Path.Combine(Path.GetTempPath(), "01 Song.opus");
        await File.WriteAllTextAsync(output, "converted");
        try
        {
            await using var folder = SubsonicFolders.Of(null, remote, password)!;
            Assert.Null(await folder.TestAsync(CancellationToken.None));
            var (original, skip) = await SubsonicWriteBack.LocateAsync(folder, "/music/" + string.Join('/', parts) + "/01 Song.flac", 123, null, CancellationToken.None);
            Assert.Equal(1, skip);
            var dest = await SubsonicWriteBack.WriteAsync(folder, output, original!, overwrite: false, CancellationToken.None);
            Assert.Equal("converted", await File.ReadAllTextAsync(Path.Combine(album, "01 Song.opus")));
            Assert.Equal(9, await folder.SizeAsync(dest, CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() => SubsonicWriteBack.WriteAsync(folder, output, original!, overwrite: false, CancellationToken.None));
            await File.WriteAllTextAsync(output, "converted again");
            await SubsonicWriteBack.WriteAsync(folder, output, original!, overwrite: true, CancellationToken.None);
            Assert.Equal("converted again", await File.ReadAllTextAsync(Path.Combine(album, "01 Song.opus")));
            Assert.DoesNotContain(Directory.GetFiles(local, "*", SearchOption.AllDirectories), f => Path.GetFileName(f).StartsWith(MusicRunner.TempPrefix));
            if (more is not null) await more(folder);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(album)!, true);
            File.Delete(output);
        }
    }

    [Fact]
    public async Task Sftp_writes_back_and_pins_the_host_key()
    {
        if (Server("KNA_TEST_SFTP", SubsonicRemoteKind.Sftp) is not var (remote, password, local)) return;
        string? key = null;
        await RoundTrip(remote, password, local, f => { key = ((SftpSubsonicFolder)f).SeenHostKey; return Task.CompletedTask; });
        Assert.False(string.IsNullOrEmpty(key));
        await using (var pinned = SubsonicFolders.Of(null, remote with { HostKey = key }, password)!)
            Assert.Null(await pinned.TestAsync(CancellationToken.None));
        await using var other = SubsonicFolders.Of(null, remote with { HostKey = "AAAAnot-the-key" }, password)!;
        Assert.Contains("host key has changed", await other.TestAsync(CancellationToken.None));
        await using var wrong = SubsonicFolders.Of(null, remote, password + "x")!;
        Assert.Contains("wrong user name or password", await wrong.TestAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Smb_writes_back()
    {
        if (Server("KNA_TEST_SMB", SubsonicRemoteKind.Smb) is not var (remote, password, local)) return;
        await RoundTrip(remote, password, local);
        await using var wrong = SubsonicFolders.Of(null, remote, password + "x")!;
        Assert.Contains("wrong user name or password", await wrong.TestAsync(CancellationToken.None));
    }
}
