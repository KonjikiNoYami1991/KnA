using System.Globalization;
using System.Text;
using System.Text.Json;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>A file of the album as it is now: its tags and its length.</summary>
public sealed record LocalTrack(string Path, string? Title, string? Artist, string? Album, string? AlbumArtist, int Track, int Disc, double Seconds);

/// <summary>A release and how well the album's files fit it.</summary>
public sealed record TagCandidate(MbRelease Release, double Score, IReadOnlyList<TagPair> Pairs, IReadOnlyList<string> Notes)
{
    /// <summary>Sure enough to write with no question: same track count, every length close, a high score.</summary>
    public bool Certain { get; init; }
}

/// <summary>What the user changed in the review before writing (null: as MusicBrainz has it).</summary>
public sealed record TagEdits(string? Album = null, string? AlbumArtist = null, string? Date = null, Dictionary<string, string>? Titles = null)
{
    /// <summary>Add the release's front cover where there is none (cover.jpg and the files' embedded picture).</summary>
    public bool Cover { get; init; } = true;
}

/// <summary>How to fingerprint (fpcalc, else FFmpeg's chromaprint muxer) and whom to ask (AcoustID).</summary>
public sealed record FingerprintSource(AcoustIdClient AcoustId, string? Fpcalc, string? Ffmpeg);

/// <summary>A file and the release's track it becomes (null: no track for it).</summary>
public sealed record TagPair(LocalTrack Local, MbTrack? Track, double? LengthDifference);

/// <summary>
/// Tags looked up on MusicBrainz and written by KnA itself (point 7, Autotagger). An album's files are read (TagLibSharp),
/// releases searched by album title and artist, each candidate scored on track count, lengths, titles, album title
/// and artist; the chosen one is written in every tag format the files have, with the MusicBrainz ids as Picard names
/// them, on a copy that replaces the file only when complete. What the files had before is kept, so it can be undone.
/// </summary>
public static class AutoTagger
{
    /// <summary>Score from which a match is "certain" (with the same track count and every length within 5 s).</summary>
    public const double CertainScore = 0.9;

    // ------------------------------------------------------------------ reading the album

    public static readonly string[] Extensions = [".flac", ".mp3", ".m4a", ".mp4", ".aac", ".alac", ".ogg", ".oga", ".opus", ".wv", ".ape", ".wav", ".aif", ".aiff", ".dsf", ".mpc", ".wma", .. FoobarTags.Only];

    public static bool IsTaggable(string path) => Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    /// <summary>The taggable files of a folder and its subfolders (disc folders), at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<string> FilesOf(string folder, int max = 500) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 })
            .Where(f => IsTaggable(f) && !Path.GetFileName(f).StartsWith(MusicRunner.TempPrefix, StringComparison.Ordinal)).Take(max).ToList();

