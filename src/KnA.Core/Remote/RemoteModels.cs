using System.Text.Json.Serialization;
using KnA.Core.Encoding;
using KnA.Core.Queue;

namespace KnA.Core.Remote;

/// <summary>The desktop app's connection to a KnA server (Settings → "Encode on a KnA server").</summary>
public sealed record RemoteServerSettings
{
    /// <summary>On: the queue, the encodes and the hardware are the server's; off: this computer (one click back).</summary>
    public bool Enabled { get; init; }
    /// <summary>Address of the server, e.g. http://192.168.1.10:8585 or https://kna.example.com/kna.</summary>
    public string? Url { get; init; }
    public string? User { get; init; }
    /// <summary>The password is kept in the system's keychain (never in the settings file).</summary>
    public bool Remember { get; init; } = true;
    /// <summary>SHA-256 of a self-signed HTTPS certificate accepted once (pinned).</summary>
    public string? PinnedCertificate { get; init; }
    /// <summary>A system notification when results are home (or were deleted on the server before coming back).</summary>
    public bool Notifications { get; init; } = true;
    /// <summary>How files of this computer reach the server (Automatic: KnA chooses by the server's free space).</summary>
    public TransferMode Transfer { get; init; } = TransferMode.Automatic;
}

/// <summary>How a file of this computer reaches the server.</summary>
public enum TransferMode
{
    /// <summary>Whole upload when the server has room for the source and its result, streaming otherwise.</summary>
    Automatic,
    /// <summary>Always the whole file (this computer may then be switched off).</summary>
    Upload,
    /// <summary>Always streamed: the server keeps only the result (this computer stays on and connected).</summary>
    Stream,
}

/// <summary>A folder of the server (its own files: browse and queue them without uploading).</summary>
public sealed record ServerFolder(string? Path, string? Parent, List<ServerEntry> Entries, List<string> Roots);
public sealed record ServerEntry(string Name, string Path, bool IsDirectory, long Size, string Kind = "other");

/// <summary>A media file's streams as the server describes them (file manager's properties).</summary>
public sealed record MediaFile(string? Summary, double Duration, List<MediaStream> Streams);
public sealed record MediaStream(int Index, string Kind, string Codec, string? Language, string? Title, string? Details);

/// <summary>/api/version: what a server is and which API it speaks.</summary>
public sealed record ServerInfo(string App, string Version, int ApiVersion, string Platform, string Name)
{
    /// <summary>The API this build of the desktop app speaks; a server with a lower one must be updated.</summary>
    public const int ClientApiVersion = 1;
}

/// <summary>A KnA server found on the local network (discovery answer).</summary>
public sealed record FoundServer(string Name, string Url, string Version, string Platform);

/// <summary>A job of the server as the API sends it (the fields the desktop app shows).</summary>
public sealed record RemoteJob
{
    public Guid Id { get; init; }
    public string FileName { get; init; } = "";
    public string Folder { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public JobSettings Settings { get; init; } = new();
    public JobEdit Edit { get; init; } = new();
    public JobStatus Status { get; init; }
    public string? Stage { get; init; }
    public string? Message { get; init; }
    /// <summary>Why it failed, in plain words (older servers: not said).</summary>
    public Queue.JobExplanation? Explanation { get; init; }
    public double Percent { get; init; }
    public string? MediaSummary { get; init; }
    public string? ProbeError { get; init; }
    public string? OutputPath { get; init; }
    public double? Fps { get; init; }
    public double? Speed { get; init; }
    public long? Size { get; init; }
    public double? ElapsedSeconds { get; init; }
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public bool Encoding { get; init; }
    public bool Indeterminate { get; init; }
    public double? StagePercent { get; init; }
    /// <summary>The source is streamed from a client computer (null: uploaded or the server's own file).</summary>
    public StreamState? Stream { get; init; }
    /// <summary>The encoded video comes back in pieces while it is written; this computer makes the file.</summary>
    public bool ReturnPieces { get; init; }
    /// <summary>A music job (an album converted track by track); null for video jobs.</summary>
    public RemoteMusic? Music { get; init; }
    /// <summary>Warnings of the last validation (an album: what its conversion loses).</summary>
    public IReadOnlyList<Encoding.ValidationIssue>? Issues { get; init; }
}

/// <summary>A music job as the API sends it.</summary>
public sealed record RemoteMusic(Music.MusicSettings Settings, string Root, string? OutputRoot, List<RemoteMusicTrack> Tracks);
public sealed record RemoteMusicTrack(string Name, Music.MusicTrackStatus Status, double Percent, string? Message, string? Summary, double Duration, string? Output,
    Music.MusicOrigin? Origin = null);

/// <summary>A job's source read from the client while the server encodes (streaming mode).</summary>
/// <param name="BytesPerSecond">How fast the client sends it (0: not measured yet).</param>
/// <param name="ClientSeen">When the client last answered.</param>
/// <param name="Waiting">The server is waiting for the client (switched off or disconnected).</param>
public sealed record StreamState(string Id, double BytesPerSecond, DateTimeOffset? ClientSeen, bool Waiting);

/// <summary>/api/space: room for what a client sends (streaming mode when the source does not fit).</summary>
/// <param name="Free">Free bytes in the folder uploads and streamed sources' results go to.</param>
/// <param name="Streaming">The server can read a source from the client while it encodes.</param>
/// <param name="Pieces">The server can send the encoded video back in pieces while it encodes (older servers: no).</param>
public sealed record ServerSpace(long Free, bool Streaming, int Block, bool Pieces = false);

public sealed record RemoteQueueState
{
    public bool Running { get; init; }
    public bool Paused { get; init; }
    public Guid? CurrentJob { get; init; }
    public bool OtherAccount { get; init; }
}

/// <summary>/api/state, the parts the desktop app uses.</summary>
public sealed record RemoteState
{
    public string Version { get; init; } = "";
    public string Platform { get; init; } = "";
    public List<RemoteJob> Jobs { get; init; } = [];
    public RemoteQueueState Queue { get; init; } = new();
    [JsonPropertyName("settings")] public RemoteSettingsPart? Settings { get; init; }
}

public sealed record RemoteSettingsPart
{
    public Tools.FfmpegCapabilities? Capabilities { get; init; }
}


/// <summary>The account's Subsonic libraries (<c>GET /api/subsonic</c>); <paramref name="ClientMode"/>: the server converts from them for a desktop app.</summary>
public sealed record SubsonicLibraries(IReadOnlyList<Music.SubsonicAccount> Accounts, bool ClientMode = false);

/// <summary>What a conversion from a Subsonic library queued; <paramref name="Home"/>: the jobs whose results come to this computer.</summary>
public sealed record SubsonicQueued(int Added, IReadOnlyList<SubsonicHomeJob>? Home = null);

public sealed record SubsonicHomeJob(Guid Id, string Name);

/// <summary>A music preset the account may use; <c>Shared</c>: an administrator's.</summary>
public sealed record RemoteMusicPreset(Music.MusicPreset Preset, bool Shared);

/// <summary>The account's automatic rules and what each did last (null: not run yet).</summary>
public sealed record SubsonicRulesView(IReadOnlyList<Music.SubsonicRule> Rules, IReadOnlyDictionary<string, SubsonicRuleStatus?> States);

public sealed record SubsonicRuleStatus(DateTimeOffset? LastRun, string? LastMessage, bool LastFailed, IReadOnlyList<string> Log);

/// <summary>What a rule would convert now.</summary>
public sealed record SubsonicRuleTry(string Message, IReadOnlyList<SubsonicRuleTry.Item> Albums)
{
    public sealed record Item(string Name, string? Artist, string Why);
}
