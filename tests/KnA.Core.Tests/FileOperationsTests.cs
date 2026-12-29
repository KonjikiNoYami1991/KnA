using KnA.Core.Files;

namespace KnA.Core.Tests;

/// <summary>The file manager's operations on real folders.</summary>
public sealed class FileOperationsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-fo-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string F(string rel, int bytes = 10)
    {
        var p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    private static async Task Wait(FileOperations ops, FileOperation op)
    {
        for (int i = 0; i < 200 && !op.Finished; i++) await Task.Delay(25);
        Assert.True(op.Finished);
        Assert.Null(op.Error);
    }

    [Fact]
    public void Names_rename_and_new_folders()
    {
        Assert.Throws<ArgumentException>(() => FileOperations.CleanName("a/b"));
        Assert.Throws<ArgumentException>(() => FileOperations.CleanName(" .. "));
        var a = F("a.mkv");
        var b = FileOperations.Rename(a, "b.mkv");
        Assert.True(File.Exists(b));
        F("c.mkv");
        Assert.Throws<IOException>(() => FileOperations.Rename(b, "c.mkv"));   // never over another file
        var d = FileOperations.CreateFolder(_dir, "New");
        Assert.True(Directory.Exists(d));
        Assert.Throws<IOException>(() => FileOperations.CreateFolder(_dir, "New"));
        Assert.Equal(Path.Combine(_dir, "c (2).mkv"), FileOperations.Unique(Path.Combine(_dir, "c.mkv")));
    }

    [Fact]
    public async Task Copy_and_move_keep_both_names_and_refuse_a_folder_into_itself()
    {
        var ops = new FileOperations();
        var src = F("src/ep01.mkv", 3 << 20);
        F("src/sub/ep01.ita.srt");
        F("dst/ep01.mkv");
        var op = ops.Transfer([Path.Combine(_dir, "src")], Path.Combine(_dir, "dst"), move: false, Guid.Empty);
        await Wait(ops, op);
        Assert.True(File.Exists(Path.Combine(_dir, "dst", "src", "sub", "ep01.ita.srt")));
        Assert.Equal(3 << 20, new FileInfo(Path.Combine(_dir, "dst", "src", "ep01.mkv")).Length);
        var move = ops.Transfer([src], Path.Combine(_dir, "dst"), move: true, Guid.Empty);
        await Wait(ops, move);
        Assert.False(File.Exists(src));
        Assert.True(File.Exists(Path.Combine(_dir, "dst", "ep01 (2).mkv")));
        Assert.Contains("ep01 (2).mkv", move.Renamed);
        Assert.Throws<ArgumentException>(() => ops.Transfer([Path.Combine(_dir, "dst")], Path.Combine(_dir, "dst", "src"), true, Guid.Empty));
    }

    [Fact]
    public async Task The_trash_puts_back_and_empties()
    {
        var ops = new FileOperations(_dir);
        var root = Path.Combine(_dir, "root");
        var film = F("root/Film/dune.mkv");
        F("root/Film/keep.mkv");
        Assert.Equal(1, ops.Trash([film], _ => root));
        Assert.False(File.Exists(film));
        var items = ops.TrashItems([root], _ => true);
        var item = Assert.Single(items);
        Assert.Equal(film, item.Original);
        F("root/Film/dune.mkv");                                 // the name was taken again meanwhile
        var back = FileOperations.Restore(items);
        Assert.Equal(Path.Combine(root, "Film", "dune (2).mkv"), Assert.Single(back));
        Assert.Empty(ops.TrashItems([root], _ => true));
        ops.Trash([Path.Combine(root, "Film", "keep.mkv")], _ => root);
        await Wait(ops, ops.Empty(ops.TrashItems([root], _ => true), Guid.Empty));
        Assert.Empty(ops.TrashItems([root], _ => true));
    }

    [Fact]
    public void Search_finds_words_and_patterns_in_the_subfolders()
    {
        F("Anime/Frieren/Frieren - 01.mkv");
        F("Anime/Frieren/Frieren - 01.ita.ass");
        F("Film/Dune.mkv");
        Assert.Equal(2, FileOperations.Search(_dir, "frieren 01", false, _ => true).Count(i => !i.IsDirectory));
        Assert.Equal(["Dune.mkv", "Frieren - 01.mkv"], FileOperations.Search(_dir, "*.mkv", false, _ => true).Select(i => i.Name).Order());
        Assert.Empty(FileOperations.Search(_dir, "Dune", false, p => !p.Contains("Film")));
    }

    /// <summary>The first page of the file manager: "/" (or a drive's root) is one of them, and used to stop it.</summary>
    [Fact]
    public async Task The_places_of_this_computer_are_listed_with_its_root()
    {
        var root = Path.GetPathRoot(_dir)!;
        Assert.Equal("dir", FileOperations.Item(root).Kind);
        var fs = new LocalFileSystem(() => null, _dir);
        Assert.Equal(LocalFileSystem.LocalRoots(), (await fs.BrowseAsync(null, false)).Items.Select(i => i.Path));
    }

    /// <summary>The job and who looks at it ask at the same moment: the folder is never taken for a read-only one.</summary>
    [Fact]
    public void The_work_folder_asked_by_many_at_once_is_next_to_the_source()
    {
        for (int i = 0; i < 50; i++)
        {
            var film = F($"{i}/film.mkv");
            var found = new string?[8];
            Parallel.For(0, found.Length, n => found[n] = KnA.Core.Queue.WorkFolders.NextToSource(film));
            Assert.All(found, f => Assert.Equal(Path.Combine(Path.GetDirectoryName(film)!, ".kna-work"), f));
        }
    }
}
