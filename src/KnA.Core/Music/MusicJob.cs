using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KnA.Core.Localization;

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
    /// <summary>What the source is, once read: what a conversion would lose is said before it starts (<see cref="MusicAdvice"/>).</summary>
    public MusicOrigin? Origin { get; set; }
    /// <summary>A track cut from an image by a CUE sheet (<see cref="Source"/> is the image); null for a whole file.</summary>
    public MusicCue? Cue { get; init; }
    /// <summary>A track of a SACD image (<see cref="Source"/> is the .iso), extracted by sacd_extract when it is converted.</summary>
    public MusicSacdTrack? Sacd { get; init; }
    /// <summary>A song of a Subsonic library: <see cref="Source"/> is where its original file is downloaded when the job runs.</summary>
    public MusicRemoteTrack? Remote { get; init; }

    [JsonIgnore] public bool IsFinished => Status is MusicTrackStatus.Done or MusicTrackStatus.Warning or MusicTrackStatus.Skipped;

    /// <summary><see cref="Message"/> as an account of a server reads it (see <see cref="QueueJob.ExplanationFor"/>).</summary>
    public string? MessageFor(bool admin) => admin ? Message : Queue.KnownCauses.TrackMessageForUser(this);

    internal void Reset()
    {
        Status = MusicTrackStatus.Waiting;
        Percent = 0;
        Message = null;
        if (Output is not null) PreviousOutput = Output;
        Output = null;
    }
}

/// <summary>Track <paramref name="Number"/> of a SACD's <paramref name="Area"/>; <paramref name="Problem"/>: why the image cannot be read.</summary>
public sealed record MusicSacdTrack(SacdArea Area, int Number, string? Problem = null);

/// <summary>Song <paramref name="SongId"/> of the job's Subsonic library; <paramref name="Size"/>: of the original file (0 = unknown).</summary>
public sealed record MusicRemoteTrack(string SongId, long Size, string? Path = null);

/// <summary>Where the results of a Subsonic job go.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubsonicDelivery>))]
public enum SubsonicDelivery
{
    /// <summary>Into the output folder (on the web: downloaded from the queue).</summary>
    Download,
    /// <summary>Into the library's folder, next to each original (the server then rescans).</summary>
    WriteBack,
    /// <summary>Both.</summary>
    Both,
}

/// <summary>
/// Where a music job's songs come from: a Subsonic library (<paramref name="AccountId"/>, shown as <paramref name="Library"/>).
/// <paramref name="Playlist"/>: the playlist converted (its order kept, an .m3u8 written with the result).
/// </summary>
public sealed record MusicSubsonicSource(string AccountId, string Library, string? Playlist = null, string? CoverArt = null)
{
    public SubsonicDelivery Delivery { get; init; } = SubsonicDelivery.Download;
    /// <summary>The library's music folder as KnA sees it (from the account when the job was made), for writing back.</summary>
    public string? WriteFolder { get; init; }
    /// <summary>
    /// Asked by a desktop app in client mode: the folder of the server's uploads its result waits in until that app
    /// takes it home (whatever the output folder of the settings, which may change while the job waits).
    /// </summary>
    public string? ClientFolder { get; init; }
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
    /// <summary>Songs of a Subsonic library (downloaded into <see cref="Root"/>, a folder of KnA's own, when the job runs).</summary>
    public MusicSubsonicSource? Subsonic { get; set; }

    [JsonIgnore] public int Finished => Tracks.Count(t => t.IsFinished);
    [JsonIgnore] public int Failed => Tracks.Count(t => t.Status == MusicTrackStatus.Error);
    /// <summary>The names of the CUE sheets the album's tracks are cut by ("Album.cue"; an image's own embedded sheet by the image's name).</summary>
    [JsonIgnore] public IReadOnlyList<string> CueSheets => Tracks.Where(t => t.Cue is not null).Select(t => Path.GetFileName(t.Cue!.Sheet)).Distinct().ToList();

