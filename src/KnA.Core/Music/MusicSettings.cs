using System.Text.Json.Serialization;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>The formats the audio converter writes. <see cref="Copy"/> keeps the audio as it is (re-mux / retag / rename).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusicFormat>))]
public enum MusicFormat { Flac, Alac, Wav, Aiff, WavPack, Opus, Aac, Mp3, Vorbis, Copy }

/// <summary>What happens to cover art.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusicCover>))]
public enum MusicCover
{
    /// <summary>The embedded picture is carried over; a track without one gets the folder's (cover.jpg, folder.jpg…).</summary>
    Auto,
    /// <summary>Only the embedded picture, as it is.</summary>
    Embedded,
    /// <summary>No picture in the outputs.</summary>
    None,
}

/// <summary>What happens to the volume tags (ReplayGain, Opus's R128 gains).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusicGain>))]
public enum MusicGain
{
    /// <summary>The source's tags carried over (REPLAYGAIN_* ⇄ R128_* for Opus).</summary>
    Keep,
    /// <summary>Measured again on the converted audio: track and album gain and peak.</summary>
    Compute,
    /// <summary>No volume tags in the outputs.</summary>
    Remove,
}

/// <summary>Loudness normalisation: the audio itself turned up or down.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusicNormalize>))]
public enum MusicNormalize { Off, Track, Album }

/// <summary>
/// The settings of a music job (point 7 of docs/TODO.md): the output format and its quality, the limits of sample
/// rate / bit depth / channels (KnA resamples with dither and downmixes only when needed), cover art, names.
/// </summary>
public sealed record MusicSettings
{
    public MusicFormat Format { get; init; } = MusicFormat.Flac;

    /// <summary>FLAC compression level (0–12, FFmpeg's encoder; 5 is the reference encoder's default, 8 its "best").</summary>
    public int FlacLevel { get; init; } = 8;

    /// <summary>Opus / AAC: kilobits per second for a stereo pair (scaled with the channels); 0 = KnA's default.</summary>
    public int Kbps { get; init; }

    /// <summary>MP3: LAME's VBR quality (V0 = best … V9); null = constant bitrate (<see cref="Kbps"/>, 320 by default).</summary>
    public int? Mp3Vbr { get; init; } = 0;

    /// <summary>Vorbis quality (-q, 0–10).</summary>
    public double VorbisQuality { get; init; } = 6;

    /// <summary>Highest sample rate of the outputs in Hz; 0 = the source's (when the format can hold it).</summary>
    public int MaxSampleRate { get; init; }

    /// <summary>
    /// The sample rate DSD (SACD, DSF, DFF) becomes when it is converted to PCM: 88200 (the usual choice: everything up to
    /// 44 kHz, in half the space) or 176400 (the whole band up to the Scarlet Book's 50 kHz low-pass). <see cref="MaxSampleRate"/> may lower it.
    /// </summary>
    public int DsdRate { get; init; } = 88200;

    /// <summary>Which area of a SACD is converted (the other one when the disc has only that).</summary>
    public SacdArea SacdArea { get; init; } = SacdArea.Stereo;

    /// <summary>Highest bit depth of lossless / PCM outputs (16 or 24); 0 = the source's (when the format can hold it).</summary>
    public int MaxBitDepth { get; init; }

    /// <summary>Channels of the outputs: 0 = the source's (when the format can hold them), 2 = stereo, 1 = mono.</summary>
    public int Channels { get; init; }

    public MusicCover Cover { get; init; } = MusicCover.Auto;

    /// <summary>
    /// Largest side of the embedded cover in pixels (0 = as it is): larger pictures become baseline JPEGs of this size,
    /// which car stereos and old players show (many skip big or progressive ones). Never enlarged.
    /// </summary>
    public int CoverMaxSize { get; init; }

    /// <summary>Volume tags: carried over, computed (ReplayGain 2.0; R128 gains for Opus) or removed.</summary>
    public MusicGain ReplayGain { get; init; } = MusicGain.Keep;

    /// <summary>Loudness normalisation of the audio (not with Copy, which keeps the audio as it is).</summary>
    public MusicNormalize Normalize { get; init; } = MusicNormalize.Off;

    /// <summary>The loudness normalisation aims at, in LUFS (−18 ReplayGain, −14 Spotify / YouTube, −16 Apple Music, −23 EBU R128).</summary>
    public double TargetLufs { get; init; } = -18;

    /// <summary>
    /// Names and folders of the outputs, relative to the output folder, e.g.
    /// <c>{albumartist}/{year} - {album}/{disc}{track} - {title}</c>; empty = the source's folders and names.
    /// </summary>
    public string? NameTemplate { get; init; }

    /// <summary>Where the album goes; empty = next to the source folder, in "Album [FLAC]" (or the output folder of the settings).</summary>
    public string? OutputFolder { get; init; }

    /// <summary>Lossless outputs are decoded again and compared with the source, sample by sample (hash).</summary>
    public bool Verify { get; init; } = true;

