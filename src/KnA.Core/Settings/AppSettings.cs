using System.Text.Json;
using System.Text.Json.Serialization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Settings;

public enum ProcessPriority { Normal, BelowNormal, Idle }

/// <summary>Decoding the source on the GPU (NVDEC, D3D11VA, VA-API, VideoToolbox): frames come back to system memory.</summary>
public enum HardwareDecoding
{
    /// <summary>With GPU encoders (the source decoder then matches the encoder's GPU).</summary>
    Auto,
    /// <summary>Also with CPU encoders and previews (FFmpeg picks the GPU).</summary>
    Always,
    Off,
}

public sealed class AppSettings
{
    // ---- general
    /// <summary>"Auto" (system language), "it" or "en".</summary>
    public string Language { get; set; } = "Auto";
    public bool RestoreQueue { get; set; } = true;
    public bool ConfirmOnClose { get; set; } = true;
    // ---- output
    /// <summary>Output file name: {name} = source name, {label} = profile/codec/quality summary, {profile}, {codec}, {res}, {date}.</summary>
    public string OutputNameTemplate { get; set; } = OutputNaming.DefaultTemplate;
    // ---- processing
    public ProcessPriority Priority { get; set; } = ProcessPriority.BelowNormal;
    /// <summary>Folder for temporary files (subtitles, fonts, HDR metadata, previews); null = data folder.</summary>
    public string? TempDirectory { get; set; }
    public int StallTimeoutMinutes { get; set; } = 10;
    public int KeepLogs { get; set; } = 300;
    // ---- web server: results waiting for the desktop app in client mode (the account's outbox)
    /// <summary>Days a finished result waits on the server for its desktop app; then it is deleted (0 = no limit).</summary>
    public int OutboxDays { get; set; } = 14;
    /// <summary>Space each account's outbox may take, in GB (0 = no limit): beyond it the oldest results are deleted first.</summary>
    public int OutboxQuotaGb { get; set; }

    public string? FfmpegPath { get; set; }
    /// <summary>The user's foobar2000 (install or portable folder); empty = look in the usual places (Tools.Foobar2000).</summary>
    public string? Foobar2000Path { get; set; }
    /// <summary>"Fix the tags" writes through the user's foobar2000 (its field names); off = KnA itself, as MusicBrainz Picard.</summary>
    public bool Foobar2000Tags { get; set; }
    /// <summary>
    /// Extra FFmpeg builds (e.g. one compiled with libfdk_aac, or a newer one with Vulkan encoders). They are
    /// tested at detection time and each job uses the build that has its encoders (custom builds first).
    /// </summary>
    public List<string> CustomFfmpegBuilds { get; set; } = [];
    /// <summary>FFmpeg downloaded by the component manager: "release" (newest release branch) or "master" (nightly).</summary>
    public string FfmpegChannel { get; set; } = "release";
    /// <summary>User-chosen companion programs: ffprobe, fdkaac, dovi_tool, hdr10plus_tool, vspipe, scxvid, python.</summary>
    public Dictionary<string, string> ToolPaths { get; set; } = [];
    public string? VaapiDevice { get; set; }
    /// <summary>
    /// Decode the source on the GPU. A UHD HEVC remux decoded on the CPU limits a GPU encode to the CPU's speed
    /// (and every parallel segment decodes its own part): NVDEC & co. remove that bottleneck.
    /// </summary>
    public HardwareDecoding HardwareDecoding { get; set; } = HardwareDecoding.Auto;
    /// <summary>Video encodes are written in pieces, so a stopped or crashed encode continues where it was (see ResumableEncoder).</summary>
    public bool ResumableEncoding { get; set; } = true;
    /// <summary>
    /// VapourSynth reads the video of CPU encodes (L-SMASH source, then the catalogue's filters), like StaxRip: the
    /// script is the frameserver of the encode. GPU encoders keep their GPU decoding; unsafe sources stay with FFmpeg.
    /// </summary>
    public bool VapourSynthForEncodes { get; set; } = true;
    /// <summary>null = write next to the source file.</summary>
    public string? OutputDirectory { get; set; }
    public JobSettings Defaults { get; set; } = new();
    public PostQueueAction PostAction { get; set; } = PostQueueAction.Nothing;
    /// <summary>Working files of the jobs: next to the source video (hidden ".kna-work") or in the data folder.</summary>
    public Queue.WorkLocation WorkLocation { get; set; } = Queue.WorkLocation.NextToSource;
    /// <summary>Subtitle OCR: engine (Tesseract / PaddleOCR), italics, common fixes.</summary>
    public Ocr.OcrOptions Ocr { get; set; } = new();
    /// <summary>Command run after every job (macros: see <see cref="Queue.QueueEvents"/>); empty = none.</summary>
    public string AfterJobCommand { get; set; } = "";
    /// <summary>Command run when the queue has finished ({done}, {failed}); empty = none.</summary>
    public string AfterQueueCommand { get; set; } = "";
    /// <summary>"System", "Light", "Dark" or "GoldenDarkness" (black, gold and crimson, built on the dark theme).</summary>
    public string Theme { get; set; } = "System";
    /// <summary>
    /// "Pro" mode: the full editor, parameter pages and filter catalogue. Off = quick mode (destination, optional
    /// maximum size, Start). Null = settings written before quick mode existed: they stay Pro; a new install starts quick.
    /// </summary>
    public bool? Pro { get; set; }
    [JsonIgnore] public bool IsPro => Pro ?? true;
    /// <summary>The audio converter's settings for new music jobs (format, quality, limits, names).</summary>
    public KnA.Core.Music.MusicSettings Music { get; set; } = new();
    /// <summary>Saved presets of the audio converter (the desktop's, or the ones a server's administrators share).</summary>
    public List<KnA.Core.Music.MusicPreset> MusicPresets { get; set; } = [];
    /// <summary>Subsonic / OpenSubsonic libraries (passwords in the keychain on the desktop, here on the server).</summary>
    public List<KnA.Core.Music.SubsonicAccount> Subsonic { get; set; } = [];
    /// <summary>
    /// On a KnA server: the Subsonic servers users (not administrators) may have their libraries read from, as
    /// "host", "host:port" or "*.domain". Empty = none: the server never contacts an address a user typed (SSRF).
    /// </summary>
    public List<string> SubsonicAllowedHosts { get; set; } = [];

