using System.Globalization;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>
/// A track cut from an image by its CUE sheet: where it starts and ends in the image, and its tags from the sheet.
/// Positions are in <see cref="PositionsPerSecond"/> (75: CD frames of a text sheet; 0: samples, FLAC CUESHEET block).
/// </summary>
public sealed class MusicCue
{
    /// <summary>The .cue file, or the audio file itself for a sheet stored inside it.</summary>
    public required string Sheet { get; init; }
    public bool Embedded { get; init; }
    /// <summary>The FILE name as the sheet writes it.</summary>
    public string? FileName { get; init; }
    /// <summary>The track number (0: hidden track one audio, before track 1).</summary>
    public int Number { get; init; }
    public long Start { get; init; }
    /// <summary>Where the next track starts in the same file; null: to the end of the file.</summary>
    public long? End { get; init; }
    /// <summary>The last track start the sheet puts in this file: the file must be longer than that.</summary>
    public long LastStart { get; init; }
    public int PositionsPerSecond { get; init; } = 75;
    public Dictionary<string, string> Tags { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What KnA worked out by itself ("the CUE names Album.wav: using Album.flac").</summary>
    public string? Note { get; set; }
    /// <summary>Why the sheet cannot be used (no matching file, a file too short): the image is left untouched.</summary>
    public string? Problem { get; set; }

    /// <summary>A position of the sheet as a sample number at <paramref name="rate"/>.</summary>
    public long Samples(long position, int rate) =>
        PositionsPerSecond == 0 ? position : (long)Math.Round((double)position * rate / PositionsPerSecond, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Turns CUE sheets into tracks (point 7 of docs/TODO.md): finds the audio file a sheet really means (other
/// extension, other case, a stale absolute path, the sheet's own name, the only file there, the one long enough),
/// cuts it where the sheet says, and tags each track from the sheet.
/// </summary>
public static class CueAlbum
{
    /// <summary>A region at the start of the image, before track 1, longer than this is "hidden track one audio".</summary>
    private const double HtoaSeconds = 4;

    /// <summary>Audio extensions in the order a sheet's missing file is looked for when several share its name.</summary>
    private static readonly string[] Preferred = [".flac", ".wv", ".ape", ".tak", ".wav", ".aiff", ".aif", ".tta", ".ofr", ".m4a", ".alac", ".dsf", ".dff", ".mp3", ".ogg", ".opus", ".m4a"];

    /// <summary>
    /// The tracks of the sheets among <paramref name="cueFiles"/> and of the sheets stored inside <paramref name="audio"/>;
    /// <paramref name="claimed"/> gets every audio file a sheet uses (they are not converted again as whole files).
    /// A sheet that matches no file gives one track with its <see cref="MusicCue.Problem"/>.
    /// </summary>
    public static List<MusicTrack> Tracks(string root, IReadOnlyList<string> cueFiles, IReadOnlyList<string> audio, HashSet<string> claimed,
        Func<string, (int Rate, long Samples)?>? length = null)
    {
        length ??= EmbeddedCue.Length;
        var tracks = new List<MusicTrack>();
        var signatures = new List<string>();
        var loaded = new List<(string Path, CueSheet Sheet, int Exact)>();
        var failed = new List<(string Path, CueSheet Sheet, string? Problem)>();
        foreach (var c in cueFiles)
        {
            CueSheet sheet;
            try { sheet = CueSheet.Load(c); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!sheet.AudioTracks.Any()) continue;
            var dir = Path.GetDirectoryName(c)!;
            int exact = sheet.Files.Count(f => File.Exists(Combine(dir, f)));
            loaded.Add((c, sheet, sheet.Files.Count > 0 && exact == sheet.Files.Count ? 1 : 0));
        }
        // the sheet whose files are all there first: with two sheets of one rip, that is the one that matches
        foreach (var (path, sheet, _) in loaded.OrderByDescending(l => l.Exact).ThenBy(l => l.Path, NaturalComparer.Instance))
        {
            var sig = Signature(sheet);
            var dir = Path.GetDirectoryName(path)!;
            var folderAudio = AudioIn(dir);
            if (signatures.Contains(sig))
            {
                // the same disc described again (one sheet for the image, one for split files): its files are this rip too
                foreach (var f in sheet.Files)
                    if (File.Exists(Combine(dir, f))) claimed.Add(Path.GetFullPath(Combine(dir, f)));
                continue;
            }
            var made = FromSheet(root, path, sheet, false, folderAudio, claimed, length, out var problem);
            if (made is null) { failed.Add((path, sheet, problem)); continue; }
            signatures.Add(sig);
            tracks.AddRange(made);
        }
        foreach (var (path, sheet, problem) in failed)
        {
            // a second sheet of a rip already cut by another one (its split files are not here): nothing to say
            if (signatures.Contains(Signature(sheet))) continue;
            tracks.Add(new MusicTrack
            {
                Source = path, Relative = Path.GetRelativePath(root, path), Status = MusicTrackStatus.Error, Message = problem,
                Cue = new MusicCue { Sheet = path, Problem = problem },
            });
        }
        // sheets stored inside the images themselves (FLAC's CUESHEET, an APE tag), when no .cue file took the image
        foreach (var a in audio)
        {
            if (claimed.Contains(a) || EmbeddedCue.Read(a) is not { } sheet) continue;
            if (signatures.Contains(Signature(sheet))) { claimed.Add(a); continue; }
            sheet.Files.Clear();
            sheet.Files.Add(Path.GetFileName(a));
            foreach (var t in sheet.Tracks)
                foreach (var k in t.Indexes.Keys.ToList()) t.Indexes[k] = t.Indexes[k] with { File = 0 };
            var made = FromSheet(root, a, sheet, true, [a], claimed, length, out _);
            if (made is null) continue;
            signatures.Add(Signature(sheet));
            tracks.AddRange(made);
        }
        return tracks;
    }

    /// <summary>The audio files of a folder (KnA's own work files excluded).</summary>
    public static List<string> AudioIn(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir).Where(MusicFormats.IsAudioFile).Select(Path.GetFullPath)
                .Where(f => !Queue.QueueService.IsOwnOutput(f)).Order(NaturalComparer.Instance).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string Signature(CueSheet s) =>
        string.Join("\u0001", s.AudioTracks.Select(t => (t.Title ?? "").Trim().ToLowerInvariant())) + "\u0002" + s.AudioTracks.Count();

    /// <summary>The sheet's tracks, or null (and why) when its files cannot be matched.</summary>
    private static List<MusicTrack>? FromSheet(string root, string sheetPath, CueSheet sheet, bool embedded, IReadOnlyList<string> folderAudio,
        HashSet<string> claimed, Func<string, (int Rate, long Samples)?> length, out string? problem)
    {
        problem = null;
        var audioTracks = sheet.AudioTracks.Where(t => t.Start is not null).ToList();
        if (audioTracks.Count == 0) { problem = L.T("The CUE sheet has no tracks."); return null; }
        int pps = sheet.PositionsPerSecond;
        var dir = Path.GetDirectoryName(sheetPath)!;

        // ---- the file each FILE entry means
        var resolved = new string?[sheet.Files.Count];
        var notes = new List<string>();
        var taken = new HashSet<string>(claimed, StringComparer.Ordinal);
        for (int f = 0; f < sheet.Files.Count; f++)
        {
            if (embedded) { resolved[f] = sheetPath; continue; }
            long needed = audioTracks.SelectMany(t => t.Indexes.Values).Where(i => i.File == f).Select(i => i.Position).DefaultIfEmpty(0).Max();
            var (path, note, why) = Resolve(sheetPath, sheet.Files[f], needed, pps, folderAudio, taken, sheet.Files.Count == 1, length);
            if (path is null)
            {
                problem = why;
                // the file the sheet names is here but does not fit it: left untouched, not converted whole either
                if (Misfit(sheetPath, sheet.Files[f], folderAudio, taken) is { } misfit) claimed.Add(misfit);
                return null;
            }
            resolved[f] = path;
            taken.Add(path);
            if (note is not null) notes.Add(note);
        }

        // ---- cuts: a track runs from its INDEX 01 to the next track's INDEX 01 in the same file ("gaps appended",
        // as EAC's and CUETools' splitters do), or to the end of its file; a region before the first track of a file
        // goes to that track, so every sample of every file is in exactly one output.
        var relDir = Path.GetRelativePath(root, dir);
        if (relDir == ".") relDir = "";
        int total = sheet.AudioTracks.Count();
        var result = new List<MusicTrack>();
        bool firstFile = true;
        foreach (var group in audioTracks.GroupBy(t => t.Start!.File).OrderBy(g => g.Key))
        {
            var path = resolved[group.Key];
            if (path is null) continue;
            var inFile = group.OrderBy(t => t.Start!.Position).ToList();
            long last = inFile[^1].Start!.Position;
            var ext = Path.GetExtension(path);
            for (int k = 0; k < inFile.Count; k++)
            {
                var t = inFile[k];
                long start = t.Start!.Position;
                if (k == 0 && start > 0)
                {
                    int rate = length(path)?.Rate ?? 44100;
                    double seconds = pps == 0 ? (double)start / rate : (double)start / pps;
                    if (firstFile && seconds >= HtoaSeconds)
                        result.Add(Make(root, relDir, path, sheetPath, embedded, sheet, null, 0, total, 0, start, last, pps, sheet.Files[group.Key], ext));
                    else start = 0;
                }
                long? end = k + 1 < inFile.Count ? inFile[k + 1].Start!.Position : null;
                result.Add(Make(root, relDir, path, sheetPath, embedded, sheet, t, t.Number, total, start, end, last, pps, sheet.Files[group.Key], ext));
            }
            firstFile = false;
        }
        if (result.Count == 0) { problem = L.T("The CUE sheet has no tracks."); return null; }
        foreach (var p in resolved) if (p is not null) claimed.Add(p);
        var noteText = notes.Count > 0 ? string.Join(" ", notes) : null;
        foreach (var r in result) r.Cue!.Note = noteText;
        return result;
    }

    private static MusicTrack Make(string root, string relDir, string path, string sheetPath, bool embedded, CueSheet sheet, CueTrack? t, int number,
        int total, long start, long? end, long last, int pps, string fileName, string ext)
    {
        var title = t?.Title is { Length: > 0 } tt ? tt : number == 0 ? L.T("Hidden track") : L.T("Track {0}", number);
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Set(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) tags[key] = value.Trim(); }
        Set("title", title);
        Set("album", sheet.Title);
        Set("album_artist", sheet.Performer);
        Set("artist", t?.Performer ?? sheet.Performer);
        Set("composer", t?.Songwriter ?? sheet.Songwriter);
        if (number > 0) Set("track", number.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture));
        Set("date", Rem(sheet, "DATE"));
        Set("genre", Rem(sheet, "GENRE"));
        Set("comment", Rem(sheet, "COMMENT"));
        if (Rem(sheet, "DISCNUMBER") is { } disc)
            Set("disc", Rem(sheet, "TOTALDISCS") is { } discs && !disc.Contains('/') ? disc + "/" + discs : disc);
        Set("barcode", sheet.Catalog);
        Set("isrc", t?.Isrc);
        Set("replaygain_album_gain", Rem(sheet, "REPLAYGAIN_ALBUM_GAIN"));
        Set("replaygain_album_peak", Rem(sheet, "REPLAYGAIN_ALBUM_PEAK"));
        if (t is not null)
        {
            Set("replaygain_track_gain", t.Rem.GetValueOrDefault("REPLAYGAIN_TRACK_GAIN"));
            Set("replaygain_track_peak", t.Rem.GetValueOrDefault("REPLAYGAIN_TRACK_PEAK"));
        }
        var name = number.ToString("00", CultureInfo.InvariantCulture) + " - " + MusicPlanner.SafeComponent(title) + ext;
        return new MusicTrack
        {
            Source = path, Relative = relDir.Length == 0 ? name : Path.Combine(relDir, name),
            Cue = new MusicCue
            {
                Sheet = sheetPath, Embedded = embedded, FileName = fileName, Number = number, Start = start, End = end, LastStart = last,
                PositionsPerSecond = pps, Tags = tags,
            },
        };
    }

    private static string? Rem(CueSheet s, string key) => s.Rem.TryGetValue(key, out var v) ? v : null;

    /// <summary>A FILE name below the sheet's folder (Windows separators too).</summary>
    private static string Combine(string dir, string name)
    {
        var n = name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (n.Length >= 2 && n[1] == ':') return n;   // "C:\…": a path of the ripping PC, never under this folder
        try { return Path.Combine(dir, n); } catch (ArgumentException) { return Path.Combine(dir, Path.GetFileName(n)); }
    }

    /// <summary>
    /// The audio file a FILE entry means: as written; the same name in another case; its file name alone (a stale
    /// path of the ripping PC); the same name with another extension (the sheet says .wav, the rip was compressed to
    /// .flac); the sheet's own name with an audio extension; for a one-file sheet, the only free audio file of the
    /// folder; otherwise the only free one long enough for the sheet's last track. A file known to be too short for
    /// the sheet is never taken.
    /// </summary>
    /// <summary>The file a FILE entry names (as written, or by its name in any case / with another extension), whether or not it fits.</summary>
    private static string? Misfit(string sheetPath, string name, IReadOnlyList<string> folderAudio, ISet<string> taken)
    {
        var direct = Combine(Path.GetDirectoryName(sheetPath)!, name);
        if (File.Exists(direct) && MusicFormats.IsAudioFile(direct)) return Path.GetFullPath(direct);
        var stem = Path.GetFileNameWithoutExtension(Path.GetFileName(name.Replace('\\', '/').TrimEnd('/')));
        return folderAudio.FirstOrDefault(f => !taken.Contains(f) && Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"The CUE sheet does not match X: the file lasts 3:12, the sheet's last track starts at 59:00."</summary>
    public static string NoMatch(string file, TimeSpan fileLength, TimeSpan lastStart) =>
        L.T("The CUE sheet does not match {0}: the file lasts {1}, the sheet's last track starts at {2}. Nothing was cut.", file, Clock(fileLength), Clock(lastStart));

    private static string Clock(TimeSpan t) => t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    public static (string? Path, string? Note, string? Problem) Resolve(string sheetPath, string name, long neededPosition, int pps,
        IReadOnlyList<string> folderAudio, ISet<string> taken, bool singleFile, Func<string, (int Rate, long Samples)?> length)
    {
        var dir = Path.GetDirectoryName(sheetPath)!;
        bool Fits(string f)
        {
            if (length(f) is not { } l || l.Rate <= 0) return true;   // unknown here: the runner checks it with ffprobe
            return pps == 0 ? l.Samples > neededPosition : (double)l.Samples / l.Rate > (double)neededPosition / pps;
        }
        var free = folderAudio.Where(f => !taken.Contains(f)).ToList();
        string written = Path.GetFileName(name.Replace('\\', '/').TrimEnd('/'));
        var writtenStem = Path.GetFileNameWithoutExtension(written);
        string Found(string f) => Path.GetFullPath(f);
        string? Note(string f) => string.Equals(Path.GetFileName(f), written, StringComparison.Ordinal) ? null
            : L.T("The CUE sheet names {0}: using {1}.", written, Path.GetFileName(f));
        string? Pick(IEnumerable<string> candidates) => candidates.Where(Fits)
            .OrderBy(f => Array.IndexOf(Preferred, Path.GetExtension(f).ToLowerInvariant()) is var i and >= 0 ? i : 99).FirstOrDefault();

        // as written
        var direct = Combine(dir, name);
        if (File.Exists(direct) && MusicFormats.IsAudioFile(direct) && !taken.Contains(Found(direct)) && Fits(direct)) return (Found(direct), null, null);
        // the file name alone, any case
        if (Pick(free.Where(f => Path.GetFileName(f).Equals(written, StringComparison.OrdinalIgnoreCase))) is { } same) return (same, Note(same), null);
        // the same name, another extension
        if (writtenStem.Length > 0 && Pick(free.Where(f => Path.GetFileNameWithoutExtension(f).Equals(writtenStem, StringComparison.OrdinalIgnoreCase))) is { } other)
            return (other, Note(other), null);
        // the sheet's own name ("Album.cue" → "Album.flac"; "Album.flac.cue" → "Album.flac")
        var cueStem = Path.GetFileNameWithoutExtension(sheetPath);
        var cueStems = new[] { cueStem, Path.GetFileNameWithoutExtension(cueStem) };
        if (Pick(free.Where(f => cueStems.Any(s => Path.GetFileNameWithoutExtension(f).Equals(s, StringComparison.OrdinalIgnoreCase))
                                 || Path.GetFileName(f).Equals(cueStem, StringComparison.OrdinalIgnoreCase))) is { } byCue)
            return (byCue, Note(byCue), null);
        if (singleFile)
        {
            var fitting = free.Where(Fits).ToList();
            if (free.Count == 1 && fitting.Count == 1) return (free[0], Note(free[0]), null);
            // several: the only one whose length is known and long enough, when the others are known to be too short
            var known = free.Where(f => length(f) is not null).ToList();
            if (known.Count == free.Count && fitting.Count == 1) return (fitting[0], Note(fitting[0]), null);
            if (fitting.Count > 1)
                return (null, null, L.T("The CUE sheet names {0}, which is not here, and several audio files could be it: nothing is split.", written));
        }
        // the named file is here, but shorter than the sheet
        var named = Misfit(sheetPath, name, folderAudio, taken);
        if (named is not null && length(named) is { Rate: > 0 } nl)
            return (null, null, NoMatch(Path.GetFileName(named), TimeSpan.FromSeconds((double)nl.Samples / nl.Rate),
                TimeSpan.FromSeconds(pps == 0 ? (double)neededPosition / nl.Rate : (double)neededPosition / pps)));
        return (null, null, L.T("The CUE sheet names {0}, which is not here, and no audio file of this folder matches it.", written));
    }
}