    /// <summary>The album's files with their tags, in disc / track order (or the files' order when the numbers do not say).</summary>
    public static async Task<IReadOnlyList<LocalTrack>> ReadAsync(IEnumerable<string> files, List<string>? problems = null, FoobarTags? foobar = null, CancellationToken ct = default)
    {
        var tracks = new List<LocalTrack>();
        foreach (var f in files.Where(IsTaggable))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // reading needs foobar2000 only where TagLibSharp has no reader
                if (FoobarTags.IsOnly(f) && foobar is not null && await foobar.ForAsync(f, ct) is { } c) tracks.Add(await FoobarTags.ReadAsync(c, f, ct));
                else tracks.Add(await Task.Run(() => ReadOne(f), ct));
            }
            catch (Exception ex) when (FoobarTags.IsFileProblem(ex))
            {
                problems?.Add(L.T("{0}: {1}", System.IO.Path.GetFileName(f), ex.Message));
            }
        }
        return Order(tracks);
    }

    private static LocalTrack ReadOne(string path)
    {
        using var file = TagLib.File.Create(path);
        var t = file.Tag;
        return new LocalTrack(path, Clean(t.Title), Clean(t.JoinedPerformers), Clean(t.Album), Clean(t.JoinedAlbumArtists),
            (int)t.Track, (int)t.Disc, file.Properties?.Duration.TotalSeconds ?? 0);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>By disc and track when every file has distinct numbers, otherwise by path (natural order).</summary>
    public static IReadOnlyList<LocalTrack> Order(IReadOnlyList<LocalTrack> tracks)
    {
        var numbered = tracks.All(t => t.Track > 0) && tracks.Select(t => (Math.Max(1, t.Disc), t.Track)).Distinct().Count() == tracks.Count;
        return numbered
            ? tracks.OrderBy(t => Math.Max(1, t.Disc)).ThenBy(t => t.Track).ToList()
            : tracks.OrderBy(t => t.Path, NaturalComparer.Instance).ToList();
    }

    /// <summary>What to search with: the album title and artist most files agree on.</summary>
    public static (string? Album, string? Artist) Query(IReadOnlyList<LocalTrack> tracks)
    {
        static string? Most(IEnumerable<string?> values) =>
            values.OfType<string>().GroupBy(v => v, StringComparer.CurrentCultureIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        var album = Most(tracks.Select(t => t.Album));
        if (album is null && tracks.Count > 0)   // no tags: the folder's name ("Artist - Album (1959)")
        {
            var folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(tracks[0].Path)) ?? "";
            if (System.Text.RegularExpressions.Regex.IsMatch(folder, @"^(cd|disc|disk)\s*\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(tracks[0].Path))) ?? "";
            folder = System.Text.RegularExpressions.Regex.Replace(folder, @"[\(\[]\d{4}[\)\]]|\[[^\]]*\]", "").Trim();
            var dash = folder.IndexOf(" - ", StringComparison.Ordinal);
            return dash > 0 ? (folder[(dash + 3)..].Trim(), folder[..dash].Trim()) : (folder.Length > 0 ? folder : null, null);
        }
        return (album, Most(tracks.Select(t => t.AlbumArtist)) ?? Most(tracks.Select(t => t.Artist)));
    }

    // ------------------------------------------------------------------ looking up and scoring

    /// <summary>
    /// The candidates for an album, best first: up to <paramref name="read"/> releases of the search read in full
    /// (one request each, a second apart) and scored.
    /// </summary>
    public static async Task<IReadOnlyList<TagCandidate>> LookupAsync(MusicBrainzClient mb, IReadOnlyList<LocalTrack> tracks, int read = 5,
        CancellationToken ct = default, FingerprintSource? fingerprints = null, List<string>? problems = null)
    {
        var (album, artist) = Query(tracks);
        var scored = new List<TagCandidate>();
        if (album is not null)
        {
            var found = await mb.SearchAsync(album, artist, 15, ct);
            // the right number of tracks first, then the search's own score
            var pick = found.OrderByDescending(r => r.TrackCount == tracks.Count).ThenByDescending(r => r.SearchScore).Take(read).ToList();
            foreach (var r in pick) scored.Add(Score(tracks, await mb.ReleaseAsync(r.Id, ct) with { SearchScore = r.SearchScore }));
        }
        // no tags to search with, or nothing sure: what the music sounds like (AcoustID), when it is set up
        if (fingerprints is not null && !scored.Any(c => c.Certain))
        {
            IReadOnlyList<string> ids = [];
            try { ids = await ReleasesByFingerprintAsync(mb, tracks, fingerprints, ct); }
            catch (AcoustIdException ex) when (album is not null || problems is not null) { problems?.Add(ex.Message); }
            foreach (var id in ids.Where(id => scored.All(c => c.Release.Id != id)).Take(read))
            {
                var c = Score(tracks, await mb.ReleaseAsync(id, ct));
                scored.Add(c with { Notes = [.. c.Notes, L.T("found by its sound")] });
            }
        }
        else if (album is null) throw new MusicBrainzException(L.T("The files have no album title to search with: an acoustic fingerprint is needed."));
        return scored.OrderByDescending(c => c.Score).ToList();
    }

    /// <summary>
    /// Releases the album's sound points to: a few tracks fingerprinted, their recordings asked to AcoustID, the
    /// releases those recordings are on counted (the release most tracks share first).
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReleasesByFingerprintAsync(MusicBrainzClient mb, IReadOnlyList<LocalTrack> tracks, FingerprintSource f, CancellationToken ct)
    {
        var sample = tracks.Count <= 3 ? tracks : [tracks[0], tracks[tracks.Count / 2], tracks[^1]];
        var votes = new Dictionary<string, int>();
        foreach (var t in sample)
        {
            if (await Fingerprint.ComputeAsync(t.Path, f.Fpcalc, f.Ffmpeg, t.Seconds, ct) is not { } fp) continue;
            var best = (await f.AcoustId.LookupAsync(fp.Fingerprint, fp.Duration, ct)).Where(m => m.Score >= 0.8).Take(2);
            foreach (var m in best)
                foreach (var r in await mb.ReleasesOfRecordingAsync(m.RecordingId, ct))
                    votes[r.Id] = votes.GetValueOrDefault(r.Id) + (r.TrackCount == tracks.Count ? 2 : 1);
        }
        return votes.OrderByDescending(v => v.Value).Select(v => v.Key).ToList();
    }

    /// <summary>How well the files fit the release (0–1), the file → track pairs and what did not fit.</summary>
    public static TagCandidate Score(IReadOnlyList<LocalTrack> local, MbRelease release)
    {
        var tracks = release.Tracks.ToList();
        var notes = new List<string>();
        var pairs = Pair(local, tracks);
        bool sameCount = local.Count == tracks.Count;
        if (!sameCount) notes.Add(L.T("{0} files, {1} tracks on the release", local.Count, tracks.Count));

        var lengths = pairs.Where(p => p.LengthDifference is not null).Select(p => p.LengthDifference!.Value).ToList();
        double lengthScore = lengths.Count == 0 ? 0.5 : lengths.Average(d => d <= 2 ? 1 : d <= 5 ? 0.8 : d <= 10 ? 0.4 : 0);
        int far = lengths.Count(d => d > 5);
        if (far > 0) notes.Add(L.T("{0} track(s) differ in length by more than 5 s", far));
        if (lengths.Count < pairs.Count(p => p.Track is not null)) notes.Add(L.T("Some lengths unknown"));

        var titled = pairs.Where(p => p.Track is not null && p.Local.Title is not null).ToList();
        double titleScore = titled.Count == 0 ? 0.5 : titled.Average(p => Similarity(p.Local.Title!, p.Track!.Title));
        var (album, artist) = Query(local);
        double albumScore = album is null ? 0.5 : Similarity(album, release.Title);
        double artistScore = artist is null ? 0.5
            : release.IsVariousArtists ? (Similarity(artist, release.Artist) > 0.8 ? 1 : titled.Count == 0 ? 0.5 : titled.Average(p => p.Local.Artist is { } a ? Similarity(a, p.Track!.Artist) : 0.5))
            : Similarity(artist, release.Artist);
        if (albumScore < 0.6) notes.Add(L.T("Another album title"));
        if (artistScore < 0.6) notes.Add(L.T("Another artist"));

        double score = 0.45 * lengthScore + 0.25 * titleScore + 0.15 * albumScore + 0.15 * artistScore;
        if (!sameCount) score *= 0.5;
        bool certain = sameCount && lengths.Count == pairs.Count && far == 0 && score >= CertainScore;
        return new TagCandidate(release, Math.Round(score, 3), pairs, notes) { Certain = certain };
    }

    /// <summary>
    /// Files to tracks: by disc and track numbers when the files have them and the release has those places, otherwise
    /// in order (both lists sorted); with different counts the rest of either side stays unpaired.
    /// </summary>
    private static List<TagPair> Pair(IReadOnlyList<LocalTrack> local, List<MbTrack> tracks)
    {
        var byPlace = tracks.GroupBy(t => (t.Disc, t.Position)).ToDictionary(g => g.Key, g => g.First());
        bool numbered = local.All(l => l.Track > 0) && local.Select(l => (Math.Max(1, l.Disc), l.Track)).Distinct().Count() == local.Count
            && local.All(l => byPlace.ContainsKey((Math.Max(1, l.Disc), l.Track)));
        var pairs = new List<TagPair>();
        for (int i = 0; i < local.Count; i++)
        {
            var l = local[i];
            var t = numbered ? byPlace[(Math.Max(1, l.Disc), l.Track)] : i < tracks.Count ? tracks[i] : null;
            double? diff = t is not null && t.Seconds > 0 && l.Seconds > 0 ? Math.Abs(t.Seconds - l.Seconds) : null;
            pairs.Add(new TagPair(l, t, diff));
        }
        return pairs;
    }

    /// <summary>0–1: how alike two names are, ignoring case, accents, punctuation and "the".</summary>
    public static double Similarity(string a, string b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 && y.Length == 0) return 1;
        if (x == y) return 1;
        if (x.Length > 3 && y.Length > 3 && (x.Contains(y) || y.Contains(x))) return 0.85;   // "Album (Remastered)"
        return 1 - (double)Levenshtein(x, y) / Math.Max(x.Length, y.Length);
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        var t = sb.ToString().Trim().Replace(" and ", " ").Replace("&", "");
        return t.StartsWith("the ", StringComparison.Ordinal) ? t[4..] : t;
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // ------------------------------------------------------------------ what is written

    /// <summary>The tags each paired file gets from the release (canonical names, see <see cref="TagFields"/>).</summary>
    public static IReadOnlyList<(string Path, Dictionary<string, string[]> Tags)> Plan(TagCandidate c)
    {
        var r = c.Release;
        int discs = Math.Max(1, r.Media.Count);
        var plan = new List<(string, Dictionary<string, string[]>)>();
        foreach (var p in c.Pairs)
        {
            if (p.Track is not { } t) continue;
            int count = r.Media.FirstOrDefault(m => m.Position == t.Disc)?.Tracks.Count ?? r.TrackCount;
            var tags = new Dictionary<string, string[]>
            {
                ["TITLE"] = [t.Title],
                ["ARTIST"] = [t.Artist],
                ["ALBUM"] = [r.Title],
                ["ALBUMARTIST"] = [r.Artist],
                ["TRACKNUMBER"] = [t.Position.ToString(CultureInfo.InvariantCulture)],
                ["TRACKTOTAL"] = [count.ToString(CultureInfo.InvariantCulture)],
                ["DISCNUMBER"] = [t.Disc.ToString(CultureInfo.InvariantCulture)],
                ["DISCTOTAL"] = [discs.ToString(CultureInfo.InvariantCulture)],
                ["MUSICBRAINZ_TRACKID"] = [t.RecordingId],
                ["MUSICBRAINZ_RELEASETRACKID"] = [t.Id],
                ["MUSICBRAINZ_ALBUMID"] = [r.Id],
                ["MUSICBRAINZ_ARTISTID"] = [.. t.ArtistIds],
                ["MUSICBRAINZ_ALBUMARTISTID"] = [.. r.ArtistIds],
            };
            void Add(string key, string? value) { if (value is { Length: > 0 }) tags[key] = [value]; }
            Add("DATE", r.Date);
            Add("MUSICBRAINZ_RELEASEGROUPID", r.ReleaseGroupId);
            Add("RELEASESTATUS", r.Status?.ToLowerInvariant());
            Add("RELEASETYPE", r.PrimaryType?.ToLowerInvariant());
            Add("RELEASECOUNTRY", r.Country);
            Add("BARCODE", r.Barcode);
            Add("LABEL", r.Label);
            Add("CATALOGNUMBER", r.CatalogNumber);
            Add("MEDIA", r.Media.FirstOrDefault(m => m.Position == t.Disc)?.Format);
            foreach (var k in tags.Where(kv => kv.Value.Length == 0 || kv.Value.All(v => v.Length == 0)).Select(kv => kv.Key).ToList()) tags.Remove(k);
            plan.Add((p.Local.Path, tags));
        }
        return plan;
    }

    /// <summary>The user's changes put into the plan.</summary>
    public static void Edit(IReadOnlyList<(string Path, Dictionary<string, string[]> Tags)> plan, TagEdits? edits)
    {
        if (edits is null) return;
        foreach (var (path, tags) in plan)
        {
            if (edits.Album is { Length: > 0 } album) tags["ALBUM"] = [album.Trim()];
            if (edits.AlbumArtist is { Length: > 0 } aa) tags["ALBUMARTIST"] = [aa.Trim()];
            if (edits.Date is { } date) { if (date.Trim().Length > 0) tags["DATE"] = [date.Trim()]; else tags.Remove("DATE"); }
            if (edits.Titles?.GetValueOrDefault(path) is { Length: > 0 } title) tags["TITLE"] = [title.Trim()];
        }
    }

    /// <summary>
    /// Writes the plan, keeping what each file had in <paramref name="undo"/> (null: nothing kept). Each file is tagged on
    /// a copy next to it, read back, then swapped in: a crash never leaves half a file. <paramref name="foobar"/>: files
    /// whose tags go through the user's foobar2000. Returns the problems (per file).
    /// </summary>
    public static async Task<List<string>> WriteAsync(IReadOnlyList<(string Path, Dictionary<string, string[]> Tags)> plan, TagUndoStore? undo, string label,
        CancellationToken ct = default, byte[]? cover = null, FoobarTags? foobar = null)
    {
        var problems = new List<string>();
        var before = new List<TagUndoFile>();
        var created = new List<string>();
        string? coverFile = null;
        if (cover is { Length: > 0 } && plan.Count > 0)
        {
            // the album's folder (above the disc folders): cover.jpg only where no cover image is there yet
            var folders = plan.Select(p => System.IO.Path.GetDirectoryName(p.Path)!).Distinct().ToList();
            var albumFolder = folders.Count == 1 ? folders[0] : CommonFolder(folders);
            if (!HasCoverImage(albumFolder))
            {
                coverFile = System.IO.Path.Combine(albumFolder, "cover." + ImageExtension(cover));
                try { await File.WriteAllBytesAsync(coverFile, cover, ct); created.Add(coverFile); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(L.T("{0}: {1}", "cover", ex.Message)); coverFile = null; }
            }
            if (coverFile is null)
            {
                coverFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kna-cover-" + Guid.NewGuid().ToString("N") + "." + ImageExtension(cover));
                await File.WriteAllBytesAsync(coverFile, cover, ct);
            }
            foreach (var (_, tags) in plan) tags[TagFields.Picture] = [coverFile];
        }
        foreach (var (path, tags) in plan)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (foobar is not null && await foobar.ForAsync(path, ct) is { } c)
                    before.Add(new TagUndoFile(path, await FoobarTags.ApplyAsync(c, path, tags, ct)) { Foobar2000 = true });
                else before.Add(new TagUndoFile(path, await Task.Run(() => TagFields.Apply(path, tags), ct)));
            }
            catch (Exception ex) when (FoobarTags.IsFileProblem(ex))
            {
                problems.Add(L.T("{0}: {1}", System.IO.Path.GetFileName(path), ex.Message));
            }
        }
        if (coverFile is not null && !created.Contains(coverFile)) File.Delete(coverFile);
        if (before.Count > 0 || created.Count > 0) undo?.Add(label, before, created);
        return problems;
    }

    /// <summary>A cover image already next to the album (cover / folder / front, any image type).</summary>
    public static bool HasCoverImage(string folder) =>
        Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any(f =>
            System.IO.Path.GetFileNameWithoutExtension(f).ToLowerInvariant() is "cover" or "folder" or "front"
            && System.IO.Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp");

    private static string ImageExtension(byte[] b) => b.Length > 4 && b[0] == 0x89 && b[1] == (byte)'P' ? "png" : "jpg";

    private static string CommonFolder(IReadOnlyList<string> folders)
    {
        var common = folders[0];
        while (folders.Any(f => !(f + System.IO.Path.DirectorySeparatorChar).StartsWith(common + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
               && System.IO.Path.GetDirectoryName(common) is { } up)
            common = up;
        return common;
    }
}

/// <summary>A file's tags before KnA wrote it (null value: the tag was not there).</summary>
public sealed record TagUndoFile(string Path, Dictionary<string, string[]?> Before)
{
    /// <summary>Written through foobar2000: undone there too (it stores some fields under other names).</summary>
    public bool Foobar2000 { get; init; }
}

/// <summary>A write that can be undone.</summary>
public sealed record TagUndoEntry(string Id, DateTimeOffset When, string Label, IReadOnlyList<TagUndoFile> Files)
{
    /// <summary>Files KnA made (cover.jpg), deleted by undo.</summary>
    public IReadOnlyList<string> Created { get; init; } = [];
}

/// <summary>The tags written by the Autotagger, kept so a wrong match can be put back (the newest 100 writes).</summary>
public sealed class TagUndoStore(string dataDirectory)
{
    private const int Keep = 100;
    private readonly object _lock = new();
    private string Folder => System.IO.Path.Combine(dataDirectory, "tag-undo");

    public TagUndoEntry Add(string label, IReadOnlyList<TagUndoFile> files, IReadOnlyList<string>? created = null)
    {
        var e = new TagUndoEntry(DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N")[..6], DateTimeOffset.Now, label, files)
        {
            Created = created ?? [],
        };
        lock (_lock)
        {
            Directory.CreateDirectory(Folder);
            var path = System.IO.Path.Combine(Folder, e.Id + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(e));
            File.Move(path + ".tmp", path, true);
            foreach (var old in Directory.GetFiles(Folder, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Keep)) File.Delete(old);
        }
        return e;
    }

    /// <summary>The writes that can be undone, newest first.</summary>
    public IReadOnlyList<TagUndoEntry> List()
    {
        lock (_lock)
        {
            if (!Directory.Exists(Folder)) return [];
            var list = new List<TagUndoEntry>();
            foreach (var f in Directory.GetFiles(Folder, "*.json").OrderByDescending(f => f, StringComparer.Ordinal))
                try { if (JsonSerializer.Deserialize<TagUndoEntry>(File.ReadAllText(f)) is { } e) list.Add(e); }
                catch (Exception ex) when (ex is JsonException or IOException) { }
            return list;
        }
    }

    /// <summary>Puts the tags back as they were; the entry goes when every file was restored. Returns the problems.</summary>
    public async Task<List<string>> UndoAsync(string id, FoobarTags? foobar = null, CancellationToken ct = default)
    {
        var problems = new List<string>();
        TagUndoEntry? e;
        lock (_lock) e = List().FirstOrDefault(x => x.Id == id);
        if (e is null) { problems.Add(L.T("Nothing to undo.")); return problems; }
        foreach (var f in e.Files)
        {
            try
            {
                if (f.Foobar2000) await FoobarTags.ApplyAsync(await (foobar ?? new FoobarTags(null, false)).RequiredAsync(ct), f.Path, f.Before, ct);
                else await Task.Run(() => TagFields.Apply(f.Path, f.Before), ct);
            }
            catch (Exception ex) when (FoobarTags.IsFileProblem(ex))
            {
                problems.Add(L.T("{0}: {1}", System.IO.Path.GetFileName(f.Path), ex.Message));
            }
        }
        foreach (var c in e.Created)
            try { if (File.Exists(c)) File.Delete(c); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(L.T("{0}: {1}", System.IO.Path.GetFileName(c), ex.Message)); }
        if (problems.Count == 0) lock (_lock) File.Delete(System.IO.Path.Combine(Folder, id + ".json"));
        return problems;
    }
}