    /// <summary>
    /// The tracks of each SACD follow the settings' area: after a change from stereo to multichannel (or back) the
    /// image's tracks are those of the other area. True when a track list changed.
    /// </summary>
    public bool FollowSacdArea()
    {
        bool changed = false;
        foreach (var image in Tracks.Where(t => t.Sacd is { Problem: null }).Select(t => t.Source).Distinct().ToList())
        {
            var current = Tracks.Where(t => t.Source == image && t.Sacd is not null).ToList();
            SacdImage disc;
            try { disc = SacdImage.Read(image); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { continue; }
            if (disc.Pick(Settings.SacdArea) is not { } area || current[0].Sacd!.Area == area.Kind) continue;
            int at = Tracks.IndexOf(current[0]);
            Tracks.RemoveAll(current.Contains);
            Tracks.InsertRange(at, MusicLibrary.SacdTracks(Root, image, disc, area));
            changed = true;
        }
        return changed;
    }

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
        // a SACD image is an album of its own (its root is the image, so the outputs go to "Album [FLAC]" beside it)
        void AddSacd(string iso)
        {
            if (!byRoot.ContainsKey(iso)) byRoot[iso] = new SortedSet<string>(NaturalComparer.Instance) { iso };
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
                    {
                        if ((MusicFormats.IsAudioFile(f) || CueSheet.IsCueFile(f)) && !IsWorkFile(p, f)) Add(Path.GetFullPath(f));
                        else if (SacdImage.IsSacd(f) && !IsWorkFile(p, f)) AddSacd(Path.GetFullPath(f));
                    }
                }
                else if (File.Exists(p) && SacdImage.IsSacd(p)) AddSacd(Path.GetFullPath(p));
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

    /// <summary>
    /// Only the tracks picked of the files a CUE sheet cuts (<paramref name="picked"/>: the .cue file, or the image
    /// with the sheet inside → the sheet's track numbers). Numbers the sheet does not have leave its album whole.
    /// </summary>
    public static void KeepPicked(MusicJob job, IReadOnlyDictionary<string, List<int>>? picked)
    {
        foreach (var (path, numbers) in picked ?? new Dictionary<string, List<int>>())
        {
            var cut = job.Tracks.Where(t => t.Cue is not null && (t.Cue.Sheet == path || t.Source == path)).ToList();
            if (numbers.Count > 0 && numbers.All(n => cut.Any(t => t.Cue!.Number == n))) job.Tracks.RemoveAll(t => cut.Contains(t) && !numbers.Contains(t.Cue!.Number));
        }
    }

    /// <summary>How many tracks the album gives (an image with a CUE sheet counts its tracks).</summary>
    public static int TrackCount(string root, IReadOnlyList<string> files) => Create(root, files, new MusicSettings()).Tracks.Count;

    /// <summary>
    /// KnA's own working files and outputs of earlier runs ("Album [FLAC]" next to "Album") are not sources. A release may well be named
    /// "Artist - Album (1977) [FLAC]" by itself: without the folder it would come from beside it, or chosen as such, it is one.
    /// </summary>
    private static bool IsWorkFile(string chosen, string f)
    {
        if (Queue.QueueService.IsOwnOutput(f)) return true;
        var top = Path.GetFullPath(chosen).TrimEnd(Path.DirectorySeparatorChar);
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(f)); dir is not null && dir.Length > top.Length; dir = Path.GetDirectoryName(dir))
            if (Path.GetFileName(dir) is var name && IsOutputFolderName(name))
            {
                var source = Path.Combine(Path.GetDirectoryName(dir)!, name[..name.LastIndexOf(" [", StringComparison.Ordinal)]);
                if (Directory.Exists(source) || File.Exists(source + ".iso")) return true;
            }
        return false;
    }

    /// <summary>"Album [FLAC 8]": an output folder written by KnA next to its source.</summary>
    public static bool IsOutputFolderName(string name) =>
        name.EndsWith(']') && MusicFormats.All.Any(f => name.Contains(" [" + f.Name, StringComparison.Ordinal));

    /// <summary>
    /// The album's job: its audio files, except those a CUE sheet cuts into tracks (a .cue file among
    /// <paramref name="files"/>, or a sheet stored inside the file), which are replaced by the sheet's tracks.
    /// </summary>
    public static MusicJob Create(string root, IReadOnlyList<string> files, MusicSettings settings)
    {
        if (files.Count == 1 && files[0] == root && root.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            return new MusicJob { Root = root, Settings = settings, Tracks = SacdTracks(root, settings.SacdArea) };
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

public static partial class MusicLibrary
{
    /// <summary>A source the music converter takes: an audio file, a CUE sheet or a SACD image.</summary>
    public static bool IsSource(string path) => MusicFormats.IsAudioFile(path) || CueSheet.IsCueFile(path) || SacdImage.IsSacd(path);

    /// <summary>The tracks of a SACD image's area (the other area when it has only that); one track saying why when it cannot be read.</summary>
    public static List<MusicTrack> SacdTracks(string iso, SacdArea wanted)
    {
        try
        {
            var disc = SacdImage.Read(iso);
            return SacdTracks(iso, iso, disc, disc.Pick(wanted)!);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return [new MusicTrack { Source = iso, Relative = Path.GetFileNameWithoutExtension(iso) + ".dsf", Sacd = new MusicSacdTrack(wanted, 0, ex.Message) }];
        }
    }

    /// <summary>"03 - Title.dsf" for each track of the area (below the image's name when the album root is a folder).</summary>
    public static List<MusicTrack> SacdTracks(string root, string iso, SacdImage disc, SacdAreaInfo area)
    {
        var folder = root == iso ? "" : Path.GetFileNameWithoutExtension(iso);
        return area.Tracks.Select(t =>
        {
            var name = MusicPlanner.SafeComponent($"{t.Number:00} - {t.Title ?? L.T("Track {0}", t.Number)}") + ".dsf";
            return new MusicTrack
            {
                Source = iso, Relative = folder.Length == 0 ? name : Path.Combine(folder, name), Sacd = new MusicSacdTrack(area.Kind, t.Number),
                DurationSeconds = t.Duration.TotalSeconds,
            };
        }).ToList();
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