    /// <summary>Tracks converted at the same time; 0 = one per processor core.</summary>
    public int Parallel { get; init; }

    /// <summary>An existing output is replaced (otherwise the track is skipped and said).</summary>
    public bool Overwrite { get; init; }

    /// <summary>The converted album's tags fixed from MusicBrainz when the match is sure (otherwise said, nothing written).</summary>
    public bool AutoTag { get; init; }

    /// <summary>
    /// The user's foobar2000 DSP on the way (slice 7.F3b): "playback" (the chain playback uses) or a DSP preset's name;
    /// empty = none. When set, every track is decoded by foobar2000 through foo_kna.
    /// </summary>
    public string? Foobar2000Dsp { get; init; }

    /// <summary>The format and its quality, e.g. "FLAC 8", "Opus 160k", "MP3 V0".</summary>
    [JsonIgnore]
    public string FormatLabel => Format switch
    {
        MusicFormat.Flac => $"FLAC {FlacLevel}",
        MusicFormat.Opus or MusicFormat.Aac => $"{MusicFormats.Name(Format)} {MusicPlanner.StereoKbps(this)}k",
        MusicFormat.Mp3 => Mp3Vbr is { } v ? $"MP3 V{v}" : $"MP3 {Math.Min(320, MusicPlanner.StereoKbps(this))}k",
        MusicFormat.Vorbis => $"Vorbis q{VorbisQuality.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}",
        MusicFormat.Copy => L.T("Copy"),
        _ => MusicFormats.Name(Format),
    };

    /// <summary>
    /// The same settings without the values that change nothing: a limit the format does not have (bit depth of a lossy
    /// one, sample rate of Opus, anything of the audio with Copy), the quality of another format, a loudness with the
    /// normalisation off. What the forms show and what is compared.
    /// </summary>
    [JsonIgnore]
    public MusicSettings Effective
    {
        get
        {
            bool copy = Format == MusicFormat.Copy, lossless = MusicFormats.Of(Format).Lossless && !copy;
            bool kbps = Format is MusicFormat.Opus or MusicFormat.Aac || (Format == MusicFormat.Mp3 && Mp3Vbr is null);
            var usual = new MusicSettings();
            return this with
            {
                FlacLevel = Format == MusicFormat.Flac ? FlacLevel : usual.FlacLevel,
                Kbps = !kbps ? 0 : Format == MusicFormat.Mp3 ? Math.Min(320, MusicPlanner.StereoKbps(this)) : MusicPlanner.StereoKbps(this),
                Mp3Vbr = Format == MusicFormat.Mp3 ? Mp3Vbr : usual.Mp3Vbr,
                VorbisQuality = Format == MusicFormat.Vorbis ? VorbisQuality : usual.VorbisQuality,
                MaxSampleRate = MusicFormats.RateLimits(Format).Contains(MaxSampleRate) ? MaxSampleRate : 0,
                MaxBitDepth = lossless ? MaxBitDepth : 0,
                Channels = copy ? 0 : Channels,
                DsdRate = copy ? usual.DsdRate : DsdRate,
                CoverMaxSize = Cover == MusicCover.None ? 0 : CoverMaxSize,
                Normalize = copy ? MusicNormalize.Off : Normalize,
                TargetLufs = copy || Normalize == MusicNormalize.Off ? usual.TargetLufs : TargetLufs,
                Verify = !lossless || Verify,
            };
        }
    }

    /// <summary>A short description for the queue, e.g. "FLAC 8", "Opus 160k", "MP3 V0".</summary>
    [JsonIgnore]
    public string Label => Effective.Describe();

    private string Describe() => FormatLabel
      + (MaxSampleRate > 0 || MaxBitDepth > 0 ? " · " + Limits() : "") + (Channels is 1 or 2 ? " · " + (Channels == 1 ? "mono" : "stereo") : "")
      + (ReplayGain == MusicGain.Compute ? " · ReplayGain" : "")
      + (SacdArea == SacdArea.Multichannel ? " · SACD " + L.T("multichannel") : "")
      + (DsdRate == 176400 ? " · DSD 176.4 kHz" : "")
      + (Normalize != MusicNormalize.Off
          ? " · " + TargetLufs.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " LUFS" : "");

