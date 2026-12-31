using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Ocr;
using KnA.Core.Processing;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>
/// The check's whole jobs ("flows"): a small film like the real ones (two audio tracks, text and picture subtitles, a font of
/// its own, chapters) goes through what people do with KnA, and each result is opened again and compared with the source.
/// </summary>
public sealed partial class HardwareCheck
{
    /// <summary>The film: length, chapters, and where its subtitles are (the text ones and the picture ones share the times).</summary>
    private const int FlowSeconds = 8, FlowFrames = FlowSeconds * Rate;
    private const double SubtitleAt = 2, SilenceAt = 4;
    private static readonly ChapterMark[] FlowChapters = [new(0, "Opening"), new(3, "Middle"), new(6, "Ending")];
    private const string FontFile = "KnACheck.ttf";
    /// <summary>The size limit given to the destinations that have one, MB: theirs never bites on a film of seconds.</summary>
    private const double FlowSizeMb = 3;
    /// <summary>Length of the pieces while an encode is stopped and continued: a minute, as usual, would take minutes.</summary>
    private const double FlowPieceSeconds = 2;

    private static byte[] Asset(string name)
    {
        using var s = typeof(HardwareCheck).Assembly.GetManifestResourceStream("KnA.Core.Check." + name) ?? throw new InvalidOperationException(name + " is missing from the build.");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>The whole jobs alone, on the processor, with one of quick mode's destinations (tests).</summary>
    internal async Task RunFlowsAsync(string destination, CancellationToken ct = default)
    {
        _destination = destination;
        await _queue.DetectHardwareAsync(null, ct);
        await FlowChecksAsync(_queue.Tools!, EncoderBackend.Software, EncoderBackend.Software, _queue.Settings.Capabilities!, sdr: null, full: false, ct);
    }

    /// <summary>The videos of every kind alone, on the processor (tests).</summary>
    internal async Task RunSourcesAsync(CancellationToken ct = default)
    {
        await _queue.DetectHardwareAsync(null, ct);
        await SourceChecksAsync(_queue.Tools!, [EncoderBackend.Software], _queue.Settings.Capabilities!, ct);
    }

    private string? _destination;

    private static CheckTag FlowTag => new(CheckTopic.Flows);

    private async Task FlowChecksAsync(FfmpegTools t, EncoderBackend b, EncoderBackend? only, FfmpegCapabilities caps, string? sdr, bool full, CancellationToken ct)
    {
        var area = L.T("Whole jobs");
        await MusicChecksAsync(t, area, ct);
        MediaInfo? film = null;
        await StepAsync(L.T("Test clips"), L.T("A film with tracks, subtitles, a font and chapters"), async () =>
        {
            var path = await FlowClipAsync(t, ct);
            var m = await new MediaProber(t.Ffprobe).ProbeAsync(path, ct);
            // The sample itself first: what it does not have must not be blamed on KnA.
            var wrong = new List<string>();
            CompareChapters(wrong, m);
            if (m is not { Audio.Count: 2, Subtitles.Count: 2, Attachments.Count: 1 }) wrong.Add(L.T("missing: {0}", L.T("audio") + " / " + L.T("subtitles") + " / " + L.T("fonts")));
            if (wrong.Count == 0) film = m;
            return Outcome(wrong, Describe(m));
        }, ct, FlowTag);
        if (film is null) return;

        await QuickChecksAsync(t, area, only, caps, film, full, ct);
        await RemuxChecksAsync(t, area, film, ct);
        await DemuxCheckAsync(t, area, film, ct);
        await SubtitleChecksAsync(t, area, b, film, ct);
        await VapourSynthCheckAsync(t, area, b, film, ct);
        await WatchCheckAsync(t, area, b, film, ct);
        if (sdr is not null) await ContinueCheckAsync(t, area, b, caps, sdr, ct);
    }

    // ---------------------------------------------------------------- the film

    /// <summary>
    /// Moving detail with a plain dark band at the bottom, where the subtitles go: burned text is the only white there. The text
    /// is drawn with the attached font, which has a full block for every letter (build/make-check-assets.py).
    /// </summary>
    private async Task<string> FlowClipAsync(FfmpegTools t, CancellationToken ct)
    {
        var folder = Path.Combine(_dir, "film");
        Directory.CreateDirectory(folder);
        string font = Path.Combine(folder, FontFile), sup = Path.Combine(folder, "pictures.sup"), ass = Path.Combine(folder, "text.ass");
        await File.WriteAllBytesAsync(font, Asset(FontFile), ct);
        await File.WriteAllBytesAsync(sup, Asset("check.sup"), ct);
        await File.WriteAllTextAsync(ass, """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 1920
            PlayResY: 1080

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,KnA Check,96,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,10,10,60,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,FIRST LINE
            Dialogue: 0,0:00:05.00,0:00:07.00,Default,,0,0,0,,SECOND LINE

            """, ct);
        var chapters = Chapters.Write(Path.Combine(folder, "chapters.txt"), FlowChapters, FlowSeconds);
        var path = Path.Combine(_dir, "film.mkv");
        // -copyts: the subtitles start after the film, FFmpeg would move them to its beginning.
        await FfmpegAsync(t, ["-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate={Rate}:duration={FlowSeconds}",
            "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={FlowSeconds}", "-f", "lavfi", "-i", $"sine=frequency=880:sample_rate=48000:duration={FlowSeconds}",
            "-i", ass, "-i", sup, "-f", "ffmetadata", "-i", chapters, "-copyts",
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-map", "4:s", "-map_chapters", "5",
            "-vf", "drawbox=x=0:y=810:w=1920:h=270:color=0x203040:t=fill,noise=alls=3:allf=t,format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-g", "24",
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709",
            "-c:a:0", "ac3", "-ac:a:0", "6", "-b:a:0", "448k", "-c:a:1", "aac", "-ac:a:1", "2", "-b:a:1", "160k", "-c:s", "copy",
            "-metadata:s:a:0", "language=ita", "-metadata:s:a:0", "title=Italiano 5.1", "-metadata:s:a:1", "language=eng", "-metadata:s:a:1", "title=English",
            "-metadata:s:s:0", "language=ita", "-metadata:s:s:0", "title=Testo", "-metadata:s:s:1", "language=eng", "-metadata:s:s:1", "title=Pictures",
            "-disposition:a:0", "default", "-disposition:a:1", "0", "-disposition:s:0", "default", "-disposition:s:1", "0",
            "-attach", font, "-metadata:s:t:0", "mimetype=font/ttf", "-metadata:s:t:0", "filename=" + FontFile, path], ct);
        return path;
    }

    // ---------------------------------------------------------------- what a result is compared with

    private static string Describe(MediaInfo m) => string.Join(", ", m.AllStreams.Select(s => s is AttachmentStream a ? a.FileName : s.CodecName)) + $", {m.ChapterCount} " + L.T("chapters");

    /// <summary>The tracks of a kind as the person sees them in a player: which, in which order, with which name.</summary>
    private static string Names(IEnumerable<StreamBase> tracks, bool codec = false) =>
        string.Join(", ", tracks.Select(s => $"{s.Language} \"{s.Title}\"{(s.IsDefault ? "*" : "")}{(codec ? " " + s.CodecName : "")}"));

    private static void CompareTracks(List<string> wrong, MediaInfo film, MediaInfo result, bool codecs)
    {
        void Same(string what, string want, string got) { if (want != got) wrong.Add($"{what}: {(got.Length > 0 ? got : "–")} ≠ {want}"); }
        Same(L.T("audio"), Names(film.Audio, codecs), Names(result.Audio, codecs));
        Same(L.T("subtitles"), Names(film.Subtitles, codecs), Names(result.Subtitles, codecs));
        Same(L.T("fonts"), string.Join(", ", film.Attachments.Select(a => a.FileName)), string.Join(", ", result.Attachments.Select(a => a.FileName)));
    }

    private static void CompareChapters(List<string> wrong, MediaInfo result, double cut = 0)
    {
        var want = FlowChapters.Select(c => (Start: Math.Max(0, c.Start - cut), c.Title)).ToList();
        if (result.Chapters.Count != want.Count || result.Chapters.Zip(want).Any(x => Math.Abs(x.First.Start - x.Second.Start) > 0.1 || x.First.Title != x.Second.Title))
            wrong.Add($"{L.T("chapters")}: {string.Join(", ", result.Chapters.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Start:0.##} {c.Title}")))}");
    }

    private static (CheckState, string) Outcome(List<string> wrong, string text) =>
        wrong.Count == 0 ? (CheckState.Ok, text) : (CheckState.Failed, text + " — " + string.Join("; ", wrong));

    /// <summary>One fingerprint per stream of the given kinds, of its data as it is stored (nothing decoded).</summary>
    private async Task<string> CopiedDataAsync(FfmpegTools t, string file, string map, CancellationToken ct) =>
        DataHashes(await OutputAsync(t, ["-i", file, "-map", map, "-c", "copy", "-f", "streamhash", "-hash", "md5", "-"], ct));

    /// <summary>
    /// The first hash of each line: newer FFmpegs add a header with the time base and the hash of the side data (a bitrate
    /// note of the MP4), which belong to the container and not to the data.
    /// </summary>
    internal static string DataHashes(string streamhash) => string.Join('\n', streamhash.Split('\n').Where(l => !l.StartsWith('#'))
        .Select(l => Md5().Match(l).Value).Where(h => h.Length > 0));

    [GeneratedRegex("[0-9a-f]{32}")] private static partial Regex Md5();

    private async Task<string> OutputAsync(FfmpegTools t, IReadOnlyList<string> args, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(t.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", .. args], workingDirectory: _dir, timeout: TimeSpan.FromMinutes(5), ct: ct);
        return r.ExitCode == 0 ? r.StdOut : throw new InvalidOperationException("ffmpeg: " + r.StdErr.Trim());
    }

    /// <summary>The white in the dark band at the bottom: how many pixels (of a 1080p picture) and how much of their rectangle they fill.</summary>
    private async Task<(double Pixels, double Fill)> WhiteAsync(FfmpegTools t, MediaInfo result, double at, CancellationToken ct)
    {
        var v = result.PrimaryVideo!;
        int width = v.Width, height = v.Height / 5;
        var raw = Path.Combine(_dir, "band.gray");
        await FfmpegAsync(t, ["-ss", at.ToString(CultureInfo.InvariantCulture), "-i", result.Path, "-map", "0:v:0", "-frames:v", "1",
            "-vf", $"crop={width}:{height}:0:{v.Height - height}:exact=1,format=gray", "-f", "rawvideo", raw], ct);
        return White(await File.ReadAllBytesAsync(raw, ct), width, 1080.0 / v.Height);
    }

    internal static (double Pixels, double Fill) White(byte[] gray, int width, double scale = 1)
    {
        int count = 0, left = int.MaxValue, right = -1, top = int.MaxValue, bottom = -1;
        for (int i = 0; i < gray.Length; i++)
        {
            if (gray[i] < 180) continue;
            count++;
            (left, right) = (Math.Min(left, i % width), Math.Max(right, i % width));
            (top, bottom) = (Math.Min(top, i / width), Math.Max(bottom, i / width));
        }
        return count == 0 ? (0, 0) : (count * scale * scale, (double)count / ((right - left + 1) * (bottom - top + 1)));
    }

    /// <summary>Burned where it should be, absent where it should not; text also in the film's own font (a solid bar).</summary>
    private async Task CompareBurnedAsync(FfmpegTools t, List<string> wrong, MediaInfo result, bool ownFont, CancellationToken ct)
    {
        var (on, fill) = await WhiteAsync(t, result, SubtitleAt, ct);
        var (off, _) = await WhiteAsync(t, result, SilenceAt, ct);
        if (on < 2000) wrong.Add(L.T("the subtitle is not in the picture"));
        else if (ownFont && fill < 0.85) wrong.Add(L.T("the subtitle is not drawn with the film's own font"));
        if (off > 200) wrong.Add(L.T("a subtitle stays in the picture after its end"));
    }

    // ---------------------------------------------------------------- the flows

    /// <summary>
    /// Quick mode, as in the app: the destination and a maximum size. Destinations that ask for the same file share one encode;
    /// the short test makes one for each group of the picker (messages, social networks, video, home).
    /// </summary>
    private async Task QuickChecksAsync(FfmpegTools t, string area, EncoderBackend? only, FfmpegCapabilities caps, MediaInfo film, bool full, CancellationToken ct)
    {
        var plans = QuickMode.Catalog.Destinations.Where(d => _destination is null || d.Id == _destination).Select(d =>
        {
            double? size = d.Limits.Count > 0 ? FlowSizeMb : null;
            var s = QuickMode.Build(new QuickChoice { Destination = d.Id, MaxSizeMb = size }, caps).Settings;
            return (Destination: d, Size: size, Settings: only is null ? s : s with { Backend = only.Value, TenBit = s.TenBit && caps.IsUsable(s.Codec, only.Value, true) });
        });
        var groups = full
            ? plans.GroupBy(p => (object)(p.Settings.Profile, p.Settings.Codec, p.Settings.Container, p.Settings.Resolution, p.Settings.Quality, p.Settings.AudioCodec, p.Settings.AudioBitrate, p.Size)).Select(g => g.ToList())
            : plans.GroupBy(p => (object)(p.Destination.Category ?? "")).Select(g => g.Take(1).ToList());
        foreach (var g in groups)
        {
            var (d, size, s) = g[0];
            await FlowAsync(area, L.T("Quick mode: {0}", string.Join(", ", g.Select(p => p.Destination.DisplayName))), film.Path, s, new JobEdit(), async (m, wrong) =>
            {
                var v = m.PrimaryVideo!;
                double mb = new FileInfo(m.Path).Length / 1e6;
                int height = s.Resolution > 0 ? Math.Min(s.Resolution, 1080) : 1080;
                if (v.Height != height) wrong.Add($"{v.Height}p ≠ {height}p");
                if (size is { } max && mb > max) wrong.Add(L.T("over the limit of {0} MB", max.ToString(CultureInfo.InvariantCulture)));
                if (s.Container is { } c && Path.GetExtension(m.Path) != "." + c) wrong.Add($"{Path.GetExtension(m.Path)} ≠ .{c}");
                await CompareVideoAsync(t, wrong, m, s.EffectiveCodec, FlowFrames, ct);
                if (s.Subtitles == SubtitleMode.Softsub) { CompareTracks(wrong, film, m, codecs: false); CompareChapters(wrong, m); }
                else
                {
                    if (m.Audio.Count == 0) wrong.Add(L.T("no audio"));
                    await CompareBurnedAsync(t, wrong, m, ownFont: true, ct);
                }
                return string.Create(CultureInfo.InvariantCulture, $"{v.CodecName} {v.Width}x{v.Height}, {mb:0.0} MB{(size is { } l ? $" / {l:0.#} MB" : "")}");
            }, ct);
        }
    }

    private async Task RemuxChecksAsync(FfmpegTools t, string area, MediaInfo film, CancellationToken ct)
    {
        await FlowAsync(area, L.T("Remux to MKV: nothing is lost"), film.Path, new JobSettings { Profile = ProfileKind.RemuxMkv }, new JobEdit(), async (m, wrong) =>
        {
            CompareTracks(wrong, film, m, codecs: true);
            CompareChapters(wrong, m);
            foreach (var map in new[] { "0:v", "0:a", "0:s" })
                if (await CopiedDataAsync(t, film.Path, map, ct) != await CopiedDataAsync(t, m.Path, map, ct)) wrong.Add(L.T("the data of {0} changed", map));
            return Describe(m);
        }, ct);

        // MP4 holds neither pictures nor ASS: they become its own text, the pictures by reading them (OCR).
        bool ocr = SubtitleOcr.LocateTesseract(_queue.Store.DataDirectory) is not null;
        var edit = ocr ? new JobEdit() : new JobEdit { Tracks = TrackPlanner.Default(film, new JobSettings { Profile = ProfileKind.RemuxMp4 }).Where(p => p.Codec != "hdmv_pgs_subtitle").ToList() };
        await FlowAsync(area, ocr ? L.T("Remux to MP4: picture subtitles read and turned into text") : L.T("Remux to MP4"), film.Path, new JobSettings { Profile = ProfileKind.RemuxMp4 }, edit, async (m, wrong) =>
        {
            CompareChapters(wrong, m);
            if (await CopiedDataAsync(t, film.Path, "0:a", ct) != await CopiedDataAsync(t, m.Path, "0:a", ct)) wrong.Add(L.T("the data of {0} changed", "0:a"));
            if (await DecodedAsync(t, film.Path, ct) != await DecodedAsync(t, m.Path, ct)) wrong.Add(L.T("the data of {0} changed", "0:v"));
            var languages = string.Join(",", m.Subtitles.Select(x => x.Language));
            if (languages != (ocr ? "ita,eng" : "ita")) wrong.Add($"{L.T("subtitles")}: {(languages.Length > 0 ? languages : "–")}");
            else
            {
                var text = await OutputAsync(t, ["-i", m.Path, "-map", "0:s:0", "-f", "srt", "-"], ct);
                if (!text.Contains("FIRST LINE", StringComparison.Ordinal) || !text.Contains("SECOND LINE", StringComparison.Ordinal)) wrong.Add(L.T("subtitles") + ": " + OneLine(text));
                for (int i = 0; i < m.Subtitles.Count; i++) await CompareStartsAsync(t, wrong, m, i, [1, 5], ct);
                if (ocr)
                {
                    text = await OutputAsync(t, ["-i", m.Path, "-map", "0:s:1", "-f", "srt", "-"], ct);
                    if (!text.Contains("train leaves", StringComparison.OrdinalIgnoreCase) || !text.Contains("evening", StringComparison.OrdinalIgnoreCase)) wrong.Add("OCR: " + OneLine(text));
                }
            }
            return Describe(m);
        }, ct);
    }

    private async Task DemuxCheckAsync(FfmpegTools t, string area, MediaInfo film, CancellationToken ct) =>
        await StepAsync(area, L.T("Every track extracted to its own file"), async () =>
        {
            var job = await FlowJobAsync(film.Path, new JobSettings { Profile = ProfileKind.Demux }, new JobEdit(), ct);
            if (Failure(job) is { } failure) return failure;
            var folder = Directory.Exists(job.OutputPath) ? job.OutputPath! : Path.GetDirectoryName(job.OutputPath!)!;
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            var wrong = new List<string>();
            string? Find(string extension)
            {
                var found = files.FirstOrDefault(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 0);
                if (found is null) wrong.Add(L.T("missing: {0}", extension));
                return found;
            }
            if (Find(".h264") is { } video && await DecodedAsync(t, video, ct) != await DecodedAsync(t, film.Path, ct)) wrong.Add(L.T("the data of {0} changed", ".h264"));
            if (Find(".ac3") is { } ac3 && await CopiedDataAsync(t, ac3, "0:a:0", ct) != await CopiedDataAsync(t, film.Path, "0:a:0", ct)) wrong.Add(L.T("the data of {0} changed", ".ac3"));
            Find(".aac");
            if (Find(".ass") is { } ass && !(await File.ReadAllTextAsync(ass, ct)).Contains("SECOND LINE", StringComparison.Ordinal)) wrong.Add(L.T("the data of {0} changed", ".ass"));
            if (Find(".sup") is { } sup && !PgsParser.Parse(await File.ReadAllBytesAsync(sup, ct)).Select(p => Math.Round(p.Start.TotalSeconds, 1)).SequenceEqual([1.0, 5.0])) wrong.Add(L.T("the data of {0} changed", ".sup"));
            if (Find(".ttf") is { } font && !(await File.ReadAllBytesAsync(font, ct)).AsSpan().SequenceEqual(Asset(FontFile))) wrong.Add(L.T("the data of {0} changed", ".ttf"));
            if (Find(".chapters.txt") is { } chapters && !(await File.ReadAllTextAsync(chapters, ct)).Contains("Ending", StringComparison.Ordinal)) wrong.Add(L.T("the data of {0} changed", ".chapters.txt"));
            return Outcome(wrong, L.T("{0} files", files.Length));
        }, ct, FlowTag);

    private async Task SubtitleChecksAsync(FfmpegTools t, string area, EncoderBackend b, MediaInfo film, CancellationToken ct)
    {
        var s = FlowSettings(b);
        // Two seconds cut at the start and one at the end: everything that has a time must move with the picture.
        await FlowAsync(area, L.T("Converted and trimmed: tracks, subtitles, fonts and chapters kept"), film.Path, s with { Subtitles = SubtitleMode.Softsub }, new JobEdit { TrimStart = 2, TrimEnd = 7 }, async (m, wrong) =>
        {
            await CompareVideoAsync(t, wrong, m, s.Codec, 5 * Rate, ct);
            CompareTracks(wrong, film, m, codecs: true);
            CompareChapters(wrong, m, cut: 2);
            for (int i = 0; i < m.Subtitles.Count; i++) await CompareStartsAsync(t, wrong, m, i, [3], ct);
            return Describe(m);
        }, ct);

        await FlowAsync(area, L.T("Text subtitles burned in with the film's own font"), film.Path, s with { Subtitles = SubtitleMode.Hardsub }, new JobEdit(), async (m, wrong) =>
        {
            await CompareVideoAsync(t, wrong, m, s.Codec, FlowFrames, ct);
            await CompareBurnedAsync(t, wrong, m, ownFont: true, ct);
            return Describe(m);
        }, ct);

        var pictures = film.Subtitles.First(x => x.CodecName == "hdmv_pgs_subtitle").Index;
        var tracks = TrackPlanner.Default(film, s).Select(p => p.Kind == "subtitle" ? p with { Include = false, Burn = p.Stream == pictures } : p).ToList();
        await FlowAsync(area, L.T("Picture subtitles burned in"), film.Path, s, new JobEdit { Tracks = tracks }, async (m, wrong) =>
        {
            await CompareVideoAsync(t, wrong, m, s.Codec, FlowFrames, ct);
            await CompareBurnedAsync(t, wrong, m, ownFont: false, ct);
            return Describe(m);
        }, ct);
    }

    private async Task VapourSynthCheckAsync(FfmpegTools t, string area, EncoderBackend b, MediaInfo film, CancellationToken ct)
    {
        // Missing altogether: the programs' line of the answer says it.
        if (t.VsPipe is null) return;
        // The crop is seen in the result: a script that is silently left out would not have it.
        var s = FlowSettings(b) with
        {
            Frameserver = new FrameserverSettings { Kind = FrameserverKind.VapourSynth, Chain = [new("vs.crop", new() { ["left"] = "160", ["right"] = "160" }), new("vs.f3kdb"), new("vs.cas")] },
        };
        await FlowAsync(area, L.T("Filters in a chain (VapourSynth)"), film.Path, s, new JobEdit(), async (m, wrong) =>
        {
            await CompareVideoAsync(t, wrong, m, s.Codec, FlowFrames, ct);
            var v = m.PrimaryVideo!;
            if (v.Width != 1600 || v.Height != 1080) wrong.Add($"{v.Width}x{v.Height} ≠ 1600x1080");
            if (Names(m.Audio) != Names(film.Audio)) wrong.Add($"{L.T("audio")}: {Names(m.Audio)}");
            return $"{v.CodecName} {v.Width}x{v.Height}";
        }, ct);
    }

    /// <summary>
    /// Stop in the middle, then Start: the encode goes on from its last finished piece and the film is whole. The clip is as
    /// long as this encoder needs to be caught while it works.
    /// </summary>
    private async Task ContinueCheckAsync(FfmpegTools t, string area, EncoderBackend b, FfmpegCapabilities caps, string sdr, CancellationToken ct) =>
        await StepAsync(area, L.T("Stopped halfway, then continued"), async () =>
        {
            double fps = _results.LastOrDefault(r => r is { Topic: CheckTopic.Speed, Uhd: false } && r.Backend == b)?.Fps ?? 2 * Rate;
            int times = (int)Math.Clamp(Math.Ceiling(fps * 12 / (SdrSeconds * Rate)), 2, 60);
            var clip = Path.Combine(_dir, "continue.mkv");
            await RepeatAsync(t, sdr, times, clip, ct);
            bool hevc = caps.IsUsable(VideoCodec.HEVC, b, true);
            var codec = hevc ? VideoCodec.HEVC : VideoCodec.H264;
            var usual = ResumableEncoder.PieceSeconds;
            ResumableEncoder.PieceSeconds = FlowPieceSeconds;
            try
            {
                var job = await AddAsync(clip, Settings(b, codec, hevc, EncoderProgram.Auto), new JobEdit(), ct);
                var pieces = ResumableEncoder.Folder(job, _queue.Store);
                var end = JobEndAsync(job, ct);
                _queue.Start();
                // Three pieces begun (two finished), or, with an encoder that writes none, a third of the way.
                while (!end.IsCompleted && !File.Exists(Path.Combine(pieces, "piece_00002.mkv")) && job.Percent < 33) await Task.Delay(20, ct);
                await _queue.StopAsync();
                await end;
                _lastLog = job.Log;
                if (job.Status != JobStatus.Stopped)
                    return Failure(job) ?? (CheckState.Warning, L.T("it finished before it could be stopped"));
                var first = job.Log;
                end = JobEndAsync(job, ct);
                _queue.Start();
                await end;
                _lastLog = first + "\n---- " + L.T("continued") + "\n" + job.Log;
                if (Failure(job) is { } failure) return failure;
                var (state, detail) = await VerifyAsync(job.OutputPath!, codec, hevc, times * SdrSeconds * Rate, 1920, 1080, ct);
                // The second run's own log says where it went on: a whole film that comes out right is no proof of it.
                if (ResumedAfter(job.Log) is not { } kept)
                    return (state == CheckState.Ok ? CheckState.Warning : state, detail + "; " + L.T("this encoder started again from the beginning"));
                return (state, detail + "; " + L.T("continued after {0} s of {1} s", kept.ToString("0", CultureInfo.InvariantCulture), times * SdrSeconds));
            }
            finally { ResumableEncoder.PieceSeconds = usual; }
        }, ct, FlowTag);

    /// <summary>Seconds of video kept from before the stop, as the continued job's log says; null = none.</summary>
    internal static double? ResumedAfter(string log) =>
        ResumedLine().Match(log) is { Success: true } m && double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is > 0 and var s ? s : null;

    /// <summary>The lines of <see cref="RigayaRunner"/> and <see cref="ResumableEncoder"/>.</summary>
    [GeneratedRegex(@"^Resuming: .*?([\d.]+) s\)? already encoded", RegexOptions.Multiline)] private static partial Regex ResumedLine();

    /// <summary>
    /// The clip many times over, its frames evenly spaced: video and sound are repeated each by itself, because the sound is a little
    /// longer and together each repeat would start late. With such gaps an encode of NVEncC / QSVEncC / VCEEncC cannot go on.
    /// </summary>
    internal static async Task RepeatAsync(FfmpegTools t, string source, int times, string output, CancellationToken ct)
    {
        string loops = (times - 1).ToString(CultureInfo.InvariantCulture), video = output + ".v.mkv", audio = output + ".a.mka";
        async Task Run(params string[] args)
        {
            var r = await ProcessRunner.RunAsync(t.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args], timeout: TimeSpan.FromMinutes(5), ct: ct);
            if (r.ExitCode != 0) throw new InvalidOperationException("ffmpeg: " + r.StdErr.Trim());
        }
        await Run(["-i", source, "-map", "0:v:0", "-c", "copy", video, "-map", "0:a:0", "-c", "copy", audio]);
        await Run(["-stream_loop", loops, "-i", video, "-stream_loop", loops, "-i", audio, "-map", "0:v", "-map", "1:a", "-c", "copy", output]);
        File.Delete(video);
        File.Delete(audio);
    }

    // ---------------------------------------------------------------- running and reading

    /// <summary>What the flows that are not about the encoder use: light, H.264 at the film's size.</summary>
    private static JobSettings FlowSettings(EncoderBackend b) => Settings(b, VideoCodec.H264, false, EncoderProgram.Auto) with { Quality = QualityLevel.Low };

    private Task<QueueJob> FlowJobAsync(string source, JobSettings s, JobEdit edit, CancellationToken ct) =>
        EncodeAsync(source, s, edit, "flow-" + (_results.Count + 1).ToString(CultureInfo.InvariantCulture), ct);

    private static (CheckState, string)? Failure(QueueJob job) =>
        job.Status is JobStatus.Done or JobStatus.Warning && job.OutputPath is not null ? null : (CheckState.Failed, job.Message ?? job.Status.ToString());

    /// <summary>A job from the source to its result, opened again; <paramref name="compare"/> adds what is wrong and says what the result is.</summary>
    private Task FlowAsync(string area, string name, string source, JobSettings s, JobEdit edit, Func<MediaInfo, List<string>, Task<string>> compare, CancellationToken ct) =>
        StepAsync(area, name, async () =>
        {
            var job = await FlowJobAsync(source, s, edit, ct);
            _lastLog = job.Log;
            if (Failure(job) is { } failure) return failure;
            var wrong = new List<string>();
            var text = await compare(await new MediaProber(_queue.Tools!.Ffprobe).ProbeAsync(job.OutputPath!, ct), wrong);
            if (ChunkedEncoder.SizeFix(job) is { } fix) text += " · " + L.T("encoded {0} times to fit the size", fix.Retries + 1);
            return Outcome(wrong, text);
        }, ct, FlowTag);

    private async Task CompareVideoAsync(FfmpegTools t, List<string> wrong, MediaInfo result, VideoCodec codec, int frames, CancellationToken ct)
    {
        var v = result.PrimaryVideo!;
        var (state, detail) = await VerifyAsync(result.Path, codec, v.BitDepth == 10, frames, v.Width, v.Height, ct);
        if (state != CheckState.Ok) wrong.Add(detail);
        if (Math.Abs(result.Duration.TotalSeconds - (double)frames / Rate) > 0.25) wrong.Add(result.Duration.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s");
    }

    /// <summary>Fingerprint of the decoded picture: the same whatever the container.</summary>
    private Task<string> DecodedAsync(FfmpegTools t, string file, CancellationToken ct) =>
        OutputAsync(t, ["-i", file, "-map", "0:v:0", "-fps_mode", "passthrough", "-f", "md5", "-"], ct);

    /// <summary>A subtitle track has something starting at each of these seconds (a tenth is allowed: containers shift the whole file by a frame or two).</summary>
    private static async Task CompareStartsAsync(FfmpegTools t, List<string> wrong, MediaInfo result, int subtitle, double[] want, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(t.Ffprobe, ["-v", "error", "-select_streams", $"s:{subtitle}", "-show_entries", "packet=pts_time", "-of", "csv=p=0", result.Path], timeout: TimeSpan.FromMinutes(1), ct: ct);
        var starts = r.StdOut.Split('\n').Select(l => double.TryParse(l.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : -1).Where(x => x >= 0).ToList();
        if (want.Any(w => !starts.Any(x => Math.Abs(x - w) <= 0.1)))
            wrong.Add($"{result.Subtitles[subtitle].CodecName}: {string.Join(", ", starts.Select(x => x.ToString("0.##", CultureInfo.InvariantCulture)))} ≠ {string.Join(", ", want)}");
    }

    private static string OneLine(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
