using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Music;

namespace KnA.Core.Settings;

/// <summary>What was changed in the side column: the settings by tab ("video", "quality"…), and a line that says it all.</summary>
public sealed record ChangedSettings(IReadOnlyDictionary<string, IReadOnlyList<string>> Tabs, string? Note)
{
    public static readonly ChangedSettings None = new(new Dictionary<string, IReadOnlyList<string>>(), null);
    public IReadOnlyList<string> On(string tab) => Tabs.GetValueOrDefault(tab) ?? [];
}

/// <summary>
/// The side column of the main window, for the desktop and the web page alike: the sentence that says what will come out,
/// and what differs from the starting point. The starting point is the preset picked last, or the person's own default
/// settings when none was picked: who touched nothing never sees a mark, whatever their defaults are.
/// </summary>
public static class SettingsOverview
{
    /// <summary>"What comes out: H.265 / HEVC 10-bit on the CPU, MKV, up to 1080p, quality: normal. Audio: … Subtitles: …"</summary>
    public static string Sentence(JobSettings s)
    {
        var p = s.ProfileDefinition;
        var text = new List<string>();
        // Smaller videos keep their size, unless one of the enlarging methods was chosen.
        string resolution = s.Resolution <= 0 ? L.T("original resolution") : s.Upscale.Method == UpscaleMethod.Standard
            ? L.T("up to {0}p", s.Resolution) : L.T("{0}p (smaller videos are enlarged)", s.Resolution);
        if (p.EncodesVideo)
        {
            var parts = new List<string>
            {
                s.EffectiveCodec.Display() + (s.EffectiveTenBit && !s.EffectiveCodec.IsProfessional() ? " 10-bit" : "") + " "
                    + (s.EffectiveBackend == EncoderBackend.Software ? L.T("on the CPU") : L.T("on the GPU ({0})", s.EffectiveBackend.Display())),
                s.EffectiveContainer.ToUpperInvariant(),
                resolution,
            };
            if (p.UsesQuality)
                parts.Add(s.Encoder.RateControl switch
                {
                    RateControl.Quality => L.T("constant quality {0}", Number(s.Encoder.QualityValue)),
                    RateControl.Bitrate => L.T("{0} kb/s on average", s.Encoder.BitrateKbps ?? 0),
                    RateControl.TargetSize => L.T("at most {0} MB", Number(s.Encoder.TargetSizeMB)),
                    _ => L.T("quality: {0}", s.Quality.Display().ToLowerInvariant()),
                });
            if (s.Hdr == HdrMode.ToneMapSdr) parts.Add(L.T("HDR converted to SDR"));
            if (!Same(s.VideoFilters, new()) || s.Frameserver.Kind != KnA.Core.Media.FrameserverKind.None) parts.Add(L.T("with filters"));
            text.Add(L.T("What comes out: {0}.", string.Join(", ", parts)));
        }
        else if (p.IsImages)
            text.Add(L.T("What comes out: {0}.", string.Join(", ", L.T("{0} images", s.Images.Format.ToString().ToUpperInvariant()), s.Images.Mode switch
            {
                ImageMode.Interval => L.T("one every {0} s", Number(s.Images.IntervalSeconds)),
                ImageMode.Count => L.T("{0} over the whole video", s.Images.Count),
                var m => m.Display().ToLowerInvariant(),
            }, resolution)));
        else text.Add(p.Description);
        if (p.UsesAudio && (p.EncodesVideo || s.AudioCodec != AudioCodec.Auto)) text.Add(L.T("Audio: {0}", PresetWizard.AudioText(s)) + ".");
        if (p.UsesSubtitleMode) text.Add(L.T("Subtitles: {0}", s.Subtitles.Display()) + ".");
        return string.Join(" ", text);

        static string Number(double? v) => v?.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) ?? "?";
    }

    /// <summary>
    /// What differs from the starting point, among what the profile in use has. Values that change nothing (the segments'
    /// length with the segments off, the quality level under a bitrate set by hand) are not a difference.
    /// </summary>
    public static ChangedSettings Compare(JobSettings now, JobSettings start, string? preset)
    {
        var p = now.ProfileDefinition;
        bool sameProfile = now.Profile == start.Profile;
        List<string> video = [], quality = [], tracks = [], other = [];
        void Mark(List<string> tab, bool different, string label) { if (different && !tab.Contains(L.T(label))) tab.Add(L.T(label)); }

        Mark(video, !sameProfile, "Profile");
        if (p.EncodesVideo || p.Kind == ProfileKind.RemuxMp4)
            Mark(video, p.AllowsHardware && now.Backend != start.Backend && now.EffectiveBackend != start.EffectiveBackend, "Encoder");
        if (p.EncodesVideo)
        {
            Mark(video, p.AllowsCodecChoice && now.EffectiveCodec != start.EffectiveCodec, "Video codec");
            Mark(video, now.TenBit != start.TenBit && now.EffectiveTenBit != start.EffectiveTenBit, "10-bit output");
            Mark(video, p.Kind == ProfileKind.Professional && !Same(now.Pro, start.Pro), "Codec options");
            Mark(video, !Same(WithoutRate(now.Encoder), WithoutRate(start.Encoder)), "Encoder options");
            Mark(other, now.Chunks.Enabled != start.Chunks.Enabled || (now.Chunks.Enabled && !Same(now.Chunks, start.Chunks)), "Segmented encoding");
        }
        if (p.UsesVideoFilters)
        {
            Mark(video, now.Hdr != start.Hdr || (now.Hdr != HdrMode.Preserve && (now.ToneMap != start.ToneMap || now.ToneMapDynamic != start.ToneMapDynamic)), "HDR");
            Mark(video, !Same(now.VideoFilters, start.VideoFilters) || !Same(now.Frameserver, start.Frameserver), "Filters");
        }
        if (p.IsImages) Mark(video, !Same(now.Images, start.Images), "Image format");
        // Another profile brings its own container: only one picked by hand is a choice.
        if (p.EncodesVideo || p.IsRemux) Mark(video, sameProfile ? now.Container != start.Container && now.EffectiveContainer != start.EffectiveContainer : now.Container is not null, "Container");

        if (p.UsesResolution)
        {
            Mark(quality, now.Resolution != start.Resolution, "Resolution");
            if (p.UsesVideoFilters) Mark(quality, !Same(Enlarging(now.Upscale), Enlarging(start.Upscale)), "Upscaling / AI");
        }
        if (p.UsesQuality)
            Mark(quality, !Same(Rate(now.Encoder), Rate(start.Encoder)) || (now.Encoder.RateControl == RateControl.Auto && now.Quality != start.Quality), "Quality");

        if (p.UsesAudio)
        {
            Mark(tracks, now.AudioCodec != start.AudioCodec, "Audio");
            Mark(tracks, now.AudioBitrate != start.AudioBitrate && !Lossless(now.AudioCodec), "Bitrate (kb/s)");
            Mark(tracks, !Same(now.AudioFilters, start.AudioFilters), "Audio filters");
            Mark(tracks, !Same(AudioArguments(now), AudioArguments(start)), "Audio options");
        }
        if (p.UsesSubtitleMode)
        {
            Mark(tracks, now.Subtitles != start.Subtitles || (now.Subtitles == SubtitleMode.Hardsub && now.UseSidecarSubtitles != start.UseSidecarSubtitles)
                || (now.Subtitles == SubtitleMode.Softsub && now.OcrPictureSubtitles != start.OcrPictureSubtitles), "Subtitles");
            Mark(tracks, !Same(now.Arguments.Subtitles, start.Arguments.Subtitles), "Subtitle options");
        }
        if (p.UsesTrackPlan) Mark(tracks, !Same(now.TrackRules, start.TrackRules), "Track selection");
        if (p.IsDemux) Mark(other, !Same(now.Demux, start.Demux), "What is extracted");
        if (!p.IsImages && !p.IsKeyframes) Mark(other, !Same(now.Arguments.Muxer, start.Arguments.Muxer), "Container parameters");

        // A profile without that tab (remuxes have no "Other") says it on the first one: nothing differs unseen.
        if (!p.EncodesVideo && !p.IsDemux) { video.AddRange(other); other.Clear(); }
        if (!p.UsesSubtitleMode && !p.UsesAudio) { video.AddRange(tracks); tracks.Clear(); }
        return Result([("video", video), ("quality", quality), ("tracks", tracks), ("other", other)],
            list => preset is null ? L.T("Changed from your default settings: {0}.", list) : L.T("Changed from the preset “{0}”: {1}.", preset, list));
    }

    /// <summary>Quick mode: the limits that are not the destination's own, and the music's destination when it is not KnA's usual one.</summary>
    public static ChangedSettings Compare(QuickChoice choice, MusicSettings music, IReadOnlyList<MusicDestination> destinations)
    {
        var d = QuickMode.Find(choice.Destination);
        List<string> limit = [], audio = [];
        if (choice.Limit is not null && d.Limits.FindIndex(l => l.Id == choice.Limit) > 0) limit.Add(L.T("Account or way of sending"));
        if (choice.MaxSizeMb is > 0) limit.Add(L.T("Maximum size"));
        if (!choice.Split && QuickMode.CanSplit(d, choice)) limit.Add(L.T("Cut into parts"));
        if (MusicPresets.Match(destinations, music) is { } m && m.Id != MusicPresets.Match(destinations, new MusicSettings())?.Id) audio.Add(L.T("Music"));
        return Result([("limit", limit), ("music", audio)], list => L.T("Different from the usual: {0}.", list));
    }

    /// <summary>"What comes out: MP3 V0, up to 48 kHz, stereo. Volume: every album to −18 LUFS. Goes into /music."</summary>
    public static string Sentence(MusicSettings settings)
    {
        var s = settings.Effective;
        bool copy = s.Format == MusicFormat.Copy;
        var parts = new List<string> { copy ? L.T("the audio as it is, not encoded again") : s.FormatLabel };
        if (!copy)
        {
            bool bits = MusicFormats.Of(s.Format).Lossless;
            if (s.Format == MusicFormat.Opus) parts.Add("48 kHz");
            else if (s.MaxSampleRate > 0) parts.Add(L.T("up to {0} kHz", (s.MaxSampleRate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)));
            if (bits && s.MaxBitDepth > 0) parts.Add(L.T("up to {0}-bit", s.MaxBitDepth));
            if (s.Format != MusicFormat.Opus && s.MaxSampleRate == 0 && s.MaxBitDepth == 0) parts.Add(L.T(bits ? "sample rate and bit depth as the source" : "sample rate as the source"));
            if (s.Channels > 0) parts.Add(L.T(s.Channels == 1 ? "Mono" : "Stereo").ToLowerInvariant());
        }
        if (s.Cover == MusicCover.None) parts.Add(L.T("no cover"));
        var text = new List<string> { L.T("What comes out: {0}.", string.Join(", ", parts)) };
        if (s.Normalize != MusicNormalize.Off)
            text.Add(L.T(s.Normalize == MusicNormalize.Track ? "Volume: every track to {0} LUFS." : "Volume: every album to {0} LUFS.", s.TargetLufs.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)));
        if (s.ReplayGain != MusicGain.Keep) text.Add(L.T(s.ReplayGain == MusicGain.Compute ? "ReplayGain computed." : "Volume tags removed."));
        if (s.Foobar2000Dsp is { Length: > 0 } dsp) text.Add(L.T("Through foobar2000's DSP: {0}.", dsp));
        if (s.AutoTag) text.Add(L.T("Tags fixed from MusicBrainz when the match is sure."));
        if (s.OutputFolder is { Length: > 0 } folder) text.Add(L.T("Goes into {0}.", folder));
        return string.Join(" ", text);
    }

    /// <summary>The music's side column (tabs "format", "sound", "tags", "folders"): what differs from the preset or the defaults.</summary>
    public static ChangedSettings Compare(MusicSettings now, MusicSettings start, string? preset)
    {
        var (n, s) = (now.Effective, start.Effective);
        List<string> format = [], sound = [], tags = [], folders = [];
        void Mark(List<string> tab, bool different, string label) { if (different) tab.Add(L.T(label)); }

        Mark(format, n.Format != s.Format, "Format");
        // Another format brings its own quality and limits: only a value changed by hand is a choice.
        Mark(format, n.Format == s.Format && n.FormatLabel != s.FormatLabel, "Quality");
        Mark(format, n.MaxSampleRate != s.MaxSampleRate && now.MaxSampleRate != start.MaxSampleRate, "Highest sample rate");
        Mark(format, n.MaxBitDepth != s.MaxBitDepth && now.MaxBitDepth != start.MaxBitDepth, "Highest bit depth");
        Mark(format, n.Channels != s.Channels && now.Channels != start.Channels, "Channels");
        Mark(format, n.Verify != s.Verify && now.Verify != start.Verify, "Check lossless outputs sample by sample");
        Mark(sound, n.Normalize != s.Normalize && now.Normalize != start.Normalize, "Normalise the volume");
        Mark(sound, n.Normalize == s.Normalize && n.TargetLufs != s.TargetLufs, "Target loudness");
        Mark(sound, n.ReplayGain != s.ReplayGain, "Volume tags (ReplayGain)");
        Mark(sound, n.SacdArea != s.SacdArea, "SACD discs");
        Mark(sound, n.DsdRate != s.DsdRate && now.DsdRate != start.DsdRate, "DSD (SACD, DSF, DFF) as PCM");
        Mark(sound, (n.Foobar2000Dsp ?? "") != (s.Foobar2000Dsp ?? ""), "foobar2000 DSP on the way");
        Mark(tags, n.Cover != s.Cover, "Cover art");
        Mark(tags, n.Cover == s.Cover && n.CoverMaxSize != s.CoverMaxSize, "Largest cover size");
        Mark(tags, n.AutoTag != s.AutoTag, "Fix the tags from MusicBrainz when the match is sure");
        Mark(folders, (n.NameTemplate ?? "") != (s.NameTemplate ?? ""), "Names and folders");
        Mark(folders, (n.OutputFolder ?? "") != (s.OutputFolder ?? ""), "Output folder");
        Mark(folders, n.Overwrite != s.Overwrite, "Replace files that are already there");
        return Result([("format", format), ("sound", sound), ("tags", tags), ("folders", folders)],
            list => preset is null ? L.T("Changed from your default settings: {0}.", list) : L.T("Changed from the preset “{0}”: {1}.", preset, list));
    }

    private static ChangedSettings Result(IEnumerable<(string Tab, List<string> Labels)> tabs, Func<string, string> note)
    {
        var changed = tabs.Where(t => t.Labels.Count > 0).ToList();
        if (changed.Count == 0) return ChangedSettings.None;
        return new(changed.ToDictionary(t => t.Tab, t => (IReadOnlyList<string>)t.Labels), note(string.Join(", ", changed.SelectMany(t => t.Labels))));
    }

    private static EncoderOverrides Rate(EncoderOverrides e) => e.RateControl switch
    {
        RateControl.Quality => new() { RateControl = e.RateControl, QualityValue = e.QualityValue },
        RateControl.Bitrate => new() { RateControl = e.RateControl, BitrateKbps = e.BitrateKbps, MaxBitrateKbps = e.MaxBitrateKbps },
        RateControl.TargetSize => new() { RateControl = e.RateControl, TargetSizeMB = e.TargetSizeMB },
        _ => new(),
    };

    private static EncoderOverrides WithoutRate(EncoderOverrides e) =>
        e with { RateControl = RateControl.Auto, QualityValue = null, BitrateKbps = null, MaxBitrateKbps = null, TargetSizeMB = null };

    private static UpscaleSettings Enlarging(UpscaleSettings u) => u.Method switch
    {
        UpscaleMethod.Standard => new(),
        UpscaleMethod.Anime4K => u with { Model = u.Model ?? "A" },
        UpscaleMethod.Neural => u with { Model = u.Model ?? Ai.UpscaleModels.All[0].Id },
        _ => u with { Model = null },
    };

    private static ToolArguments AudioArguments(JobSettings s) => s.Arguments with { Subtitles = null, Muxer = null };

    private static bool Lossless(AudioCodec a) => a is AudioCodec.Copy or AudioCodec.Flac or AudioCodec.Alac or AudioCodec.WavPack or AudioCodec.TrueHd
        or AudioCodec.Pcm16 or AudioCodec.Pcm24 or AudioCodec.Pcm32Float;

    /// <summary>By content: two records with equal lists inside are not equal for C#.</summary>
    private static bool Same<T>(T a, T b) => Text(a) == Text(b);
    private static string Text<T>(T v) => v is null or "" ? "" : JsonSerializer.Serialize(v, SettingsStore.Json);
}
