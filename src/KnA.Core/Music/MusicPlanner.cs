using System.Globalization;
using System.Text;
using KnA.Core.Encoding;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>What the machine offers the converter: the encoders of the FFmpeg build and its resampler.</summary>
public sealed record MusicEnvironment(AudioEncoderSet Encoders, bool Soxr)
{
    public static MusicEnvironment Default { get; } = new(AudioEncoderSet.Default, true);
}

/// <summary>How one track is converted.</summary>
public sealed record MusicTrackPlan
{
    public required string Output { get; init; }
    /// <summary>FFmpeg's arguments without the output file (the runner adds progress options and its temporary name).</summary>
    public required IReadOnlyList<string> Args { get; init; }
    /// <summary>The muxer of the output (written under a temporary name, so the format is given explicitly).</summary>
    public required string Muxer { get; init; }
    /// <summary>AAC made by qaac / fdkaac (<see cref="AudioEncoderSet.Qaac"/>, <see cref="AudioEncoderSet.Fdkaac"/>): FFmpeg decodes to a WAV pipe.</summary>
    public string? ExternalEncoder { get; init; }
    public AudioTrackPlan? ExternalPlan { get; init; }
    /// <summary>With an external encoder: FFmpeg's arguments that decode the track to a WAV on stdout.</summary>
    public IReadOnlyList<string>? PreArgs { get; init; }
    public int SampleRate { get; init; }
    public int Bits { get; init; }
    public int Channels { get; init; }
    /// <summary>
    /// Volume tags the runner writes itself into an M4A (ALAC / AAC) after FFmpeg: its MP4 muxer drops tags it does
    /// not know, ReplayGain's among them. Null for other formats.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Mp4Tags { get; init; }
    /// <summary>The cover is carried in an Ogg comment (METADATA_BLOCK_PICTURE) that the runner writes into an FFmetadata file.</summary>
    public bool OggPicture { get; init; }
    /// <summary>A picture file added as input #1 (the folder's cover), for formats with attached pictures.</summary>
    public string? CoverFile { get; init; }
    /// <summary>
    /// The output is the source file itself, copied byte for byte (Copy of DSD: FFmpeg writes neither DSF nor DFF);
    /// <see cref="Args"/> is empty.
    /// </summary>
    public bool CopyFile { get; init; }
    /// <summary>The decoded samples of the output must equal the source's (lossless, nothing changed): PCM format compared, or null.</summary>
    public string? VerifyAs { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Plans the conversion of one track: format, sample rate (resampled with SoX's resampler when the format or the
/// settings need it), bit depth (lowered with TPDF dither), channels (downmixed with FFmpeg's standard matrix: centre
/// and surrounds at −3 dB), tags and cover art carried over, name from the template.
/// </summary>
public static class MusicPlanner
{
    /// <summary>The bitrate for a stereo pair: the settings' or KnA's default (Opus 160, AAC 256, MP3 CBR 320).</summary>
    public static int StereoKbps(MusicSettings s) => s.Kbps > 0 ? s.Kbps : s.Format switch
    {
        MusicFormat.Opus => 160,
        MusicFormat.Aac => 256,
        _ => 320,
    };

    private static int ScaledKbps(MusicSettings s, int channels)
    {
        int k = StereoKbps(s);
        var scaled = channels <= 1 ? k / 2 : k * channels / 2;
        return s.Format == MusicFormat.Mp3 ? Math.Min(320, scaled) : scaled;
    }

    // Average kbps of LAME's V0-V6 in stereo (wiki.hydrogenaudio.org, LAME; no figures there for V7-V9).
    private static readonly int[] Mp3VbrKbps = [240, 220, 190, 170, 160, 130, 120];
    // libvorbis's nominal kbps of -q 0-10 in stereo, as it writes them into its files at 44.1 kHz.
    private static readonly int[] VorbisKbps = [64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 500];

    /// <summary>About how many kbps a lossy output of this source takes (0: unknown, or not a lossy format).</summary>
    public static int ExpectedKbps(MusicSettings s, int sourceChannels)
    {
        int channels = Math.Clamp(s.Channels > 0 ? Math.Min(s.Channels, sourceChannels) : sourceChannels, 1, 8);
        if (s.Format == MusicFormat.Mp3) channels = Math.Min(2, channels);
        int stereo;
        switch (s.Format)
        {
            case MusicFormat.Mp3 when s.Mp3Vbr is { } v: stereo = v >= 0 && v < Mp3VbrKbps.Length ? Mp3VbrKbps[v] : 0; break;
            case MusicFormat.Vorbis:
                var q = Math.Clamp(s.VorbisQuality, 0, 10);
                int low = Math.Min(9, (int)q);
                stereo = (int)(VorbisKbps[low] + (VorbisKbps[low + 1] - VorbisKbps[low]) * (q - low));
                break;
            case MusicFormat.Opus or MusicFormat.Aac or MusicFormat.Mp3: return ScaledKbps(s, channels);
            default: return 0;
        }
        return stereo * channels / 2;
    }

    public static MusicTrackPlan Plan(MusicSource src, MusicSettings s, string output, MusicEnvironment env, string? folderCover = null,
        MusicLevel? level = null) =>
        WithMp4Tags(Plan(src, s, output, env, folderCover, false, level), src, level);

    /// <summary>The volume tags an M4A output gets: the source's (Keep), overridden by the level's (an empty value removes).</summary>
    private static MusicTrackPlan WithMp4Tags(MusicTrackPlan plan, MusicSource src, MusicLevel? level)
    {
        if (plan.Muxer != "ipod") return plan;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in MusicLoudness.GainKeys.Take(4))
            if (src.Tag(k.ToLowerInvariant()) is { } v) tags[k] = v;
        if (level is not null) foreach (var (k, v) in level.Tags) { if (v.Length == 0) tags.Remove(k); else if (!k.StartsWith("R128", StringComparison.Ordinal)) tags[k] = v; }
        return tags.Count == 0 ? plan : plan with { Mp4Tags = tags };
    }

    /// <summary>"-metadata KEY=value" for the level's tags (an empty value removes a tag the source had).</summary>
    private static IEnumerable<string> LevelArgs(MusicLevel? level)
    {
        if (level is null) yield break;
        foreach (var (k, v) in level.Tags.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            yield return "-metadata";
            yield return k + "=" + v;
        }
    }

    /// <summary>
    /// "Copy" of a track cut from an image (CUE): what the cut track is written as. Lossless sources keep every sample:
    /// PCM stays PCM (WAV, or AIFF for big-endian), FLAC / WavPack / ALAC are written again in their own format (a cut
    /// falls inside a compressed frame, so the frames are rebuilt), formats FFmpeg cannot write (APE, TAK, OptimFROG…)
    /// become FLAC. Null for lossy sources, which are cut without re-encoding at the nearest frame.
    /// </summary>
    public static MusicFormat? CueCopyFormat(MusicSource src)
    {
        if (!src.IsLossless) return null;
        if (src.IsDsd) return MusicFormat.Flac;
        if (src.Codec.StartsWith("pcm_", StringComparison.Ordinal)) return src.Codec.EndsWith("be", StringComparison.Ordinal) ? MusicFormat.Aiff : MusicFormat.Wav;
        return src.Codec switch { "flac" => MusicFormat.Flac, "wavpack" => MusicFormat.WavPack, "alac" => MusicFormat.Alac, _ => MusicFormat.Flac };
    }

    private static MusicTrackPlan Plan(MusicSource src, MusicSettings s, string output, MusicEnvironment env, string? folderCover, bool exact,
        MusicLevel? level)
    {
        var info = MusicFormats.Of(s.Format);
        var notes = new List<string>();
        var warnings = new List<string>();
        var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", src.Path };

        if (s.Format == MusicFormat.Copy && src.Segment is { } seg)
        {
            if (CueCopyFormat(src) is { } as_)
            {
                var plan = Plan(src, s with { Format = as_, MaxSampleRate = 0, MaxBitDepth = 0, Channels = 0 }, output, env, folderCover, !src.IsDsd,
                    level is null ? null : level with { GainDb = 0 });
                var more = new List<string>();
                if (src.Codec is not ("flac" or "wavpack" or "alac") && !src.Codec.StartsWith("pcm_", StringComparison.Ordinal) && !src.IsDsd)
                    more.Add(L.T("{0} cannot be written by FFmpeg: the tracks are cut into FLAC, still lossless.", src.Codec.ToUpperInvariant()));
                return plan with { Notes = [.. more, .. plan.Notes] };
            }
            // lossy: cut without re-encoding, at the packet nearest the sheet's position
            int rateIn = Math.Max(1, src.SampleRate);
            args = ["-hide_banner", "-nostdin", "-v", "error", "-y", "-ss", Sec(seg.Start, rateIn)];
            if (seg.End is { } e) args.AddRange(["-to", Sec(e, rateIn)]);
            args.AddRange(["-i", src.Path]);
            bool pic = src.PictureIndex is not null && s.Cover != MusicCover.None;
            if (pic) args.AddRange(["-i", src.Path]);   // the cover read from the start (the cut input starts after it)
            args.AddRange(["-map", "0:" + src.AudioIndex.ToString(CultureInfo.InvariantCulture)]);
            if (pic) args.AddRange(["-map", "1:" + src.PictureIndex!.Value.ToString(CultureInfo.InvariantCulture), "-disposition:v:0", "attached_pic"]);
            args.AddRange(MetadataArgs(src, 0, -1));
            args.AddRange(LevelArgs(level));
            args.AddRange(["-c", "copy"]);
            notes.Add(L.T("A lossy image ({0}) cannot be cut to the sample without encoding it again: the tracks are cut at the nearest frame (a few hundredths of a second).", src.Codec.ToUpperInvariant()));
            return new MusicTrackPlan
            {
                Output = output, Args = args, Muxer = CopyMuxer(src, output), SampleRate = src.SampleRate, Bits = src.Bits, Channels = src.Channels, Notes = notes,
            };
        }

        if (s.Format == MusicFormat.Copy && src.IsDsd && Path.GetExtension(src.Path).ToLowerInvariant() is ".dsf" or ".dff")
        {
            // FFmpeg reads DSF and DFF but writes neither: the file itself is the copy
            notes.Add(L.T("DSD is kept as it is (DSF / DFF, the file copied byte for byte): its tags are not changed and no volume tags are written."));
            return new MusicTrackPlan
            {
                Output = output, Args = [], Muxer = "", CopyFile = true, SampleRate = src.SampleRate, Bits = 1, Channels = src.Channels, Notes = notes,
            };
        }

        if (s.Format == MusicFormat.Copy)
        {
            if (s.MaxSampleRate > 0 || s.MaxBitDepth > 0 || s.Channels > 0)
                notes.Add(L.T("Copy keeps the audio as it is: the sample rate, bit depth and channel limits are not applied."));
            args.AddRange(["-map", "0:" + src.AudioIndex.ToString(CultureInfo.InvariantCulture)]);
            if (src.PictureIndex is { } pi && s.Cover != MusicCover.None) args.AddRange(["-map", "0:" + pi.ToString(CultureInfo.InvariantCulture)]);
            args.AddRange(MetadataArgs(src, 0, -1));
            args.AddRange(LevelArgs(level));
            args.AddRange(["-c", "copy"]);
            return new MusicTrackPlan
            {
                Output = output, Args = args, Muxer = CopyMuxer(src, output), SampleRate = src.SampleRate, Bits = src.Bits,
                Channels = src.Channels, Notes = notes,
            };
        }

        // ---- what the output holds
        // DSD becomes PCM at 88.2 kHz (or 176.4, as set): its level is not changed (FFmpeg's decoder puts full
        // modulation at 0 dBFS, so the SACD's 0 dB reference, 50 % modulation, lands at −6 dBFS and the louder
        // peaks the format allows still fit); at rates above 100 kHz the Scarlet Book's 50 kHz low-pass is applied.
        int rate = TargetRate(src.IsDsd ? (s.DsdRate == 176400 ? 176400 : 88200) : src.SampleRate, s.MaxSampleRate, info.Rates);
        bool dsdLowPass = src.IsDsd && rate / 2 > DsdLowPassHz;
        if (src.IsDsd)
            notes.Add(dsdLowPass
                ? L.T("DSD is converted to PCM at {0} kHz with the 50 kHz low-pass of the SACD standard; its level is not changed (SACD's 0 dB is −6 dBFS).", Khz(rate))
                : L.T("DSD is converted to PCM at {0} kHz; its level is not changed (SACD's 0 dB is −6 dBFS).", Khz(rate)));
        int channels = s.Channels > 0 ? Math.Min(s.Channels, src.Channels) : src.Channels;
        if (channels > info.MaxChannels)
        {
            channels = 2;
            notes.Add(L.T("{0} holds at most {1} channels: the {2} channels are mixed down to stereo.", info.Name, info.MaxChannels, src.Channels));
        }
        else if (channels < src.Channels) notes.Add(L.T("{0} channels mixed down to {1}.", src.Channels, channels));
        int bits = 0;
        bool reduceBits = false;
        if (info.Lossless)
        {
            int srcBits = src.Bits switch { <= 0 => 16, <= 16 => 16, _ => 24 };
            bits = Math.Min(srcBits, info.MaxBits);
            if (s.MaxBitDepth is 16 or 24) bits = Math.Min(bits, s.MaxBitDepth);
            reduceBits = src.Bits > bits || src.IsFloat || src.IsDsd || !src.IsLossless;
            if (exact && src.Codec.StartsWith("pcm_", StringComparison.Ordinal)) { reduceBits = false; bits = src.Bits; }   // PCM kept as it is
            if (level is { GainDb: not 0 }) reduceBits = true;   // the volume changes every sample: dithered back to the output's bits
            if (reduceBits && src.Bits > bits && !src.IsDsd) notes.Add(L.T("{0}-bit lowered to {1}-bit with dither.", src.Bits, bits));
        }
        bool resample = rate != src.SampleRate;
        if (resample && !src.IsDsd) notes.Add(L.T("Resampled from {0} to {1} kHz{2}.", Khz(src.SampleRate), Khz(rate), env.Soxr ? " (SoX)" : ""));

        // ---- honest warnings (the autoencoder says what can't be gained)
        if (MusicAdvice.LossOf(src.Origin, s) is not MusicLoss.None and var loss) warnings.Add(MusicAdvice.Text(loss));

        // ---- codec decided first: AAC by qaac / fdkaac is made from a WAV pipe, then muxed with the tags and the cover
        string? external = null;
        AudioTrackPlan? externalPlan = null;
        if (s.Format == MusicFormat.Aac && env.Encoders.Best(AudioCodec.Aac) is AudioEncoderSet.Qaac or AudioEncoderSet.Fdkaac)
        {
            external = env.Encoders.Best(AudioCodec.Aac)!;
            externalPlan = new AudioTrackPlan { Encoder = external, Channels = channels, Kbps = ScaledKbps(s, channels) };
            notes.Add(L.T("AAC made by {0}.", external));
        }

        // ---- filters: resampling, dither, downmix
        var filterArgs = new List<string>();
        var filters = new List<string>();
        // a CUE track: exactly its samples of the image, decoded from the start (sample-exact, whatever the format)
        if (src.Segment is { } segment) filters.Add(segment.Filter);
        // loudness normalisation: the measured gain, before resampling and dither
        if (level is { GainDb: not 0 } lv)
        {
            filters.Add("volume=" + lv.GainDb.ToString("0.00", CultureInfo.InvariantCulture) + "dB");
            if (!(resample || reduceBits)) reduceBits = true;
        }
        if (resample || reduceBits)
        {
            var sb = new StringBuilder("aresample=").Append(rate.ToString(CultureInfo.InvariantCulture));
            if (env.Soxr) sb.Append(":resampler=soxr:precision=28");
            // the cutoff is a fraction of the output's Nyquist frequency (FFmpeg's resampler options)
            if (dsdLowPass) sb.Append(":cutoff=").Append((DsdLowPassHz / (rate / 2.0)).ToString("0.####", CultureInfo.InvariantCulture));
            if (info.Lossless && bits == 16) sb.Append(":osf=s16:dither_method=triangular");
            else if (info.Lossless) sb.Append(":osf=s32");
            filters.Add(sb.ToString());
        }
        if (filters.Count > 0) filterArgs.AddRange(["-af", string.Join(",", filters)]);
        if (channels != src.Channels) filterArgs.AddRange(["-ac", channels.ToString(CultureInfo.InvariantCulture)]);
        if (rate != src.SampleRate || src.IsDsd) filterArgs.AddRange(["-ar", rate.ToString(CultureInfo.InvariantCulture)]);

        List<string>? pre = null;
        int srcInput = 0;
        if (external is not null)
        {
            pre = ["-hide_banner", "-nostdin", "-v", "error", "-i", src.Path, "-map", "0:" + src.AudioIndex.ToString(CultureInfo.InvariantCulture), "-vn",
                .. filterArgs, "-c:a", "pcm_s16le", "-f", "wav", "-"];
            filterArgs.Clear();
            args = ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", ExternalAudioPlaceholder, "-i", src.Path];
            srcInput = 1;
        }

        // ---- inputs: the folder's cover for formats with attached pictures, when the track has none
        string? coverFile = null;
        bool wantPicture = s.Cover != MusicCover.None;
        if (wantPicture && info.Pictures && src.PictureIndex is null && s.Cover == MusicCover.Auto && folderCover is not null)
        {
            coverFile = folderCover;
            args.AddRange(["-i", folderCover]);
        }
        bool oggPicture = wantPicture && info.PictureTags && (src.PictureIndex is not null || (s.Cover == MusicCover.Auto && folderCover is not null));
        int pictureInput = -1;
        if (oggPicture)
        {
            pictureInput = args.Count(a => a == "-i");
            args.AddRange(["-f", "ffmetadata", "-i", PictureFilePlaceholder]);
        }
        if (wantPicture && !info.Pictures && !info.PictureTags && (src.PictureIndex is not null || folderCover is not null))
            notes.Add(L.T("{0} holds no cover art: the folder's picture is copied next to the tracks.", info.Name));

        // ---- streams and tags
        string srcIn = srcInput.ToString(CultureInfo.InvariantCulture);
        args.AddRange(["-map", external is not null ? "0:a:0" : srcIn + ":" + src.AudioIndex.ToString(CultureInfo.InvariantCulture)]);
        if (wantPicture && info.Pictures)
        {
            if (src.PictureIndex is { } pi) args.AddRange(["-map", srcIn + ":" + pi.ToString(CultureInfo.InvariantCulture)]);
            else if (coverFile is not null) args.AddRange(["-map", (srcInput + 1).ToString(CultureInfo.InvariantCulture) + ":0"]);
            if (src.PictureIndex is not null || coverFile is not null)
                args.AddRange([.. CoverCodecArgs(s.CoverMaxSize), "-disposition:v:0", "attached_pic"]);
        }
        args.AddRange(MetadataArgs(src, srcInput, pictureInput));
        args.AddRange(LevelArgs(level));
        args.AddRange(filterArgs);

        // ---- codec
        string muxer;
        switch (s.Format)
        {
            case MusicFormat.Flac:
                args.AddRange(["-c:a", "flac", "-compression_level", Math.Clamp(s.FlacLevel, 0, 12).ToString(CultureInfo.InvariantCulture)]);
                args.AddRange(bits == 16 ? ["-sample_fmt", "s16"] : ["-sample_fmt", "s32", "-bits_per_raw_sample", "24"]);
                muxer = "flac";
                break;
            case MusicFormat.Alac:
                args.AddRange(["-c:a", "alac"]);
                args.AddRange(bits == 16 ? ["-sample_fmt", "s16p"] : ["-sample_fmt", "s32p", "-bits_per_raw_sample", "24"]);
                muxer = "ipod";
                break;
            case MusicFormat.Wav:
                args.AddRange(["-c:a", exact && src.Codec.StartsWith("pcm_", StringComparison.Ordinal) ? src.Codec : bits == 16 ? "pcm_s16le" : "pcm_s24le", "-rf64", "auto"]);
                muxer = "wav";
                break;
            case MusicFormat.Aiff:
                args.AddRange(["-c:a", exact && src.Codec.StartsWith("pcm_", StringComparison.Ordinal) ? src.Codec : bits == 16 ? "pcm_s16be" : "pcm_s24be", "-write_id3v2", "1"]);
                muxer = "aiff";
                break;
            case MusicFormat.WavPack:
                args.AddRange(["-c:a", "wavpack"]);
                args.AddRange(bits == 16 ? ["-sample_fmt", "s16p"] : ["-sample_fmt", "s32p", "-bits_per_raw_sample", "24"]);
                muxer = "wv";
                break;
            case MusicFormat.Opus:
                args.AddRange(["-c:a", "libopus", "-b:a", ScaledKbps(s, channels).ToString(CultureInfo.InvariantCulture) + "k", "-vbr", "on"]);
                muxer = "opus";
                break;
            case MusicFormat.Vorbis:
                args.AddRange(["-c:a", "libvorbis", "-q:a", Math.Clamp(s.VorbisQuality, 0, 10).ToString("0.##", CultureInfo.InvariantCulture)]);
                muxer = "ogg";
                break;
            case MusicFormat.Mp3:
                args.AddRange(["-c:a", "libmp3lame"]);
                args.AddRange(s.Mp3Vbr is { } v ? ["-q:a", Math.Clamp(v, 0, 9).ToString(CultureInfo.InvariantCulture)]
                    : ["-b:a", ScaledKbps(s, channels).ToString(CultureInfo.InvariantCulture) + "k"]);
                // ID3v2.3: what car stereos and older players read; the LAME/Xing header keeps the gapless delay and padding.
                args.AddRange(["-id3v2_version", "3", "-write_xing", "1"]);
                muxer = "mp3";
                break;
            case MusicFormat.Aac:
                if (external is not null) args.AddRange(["-c:a", "copy"]);
                else args.AddRange(["-c:a", env.Encoders.Best(AudioCodec.Aac) ?? "aac", "-b:a", ScaledKbps(s, channels).ToString(CultureInfo.InvariantCulture) + "k"]);
                muxer = "ipod";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(s));
        }

        // Lossless and untouched: the decoded samples must be the source's, bit for bit.
        string? verify = info.Lossless && src.IsLossless && !resample && !reduceBits && channels == src.Channels && !src.IsDsd
            ? (bits <= 16 ? "s16le" : "s32le") : null;
        return new MusicTrackPlan
        {
            Output = output, Args = args, Muxer = muxer, ExternalEncoder = external, ExternalPlan = externalPlan, PreArgs = pre,
            SampleRate = rate, Bits = bits, Channels = channels, OggPicture = oggPicture, CoverFile = coverFile,
            VerifyAs = verify, Notes = notes, Warnings = warnings,
        };
    }

    /// <summary>
    /// The cover's codec: copied as it is, or — with a size limit — scaled down (never up, the aspect kept: FFmpeg's
    /// scale filter, force_original_aspect_ratio=decrease) and written as a baseline JPEG (FFmpeg's mjpeg encoder;
    /// full-range 4:2:0, what JPEG decoders of car stereos expect).
    /// </summary>
    public static string[] CoverCodecArgs(int maxSize) => maxSize <= 0 ? ["-c:v", "copy"] :
        ["-filter:v", CoverFilter(maxSize), "-c:v", "mjpeg", "-q:v", "2"];

    public static string CoverFilter(int maxSize)
    {
        var n = maxSize.ToString(CultureInfo.InvariantCulture);
        return $"scale=w='min(iw,{n})':h='min(ih,{n})':force_original_aspect_ratio=decrease,format=yuvj420p";
    }

    /// <summary>
    /// Tags: the file's (or, for Ogg sources, the audio track's) become the output's; the track's own are cleared so
    /// Ogg outputs do not get every comment twice. With an Ogg picture, the FFmetadata input gives the track its
    /// METADATA_BLOCK_PICTURE comment.
    /// </summary>
    private static IEnumerable<string> MetadataArgs(MusicSource src, int srcInput, int pictureInput)
    {
        var i = srcInput.ToString(CultureInfo.InvariantCulture);
        yield return "-map_metadata";
        if ((src.Segment?.Tags ?? (src.OwnTags ? src.Tags : null)) is { } tags)
        {
            // a CUE track: the sheet's tags (over the image's album-wide ones), not the image's chapters; a SACD
            // track: the disc's text as KnA reads it
            yield return "-1";
            yield return "-map_chapters";
            yield return "-1";
            foreach (var (k, v) in tags.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                yield return "-metadata";
                yield return k + "=" + v;
            }
        }
        else yield return src.StreamTags ? i + ":s:a:0" : i;
        yield return "-map_metadata:s:a:0";
        yield return pictureInput >= 0 ? pictureInput.ToString(CultureInfo.InvariantCulture) + ":g" : "-1";
    }

    /// <summary>Replaced by the runner with the FFmetadata file that carries the picture comment.</summary>
    public const string PictureFilePlaceholder = "{picture}";
    /// <summary>Replaced by the runner with the AAC file made by qaac / fdkaac.</summary>
    public const string ExternalAudioPlaceholder = "{aac}";

    private static string CopyMuxer(MusicSource src, string output) => Path.GetExtension(output).ToLowerInvariant() switch
    {
        ".flac" => "flac", ".m4a" or ".alac" => "ipod", ".mp3" => "mp3", ".opus" => "opus", ".ogg" or ".oga" => "ogg",
        ".wav" => "wav", ".aiff" or ".aif" => "aiff", ".wv" => "wv", ".mka" => "matroska", ".ape" => "ape", ".aac" => "adts",
        ".ac3" => "ac3", ".eac3" => "eac3", ".dts" => "dts", ".mp2" => "mp2", ".w64" => "w64", ".tta" => "tta", ".caf" => "caf",
        _ => "matroska",
    };

    private static string Sec(long sample, int rate) => ((double)sample / rate).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>The extension of the outputs (Copy keeps the source's; containers FFmpeg can't write become Matroska audio).</summary>
    public static string Extension(MusicSettings s, string source, MusicSource? src = null)
    {
        if (s.Format != MusicFormat.Copy) return MusicFormats.Of(s.Format).Extension;
        if (src?.Segment is not null && CueCopyFormat(src) is { } cut) return MusicFormats.Of(cut).Extension;
        var e = Path.GetExtension(src?.Path ?? source).ToLowerInvariant();
        return e is ".tak" or ".ofr" or ".wma" or ".mpc" or ".shn" or ".spx" or ".rf64" or ".aifc" ? ".mka" : e;
    }

    /// <summary>
    /// The output sample rate: the source's when the format and the limit allow it, otherwise the highest allowed rate
    /// of the same family (44.1 kHz multiples stay 44.1 kHz multiples, e.g. 88.2 → 44.1, 96 → 48).
    /// </summary>
    public static int TargetRate(int source, int max, IReadOnlyList<int>? allowed)
    {
        int cap = max > 0 ? max : int.MaxValue;
        if (source <= cap && (allowed is null || allowed.Contains(source))) return source;
        bool family441 = source % 11025 == 0;
        int[] standard = [384000, 352800, 192000, 176400, 96000, 88200, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000];
        var candidates = (allowed ?? standard).Where(r => r <= cap && r <= source).OrderByDescending(r => r).ToList();
        if (candidates.Count == 0) candidates = (allowed ?? standard).Where(r => r <= cap).OrderByDescending(r => r).ToList();
        if (candidates.Count == 0) return (allowed ?? standard).Min();
        // the highest rate allowed; one of the source's family instead when it is nearly as high (88.2 → 44.1, not 48)
        int best = candidates[0];
        if (best % 11025 == 0 != family441 && candidates.FirstOrDefault(r => r % 11025 == 0 == family441) is var same and > 0 && same >= best * 0.9)
            return same;
        return best;
    }

    /// <summary>
    /// The upper edge of SACD's band: the Scarlet Book asks players for a low-pass at 50 kHz at most, falling at least
    /// 30 dB per octave (quoted by HydrogenAudio's SACD article); FFmpeg's DSD decoder does not apply it.
    /// </summary>
    public const double DsdLowPassHz = 50000;

    private static string Khz(int hz) => (hz / 1000.0).ToString("0.#", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- names and folders

    /// <summary>
    /// The folder the album is written to: the chosen output folder (or <paramref name="outputDirectory"/> of the
    /// settings) / "Album"; next to the source, "Album [FLAC]". With a name template, the template makes the folders.
    /// </summary>
    public static string OutputRoot(MusicJob job, string? outputDirectory)
    {
        var s = job.Settings;
        // written back only: converted in KnA's own folder of the job, then moved next to the originals
        if (job.Subsonic is { Delivery: SubsonicDelivery.WriteBack })
            return Path.Combine(Path.GetDirectoryName(job.Root) ?? job.Root, "out", Path.GetFileName(job.Root.TrimEnd(Path.DirectorySeparatorChar, '/')));
        // for a desktop app in client mode: with a name template too, one folder of its own is what goes home
        if (job.Subsonic is { ClientFolder: { Length: > 0 } client })
        {
            var album = Path.GetFileName(job.Root.TrimEnd(Path.DirectorySeparatorChar, '/'));
            return Path.Combine(client, string.IsNullOrWhiteSpace(s.NameTemplate) ? album : $"{album} [{MusicFormats.Name(s.Format)}]");
        }
        var baseDir = !string.IsNullOrWhiteSpace(s.OutputFolder) ? s.OutputFolder!
            : !string.IsNullOrWhiteSpace(outputDirectory) ? outputDirectory!
            : job.Subsonic is not null ? SubsonicImport.DefaultOutput   // next to the source would be KnA's own download folder
            : Path.GetDirectoryName(job.Root) ?? job.Root;
        if (!string.IsNullOrWhiteSpace(s.NameTemplate)) return baseDir;
        var name = Path.GetFileName(job.Root.TrimEnd(Path.DirectorySeparatorChar, '/'));
        if (File.Exists(job.Root)) name = Path.GetFileNameWithoutExtension(name);   // a disc image: "Album.iso" → "Album [FLAC]"
        bool besideSource = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) ==
                            Path.GetFullPath(Path.GetDirectoryName(job.Root) ?? job.Root).TrimEnd(Path.DirectorySeparatorChar);
        return Path.Combine(baseDir, besideSource ? $"{name} [{MusicFormats.Name(s.Format)}]" : name);
    }

    /// <summary>Where a track goes: its path below the album folder, or the name template filled with its tags.</summary>
    public static string OutputPath(MusicTrack track, MusicSource? src, MusicSettings s, string outputRoot, bool multiDisc)
    {
        var ext = Extension(s, track.Source, src);
        if (string.IsNullOrWhiteSpace(s.NameTemplate) || src is null)
        {
            var rel = track.Relative;
            var dir = Path.GetDirectoryName(rel);
            var file = Path.GetFileNameWithoutExtension(rel) + ext;
            return Path.Combine(outputRoot, string.IsNullOrEmpty(dir) ? file : Path.Combine(dir, file));
        }
        var parts = Expand(s.NameTemplate!, src, multiDisc).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Select(SafeComponent).Where(p => p.Length > 0).ToList();
        if (parts.Count == 0) parts.Add(SafeComponent(Path.GetFileNameWithoutExtension(track.Source)));
        parts[^1] += ext;
        return Path.Combine([outputRoot, .. parts]);
    }

    /// <summary>{albumartist} {artist} {album} {year} {disc} {track} {title} {genre} filled from the tags.</summary>
    public static string Expand(string template, MusicSource src, bool multiDisc)
    {
        var (track, _) = Number(src.Tag("track", "tracknumber"));
        var (disc, discs) = Number(src.Tag("disc", "discnumber"));
        if (discs is null && src.Tag("totaldiscs", "disctotal") is { } td && int.TryParse(td, out var tdn)) discs = tdn;
        bool showDisc = multiDisc || discs > 1;
        var artist = src.Tag("artist") ?? L.T("Unknown artist");
        var date = src.Tag("date", "year", "originaldate") ?? "";
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["albumartist"] = src.Tag("album_artist", "albumartist", "album artist") ?? artist,
            ["artist"] = artist,
            ["album"] = src.Tag("album") ?? L.T("Unknown album"),
            ["year"] = date.Length >= 4 ? date[..4] : date,
            ["disc"] = showDisc && disc is { } d ? d.ToString(CultureInfo.InvariantCulture) + "-" : "",
            ["track"] = track is { } t ? t.ToString("00", CultureInfo.InvariantCulture) : "",
            ["title"] = src.Tag("title") ?? Path.GetFileNameWithoutExtension(src.Path),
            ["genre"] = src.Tag("genre") ?? "",
        };
        var sb = new StringBuilder();
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '{' && template.IndexOf('}', i) is var j and > 0 && values.TryGetValue(template[(i + 1)..j], out var v))
            {
                // a value never makes folders of its own ("AC/DC")
                sb.Append(v.Replace('/', '-').Replace('\\', '-'));
                i = j;
            }
            else sb.Append(template[i]);
        }
        return sb.ToString();
    }

    /// <summary>"3/12" → (3, 12).</summary>
    public static (int? Number, int? Total) Number(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return (null, null);
        var p = tag.Split('/');
        int? n = int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var a) ? a : null;
        int? t = p.Length > 1 && int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : null;
        return (n, t);
    }

    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// <summary>
    /// A file or folder name valid on every file system KnA writes to, FAT32 / exFAT USB sticks included: no reserved
    /// characters or names, no trailing dots or spaces, at most 120 characters (paths stay short).
    /// </summary>
    public static string SafeComponent(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormC))
            sb.Append(c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '-' : c);
        var s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length > 120) s = s[..120].TrimEnd('.', ' ');
        if (Reserved.Contains(s.Split('.')[0], StringComparer.OrdinalIgnoreCase)) s = "_" + s;
        return s;
    }
}