    private string Limits() =>
        (MaxBitDepth > 0 ? MaxBitDepth + "-bit" : "") + (MaxBitDepth > 0 && MaxSampleRate > 0 ? "/" : "")
        + (MaxSampleRate > 0 ? (MaxSampleRate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kHz" : "");
}

/// <summary>What each output format can hold, and how it is written.</summary>
public sealed record MusicFormatInfo(
    MusicFormat Format, string Name, string Extension, bool Lossless, int MaxChannels, int MaxBits,
    IReadOnlyList<int>? Rates, bool Pictures, bool PictureTags);

public static class MusicFormats
{
    // Supported sample rates are those FFmpeg's encoders list (`ffmpeg -h encoder=libopus`, `=libmp3lame`, `=aac`);
    // lossless formats and PCM take any rate. Pictures: muxers that take an attached picture stream (FLAC, MP4, MP3,
    // AIFF with ID3v2); Ogg carries it as a METADATA_BLOCK_PICTURE comment, which KnA writes itself.
    private static readonly int[] Mp3Rates = [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000];
    private static readonly int[] AacRates = [7350, 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 64000, 88200, 96000];

    public static readonly IReadOnlyList<MusicFormatInfo> All =
    [
        new(MusicFormat.Flac, "FLAC", ".flac", true, 8, 24, null, true, false),
        new(MusicFormat.Alac, "ALAC", ".m4a", true, 8, 24, null, true, false),
        new(MusicFormat.Wav, "WAV", ".wav", true, 8, 24, null, false, false),
        new(MusicFormat.Aiff, "AIFF", ".aiff", true, 8, 24, null, true, false),
        new(MusicFormat.WavPack, "WavPack", ".wv", true, 8, 24, null, false, false),
        new(MusicFormat.Opus, "Opus", ".opus", false, 8, 0, [48000], false, true),
        new(MusicFormat.Aac, "AAC", ".m4a", false, 8, 0, AacRates, true, false),
        new(MusicFormat.Mp3, "MP3", ".mp3", false, 2, 0, Mp3Rates, true, false),
        new(MusicFormat.Vorbis, "Vorbis", ".ogg", false, 8, 0, null, false, true),
        new(MusicFormat.Copy, "Copy", "", true, 0, 0, null, true, false),
    ];

    private static readonly int[] Limits = [192000, 176400, 96000, 88200, 48000, 44100];

    /// <summary>
    /// The highest sample rates worth offering for a format, from the largest: none for Copy (the audio stays as it is)
    /// and for Opus, which KnA always encodes at 48 kHz, the rate players decode it at (RFC 7845, section 5.1); nothing above what the encoder takes.
    /// </summary>
    public static IReadOnlyList<int> RateLimits(MusicFormat f) => f switch
    {
        MusicFormat.Copy or MusicFormat.Opus => [],
        _ when Of(f).Rates is { } rates => [.. Limits.Where(rates.Contains)],
        _ => Limits,
    };

    public static MusicFormatInfo Of(MusicFormat f) => All.First(i => i.Format == f);

    /// <summary>One line for the format picker.</summary>
    public static string Describe(MusicFormat f) => f switch
    {
        MusicFormat.Flac => L.T("Lossless, compressed: the samples stay exactly the same. The usual choice for an archive."),
        MusicFormat.Alac => L.T("Lossless for Apple devices and iTunes / Music (.m4a)."),
        MusicFormat.Wav => L.T("Uncompressed PCM: big files, read by everything; few tags, no cover."),
        MusicFormat.Aiff => L.T("Uncompressed PCM in Apple's container, with tags and cover."),
        MusicFormat.WavPack => L.T("Lossless, compressed, with APE tags (no embedded cover)."),
        MusicFormat.Opus => L.T("The best lossy format today: small files that sound transparent from about 128–160 kbps."),
        MusicFormat.Aac => L.T("Lossy, played by every phone, car and TV (.m4a); KnA uses the best AAC encoder present."),
        MusicFormat.Mp3 => L.T("Lossy, played by anything, old car stereos included; V0 is LAME's best VBR."),
        MusicFormat.Vorbis => L.T("Lossy Ogg Vorbis, for players that don't read Opus."),
        MusicFormat.Copy => L.T("No re-encoding: the audio stays as it is, only the tags, names and folders change."),
        _ => "",
    };

    /// <summary>The FFmpeg encoder a format needs (null: none, or an AAC encoder chosen among several).</summary>
    public static string? Encoder(MusicFormat f) => f switch
    {
        MusicFormat.Flac => "flac", MusicFormat.Alac => "alac", MusicFormat.WavPack => "wavpack", MusicFormat.Opus => "libopus",
        MusicFormat.Mp3 => "libmp3lame", MusicFormat.Vorbis => "libvorbis", MusicFormat.Wav => "pcm_s16le", MusicFormat.Aiff => "pcm_s16be",
        _ => null,
    };
    public static string Name(MusicFormat f) => Of(f).Name;

    /// <summary>Extensions the converter reads (anything FFmpeg decodes; video files give their first audio track).</summary>
    public static readonly string[] InputExtensions =
    [
        ".flac", ".wav", ".w64", ".rf64", ".aiff", ".aif", ".aifc", ".m4a", ".alac", ".caf", ".ape", ".wv", ".tak", ".tta",
        ".ofr", ".dsf", ".dff", ".mp3", ".mp2", ".aac", ".opus", ".ogg", ".oga", ".spx", ".wma", ".ac3", ".eac3", ".dts",
        ".mka", ".mpc", ".shn",
    ];

    public static bool IsAudioFile(string path) =>
        InputExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())
        && !Path.GetFileName(path).StartsWith(MusicRunner.TempPrefix, StringComparison.Ordinal);
}
