using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KnA.Core.Music;

[JsonConverter(typeof(JsonStringEnumConverter<MusicTrackStatus>))]
public enum MusicTrackStatus { Waiting, Running, Done, Warning, Skipped, Error }

/// <summary>One track of a music job and how it is going (kept across restarts, so a stopped album resumes).</summary>
public sealed class MusicTrack
{
    public required string Source { get; init; }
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
                        if (MusicFormats.IsAudioFile(f) && !IsWorkFile(f)) Add(Path.GetFullPath(f));
                }
                else if (File.Exists(p) && MusicFormats.IsAudioFile(p)) Add(Path.GetFullPath(p));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable: skipped */ }
        }
        return byRoot.OrderBy(k => k.Key, NaturalComparer.Instance).Select(k => (k.Key, (IReadOnlyList<string>)[.. k.Value])).ToList();
    }

    /// <summary>KnA's own working files and outputs of earlier runs ("Album [FLAC]") are not sources.</summary>
    private static bool IsWorkFile(string f) =>
        Queue.QueueService.IsOwnOutput(f) || f.Split(Path.DirectorySeparatorChar, '/').Any(IsOutputFolderName);

    /// <summary>"Album [FLAC 8]": an output folder written by KnA next to its source.</summary>
    public static bool IsOutputFolderName(string name) =>
        name.EndsWith(']') && MusicFormats.All.Any(f => name.Contains(" [" + f.Name, StringComparison.Ordinal));

    public static MusicJob Create(string root, IReadOnlyList<string> files, MusicSettings settings) => new()
    {
        Root = root, Settings = settings,
        Tracks = files.Select(f => new MusicTrack { Source = f, Relative = Path.GetRelativePath(root, f) }).ToList(),
    };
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
