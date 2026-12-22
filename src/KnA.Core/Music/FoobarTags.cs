using System.Text.Json;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>
/// Tags read and written by the user's own foobar2000, through foo_kna (point 7, slice 7.F4a): always for the formats
/// TagLibSharp has no reader for (<see cref="Only"/>), for every format when the user asks (Settings → foobar2000).
/// KnA still works on a copy that replaces the file only when complete and read back, so a crash never leaves half a file.
/// </summary>
public sealed class FoobarTags(string? foobar2000Path, bool always)
{
    /// <summary>Music formats TagLibSharp does not read: foobar2000 does, with its own or the user's components.</summary>
    public static readonly string[] Only = [".tak", ".tta", ".ofr", ".ofs"];

    public static bool IsOnly(string path) => Only.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>KnA's names (<see cref="TagFields"/>) where foobar2000 uses another one; the rest are the same
    /// ("MEDIA TYPE": community.metabrainz.org/t/396806).</summary>
    private static readonly Dictionary<string, string> Names = new()
    {
        ["ALBUMARTIST"] = "ALBUM ARTIST", ["TRACKTOTAL"] = "TOTALTRACKS", ["DISCTOTAL"] = "TOTALDISCS", ["MEDIA"] = "MEDIA TYPE",
    };

    private static string NameOf(string key) => Names.GetValueOrDefault(key, key);

    private (Foobar2000Companion? Companion, string? Why)? _link;

    /// <summary>foobar2000 was asked for but cannot be used, so KnA wrote the tags itself (said to the user); else null.</summary>
    public string? Note { get; private set; }

    /// <summary>foo_kna when this file's tags go through foobar2000, null when KnA writes them itself.</summary>
    public async Task<Foobar2000Companion?> ForAsync(string path, CancellationToken ct)
    {
        var only = IsOnly(path);
        if (!only && !always) return null;
        _link ??= await MusicRunner.Foobar2000Link(foobar2000Path, ct);
        if (_link.Value.Companion is { } c) return c;
        if (only) throw new InvalidOperationException(NeedsFoobar2000(_link.Value.Why));
        Note = L.T("The tags were written by KnA itself, not by foobar2000: {0}", _link.Value.Why ?? "");
        return null;
    }

    /// <summary>foo_kna, needed to undo what foobar2000 wrote.</summary>
    public async Task<Foobar2000Companion> RequiredAsync(CancellationToken ct)
    {
        _link ??= await MusicRunner.Foobar2000Link(foobar2000Path, ct);
        return _link.Value.Companion ?? throw new InvalidOperationException(NeedsFoobar2000(_link.Value.Why));
    }

    private static string NeedsFoobar2000(string? why) => L.T("Its tags are read and written by foobar2000 with KnA's foo_kna component. {0}", why ?? "");

    public static async Task<LocalTrack> ReadAsync(Foobar2000Companion c, string path, CancellationToken ct)
    {
        var (seconds, tags) = await c.ReadTagsAsync(path, ct);
        string? One(string key) => tags.GetValueOrDefault(NameOf(key)) is { Length: > 0 } v && string.Join("; ", v).Trim() is { Length: > 0 } s ? s : null;
        int Number(string key) => int.TryParse(One(key)?.Split('/')[0], out var n) && n > 0 ? n : 0;
        return new LocalTrack(path, One("TITLE"), One("ARTIST"), One("ALBUM"), One("ALBUMARTIST"), Number("TRACKNUMBER"), Number("DISCNUMBER"), seconds);
    }

    /// <summary>
    /// <see cref="TagFields.Apply"/> through foobar2000: the same names, undo values and guarantees. The picture is
    /// embedded by KnA where TagLibSharp knows the format (foo_kna only handles text fields).
    /// </summary>
    public static async Task<Dictionary<string, string[]?>> ApplyAsync(Foobar2000Companion c, string path, IReadOnlyDictionary<string, string[]?> values, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, MusicRunner.TempPrefix + "tag-" + Path.GetFileName(path));
        var (length, old) = await c.ReadTagsAsync(path, ct);
        var text = values.Where(kv => kv.Key != TagFields.Picture).ToDictionary(kv => kv.Key, kv => (kv.Value ?? []).Where(v => v.Length > 0).ToArray());
        var before = text.Keys.ToDictionary(k => k, k => old.GetValueOrDefault(NameOf(k)));
        try
        {
            await Task.Run(() => File.Copy(path, temp, true), ct);
            var (now, written) = await c.WriteTagsAsync(temp, text.ToDictionary(kv => NameOf(kv.Key), kv => kv.Value), ct);
            if (Math.Abs(now - length) > 0.5) throw new IOException($"The tagged copy reads {now:0.0} s instead of {length:0.0} s: the file is left as it was.");
            // a format that cannot hold a field drops it: the title is what every one holds
            if (text.TryGetValue("TITLE", out var title) && title.Length > 0 && !(written.GetValueOrDefault("TITLE") ?? []).SequenceEqual(title))
                throw new IOException("foobar2000 did not keep the tags: the file is left as it was.");
            if (values.TryGetValue(TagFields.Picture, out var picture) && !IsOnly(path))
                before[TagFields.Picture] = (await Task.Run(() => TagFields.Apply(temp, new Dictionary<string, string[]?> { [TagFields.Picture] = picture }), ct))[TagFields.Picture];
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return before;
    }

    /// <summary>What can go wrong on one file: said for that file, the others go on.</summary>
    public static bool IsFileProblem(Exception ex) =>
        ex is TagLib.UnsupportedFormatException or TagLib.CorruptFileException or IOException or UnauthorizedAccessException
            or InvalidOperationException or InvalidDataException or TimeoutException or JsonException;
}