    /// <summary>Automatic rules on the Subsonic libraries (the desktop's, or the administrators' shared ones).</summary>
    public List<KnA.Core.Music.SubsonicRule> SubsonicRules { get; set; } = [];

    /// <summary>Radarr, Sonarr and Lidarr (the API keys in the keychain on the desktop, here on the server).</summary>
    public List<KnA.Core.Arr.ArrInstance> Arr { get; set; } = [];

    /// <summary>The AcoustID application key, when not the one the release was built with ($ACOUSTID_CLIENT_KEY otherwise).</summary>
    public string? AcoustIdClientKey { get; set; }
    /// <summary>On a KnA server: the administrators' AcoustID user key (never sent to the browser).</summary>
    public string? AcoustIdUserKey { get; set; }

    /// <summary>Quick mode's last choice (destination, limit, maximum size).</summary>
    public QuickChoice Quick { get; set; } = new();
    public List<string> FolderExtensions { get; set; } = [.. MediaExtensions.Video];
    /// <summary>Blu-ray / DVD: queue every title longer than <see cref="DiscMinMinutes"/> (episodes) instead of the main one only.</summary>
    public bool DiscAllTitles { get; set; } = true;
    /// <summary>Folders whose new files are queued automatically, each with its preset.</summary>
    public List<Queue.WatchFolder> WatchFolders { get; set; } = [];
    /// <summary>LLM assistant (Ollama, LM Studio, Unsloth Studio, llama.cpp…) and the neural upscaler.</summary>
    public Ai.AiSettings Ai { get; set; } = new();
    public int DiscMinMinutes { get; set; } = 3;
    /// <summary>Extra FFmpeg arguments, space separated (advanced).</summary>
    public string ExtraArguments { get; set; } = "";
    public FfmpegCapabilities? Capabilities { get; set; }
    /// <summary>Speeds measured by the optional GPU mini benchmark (rigaya encoders, one per profile).</summary>
    public List<Encoding.GpuBenchmarkResult> GpuBenchmarks { get; set; } = [];
    /// <summary>Speeds of the three quality profiles measured by the compatibility test (<see cref="MachineProfiles"/>).</summary>
    public MachineSpeeds? ProfileSpeeds { get; set; }
    public bool CheckUpdatesOnStart { get; set; } = true;
    /// <summary>Install a new version by itself (when the program folder may be written; otherwise only tell).</summary>
    public bool AutoInstallUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>Preset names offered in the Windows "Send to" menu.</summary>
    public List<string> SendToPresets { get; set; } = [];
    /// <summary>Desktop app: encode on a KnA server instead of this computer (the password is in the system's keychain).</summary>
    public Remote.RemoteServerSettings Remote { get; set; } = new();
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
}

