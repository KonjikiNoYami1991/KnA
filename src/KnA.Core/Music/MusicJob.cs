using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KnA.Core.Music;

[JsonConverter(typeof(JsonStringEnumConverter<MusicTrackStatus>))]
public enum MusicTrackStatus { Waiting, Running, Done, Warning, Skipped, Error }

/// <summary>One track of a music job and how it is going (kept across restarts, so a stopped album resumes).</summary>
public sealed class MusicTrack
{
    /// <summary>The source file (for a CUE track, the image; the runner may correct it when the sheet's file was guessed wrong).</summary>
    public required string Source { get; set; }
    /// <summary>The source's path below the album folder ("CD1/01 Song.flac").</summary>
    public required string Relative { get; init; }
    public string? Output { get; set; }
    /// <summary>The output of the previous run ("Process again" may replace it; other existing files are never replaced unasked).</summary>
    public string? PreviousOutput { get; set; }
    public MusicTrackStatus Status { get; set; } = MusicTrackStatus.Waiting;
    public double Percent { get; set; }
    public string? Message { get; set; }
    public double DurationSeconds { get; set; }
    /// <summary>Probe summary of the source ("flac 96 kHz 24-bit 2ch").</summary>
    public string? Summary { get; set; }
    /// <summary>A track cut from an image by a CUE sheet (<see cref="Source"/> is the image); null for a whole file.</summary>
    public MusicCue? Cue { get; init; }

    [JsonIgnore] public bool IsFinished => Status is MusicTrackStatus.Done or MusicTrackStatus.Warning or MusicTrackStatus.Skipped;

    internal void Reset()
    {
        Status = MusicTrackStatus.Waiting;
        Percent = 0;
        Message = null;
        if (Output is not null) PreviousOutput = Output;
        Output = null;
    }
}

/// <summary>A music job: an album (or the files dropped together from one folder) converted track by track.</summary>
public sealed class MusicJob
{
    public MusicSettings Settings { get; set; } = new();
    /// <summary>The album folder: outputs keep their paths below it.</summary>
    public required string Root { get; init; }
    public List<MusicTrack> Tracks { get; init; } = [];
    /// <summary>The folder the album was written to (set when the job runs).</summary>
    public string? OutputRoot { get; set; }

    [JsonIgnore] public int Finished => Tracks.Count(t => t.IsFinished);
    [JsonIgnore] public int Failed => Tracks.Count(t => t.Status == MusicTrackStatus.Error);
    /// <summary>The names of the CUE sheets the album's tracks are cut by ("Album.cue"; an image's own embedded sheet by the image's name).</summary>
    [JsonIgnore] public IReadOnlyList<string> CueSheets => Tracks.Where(t => t.Cue is not null).Select(t => Path.GetFileName(t.Cue!.Sheet)).Distinct().ToList();

    /// <summary>"Process again": every track from the start (outputs of the previous run may be replaced).</summary>
    public void Reset()
    {
        foreach (var t in Tracks) t.Reset();
        OutputRoot = null;
    }
}