public static class MediaExtensions
{
    public static readonly string[] Video =
        [".mkv", ".mp4", ".m2ts", ".ts", ".avi", ".mov", ".webm", ".rmvb", ".ogm", ".flv", ".vob", ".mpg", ".mpeg", ".3gp", ".m4v", ".wmv", ".vpy", ".avs",
         ".mxf", ".mts", ".m2t", ".mpv", ".y4m", ".nut", ".dv", ".wtv", ".dvr-ms", ".asf", ".f4v", ".ogv", ".divx", ".evo", ".iso"];

    public static bool IsVideo(string path) => Video.Contains(Path.GetExtension(path).ToLowerInvariant());
}

/// <summary>Loads/saves settings as JSON in the data directory (AppData/KnA, or $KNA_DATA_DIR in Docker).</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string DataDirectory { get; }
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    private string? _tempOverride;
    public string TempDirectory => _tempOverride ?? Path.Combine(DataDirectory, "temp");

    /// <summary>Applies the settings that change paths or global behaviour.</summary>
    public int KeepLogs { get; private set; } = 300;

    public void Apply(AppSettings s)
    {
        KeepLogs = Math.Clamp(s.KeepLogs, 10, 100_000);
        _tempOverride = string.IsNullOrWhiteSpace(s.TempDirectory) ? null : Path.Combine(s.TempDirectory, "KnA-temp");
        Directory.CreateDirectory(TempDirectory);
        L.Override = s.Language is "it" or "en" ? s.Language : null;
        Media.Discs.DiscSource.MinTitleLength = TimeSpan.FromMinutes(Math.Clamp(s.DiscMinMinutes, 0, 600));
        Media.Discs.DiscSource.WorkDirectory = Path.Combine(TempDirectory, "discs");
    }

    public SettingsStore(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory
                        ?? AppEnv.Get("DATA_DIR") ?? AppEnv.DefaultDataDirectory();
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(TempDirectory);
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Json) ?? new AppSettings();
                Apply(loaded);
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException)
        {
            // Keep the broken file for inspection instead of silently losing it.
            try { File.Copy(SettingsPath, SettingsPath + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true); } catch (IOException) { }
        }
        // A new install starts in quick mode; the full editor is one switch away ("Pro").
        return new AppSettings { Pro = false };
    }

    /// <summary>Keeps the newest <paramref name="keep"/> job logs.</summary>
    public void RotateLogs(int keep = 300)
    {
        try
        {
            foreach (var old in new DirectoryInfo(LogsDirectory).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
                try { old.Delete(); } catch (IOException) { }
        }
        catch (IOException) { }
    }

    /// <summary>Removes temporary folders left by a crash or a killed process.</summary>
    public void CleanTemp()
    {
        try
        {
            foreach (var d in Directory.GetDirectories(TempDirectory))
                try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
    }

    /// <summary>Writes an unhandled exception to logs/crash-*.log.</summary>
    public string WriteCrashLog(Exception ex, string where)
    {
        var path = Path.Combine(LogsDirectory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        try { File.WriteAllText(path, $"KnA {Queue.AppInfo.Version} ({where})\n{RuntimeInformationText()}\n\n{ex}"); } catch (IOException) { }
        return path;
    }

    /// <summary>Appends a line to logs/events.log (after-queue commands and other queue-level events).</summary>
    public void WriteEventLog(string text)
    {
        try { File.AppendAllText(Path.Combine(LogsDirectory, "events.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string RuntimeInformationText() =>
        $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} · .NET {Environment.Version}";

    public void Save(AppSettings settings)
    {
        Apply(settings);
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
        File.Move(tmp, SettingsPath, overwrite: true);
    }
}