/// <summary>Finds albums among dropped files and folders: one job per album, multi-disc folders (CD1, Disc 2…) kept together.</summary>
public static partial class MusicLibrary
{
    [GeneratedRegex(@"^(cd|disc|disk|disco)\s*[-_.]?\s*\d{1,2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiscFolder();

    public static bool IsDiscFolder(string name) => DiscFolder().IsMatch(name.Trim());

    /// <summary>Album root → its tracks, in order (folders and names sorted naturally).</summary>
    public static IReadOnlyList<(string Root, IReadOnlyList<string> Files)> Albums(IEnumerable<string> paths)
    {
        var byRoot = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void Add(string file)
        {
            var dir = Path.GetDirectoryName(file)!;
            var root = IsDiscFolder(Path.GetFileName(dir)) && Path.GetDirectoryName(dir) is { } parent ? parent : dir;
            if (!byRoot.TryGetValue(root, out var set)) byRoot[root] = set = new SortedSet<string>(NaturalComparer.Instance);
            set.Add(file);
        }
        foreach (var raw in paths)
        {
            var p = raw.Trim().Trim('"');
            if (p.Length == 0) continue;
            try
            {
                if (Directory.Exists(p))
                {
                    foreach (var f in Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        if ((MusicFormats.IsAudioFile(f) || CueSheet.IsCueFile(f)) && !IsWorkFile(f)) Add(Path.GetFullPath(f));
                }
                else if (File.Exists(p) && CueSheet.IsCueFile(p)) Add(Path.GetFullPath(p));   // a CUE dropped alone finds its audio
                else if (File.Exists(p) && MusicFormats.IsAudioFile(p))
                {
                    Add(Path.GetFullPath(p));
                    // an image dropped alone finds its CUE: a sheet of the same folder that names it, or has its name
                    foreach (var cue in SheetsFor(Path.GetFullPath(p))) Add(cue);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable: skipped */ }
        }
        // an album of CUE sheets only (dropped without their images) is kept: its audio is found by the sheets
        return byRoot.OrderBy(k => k.Key, NaturalComparer.Instance).Select(k => (k.Key, (IReadOnlyList<string>)[.. k.Value])).ToList();
    }

    /// <summary>The CUE sheets of the image's folder that are about it (by their FILE lines or their name).</summary>
    private static IEnumerable<string> SheetsFor(string image)
    {
        var dir = Path.GetDirectoryName(image)!;
        List<string> sheets;
        try { sheets = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Where(CueSheet.IsCueFile).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        var stem = Path.GetFileNameWithoutExtension(image);
        foreach (var c in sheets)
        {
            bool about;
            try
            {
                var sheet = CueSheet.Load(c);
                var cueStem = Path.GetFileNameWithoutExtension(c);
                about = sheet.Files.Any(f => Path.GetFileNameWithoutExtension(f.Replace('\\', '/').Split('/')[^1]).Equals(stem, StringComparison.OrdinalIgnoreCase))
                        || cueStem.Equals(stem, StringComparison.OrdinalIgnoreCase) || cueStem.Equals(Path.GetFileName(image), StringComparison.OrdinalIgnoreCase)
                        || (sheet.Files.Count == 1 && CueAlbum.AudioIn(dir).Count == 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { about = false; }
            if (about) yield return Path.GetFullPath(c);
        }
    }

    /// <summary>How many tracks the album gives (an image with a CUE sheet counts its tracks).</summary>
    public static int TrackCount(string root, IReadOnlyList<string> files) => Create(root, files, new MusicSettings()).Tracks.Count;

    /// <summary>KnA's own working files and outputs of earlier runs ("Album [FLAC]") are not sources.</summary>
    private static bool IsWorkFile(string f) =>
        Queue.QueueService.IsOwnOutput(f) || f.Split(Path.DirectorySeparatorChar, '/').Any(IsOutputFolderName);

    /// <summary>"Album [FLAC 8]": an output folder written by KnA next to its source.</summary>
    public static bool IsOutputFolderName(string name) =>
        name.EndsWith(']') && MusicFormats.All.Any(f => name.Contains(" [" + f.Name, StringComparison.Ordinal));

    /// <summary>
    /// The album's job: its audio files, except those a CUE sheet cuts into tracks (a .cue file among
    /// <paramref name="files"/>, or a sheet stored inside the file), which are replaced by the sheet's tracks.
    /// </summary>
    public static MusicJob Create(string root, IReadOnlyList<string> files, MusicSettings settings)
    {
        var audio = files.Where(f => !CueSheet.IsCueFile(f)).ToList();
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var cueTracks = CueAlbum.Tracks(root, files.Where(CueSheet.IsCueFile).ToList(), audio, claimed);
        var tracks = new List<MusicTrack>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in audio)
        {
            if (!claimed.Contains(f)) { tracks.Add(new MusicTrack { Source = f, Relative = Path.GetRelativePath(root, f) }); continue; }
            // the sheet's tracks where its (first) image is
            var sheet = cueTracks.FirstOrDefault(t => t.Source == f)?.Cue?.Sheet;
            if (sheet is null || !placed.Add(sheet)) continue;
            tracks.AddRange(cueTracks.Where(t => t.Cue!.Sheet == sheet));
        }
        // sheets whose images were not among the files (a CUE dropped alone), and sheets that match no file
        foreach (var t in cueTracks.Where(t => !placed.Contains(t.Cue!.Sheet))) tracks.Add(t);
        return new MusicJob { Root = root, Settings = settings, Tracks = tracks };
    }
}

/// <summary>"Track 2" before "Track 10".</summary>
public sealed partial class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [GeneratedRegex(@"\d+|\D+")]
    private static partial Regex Parts();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        var a = Parts().Matches(x);
        var b = Parts().Matches(y);
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var p = a[i].Value;
            var q = b[i].Value;
            int c = char.IsDigit(p[0]) && char.IsDigit(q[0])
                ? decimal.Parse(p.Length > 28 ? p[..28] : p).CompareTo(decimal.Parse(q.Length > 28 ? q[..28] : q))
                : string.Compare(p, q, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        int n = a.Count.CompareTo(b.Count);
        return n != 0 ? n : string.CompareOrdinal(x, y);
    }
}
