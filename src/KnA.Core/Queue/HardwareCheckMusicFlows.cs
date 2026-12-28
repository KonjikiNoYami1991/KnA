using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Media;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>The check's whole jobs without a film to encode by hand: a ripped album, and a folder KnA keeps an eye on.</summary>
public sealed partial class HardwareCheck
{
    private const int CdRate = 44100, FramesPerSecond = 75, SamplesPerFrame = CdRate / FramesPerSecond, AlbumSeconds = 15;
    /// <summary>First sample of each track (the sheet's INDEX 01, in CD frames) and the end of the album.</summary>
    private static readonly long[] TrackStarts = [0, (5 * FramesPerSecond + 40) * SamplesPerFrame, (10 * FramesPerSecond + 1) * SamplesPerFrame, AlbumSeconds * CdRate];
    private static readonly string[] TrackTitles = ["Café", "Naïve", "Über"];
    private const string AlbumTitle = "Älbum", AlbumArtist = "Bänd";

    // ---------------------------------------------------------------- the album

    /// <summary>
    /// A CD ripped to one FLAC, as old rips are found: the sheet names the WAV of the computer that made it, is written in
    /// Windows-1252, and the cover is a file beside it. Each track has a level of its own, so their gains differ.
    /// </summary>
    private async Task<string> AlbumClipAsync(FfmpegTools t, CancellationToken ct)
    {
        var folder = Path.Combine(_dir, "album", AlbumTitle);
        Directory.CreateDirectory(folder);
        const string level = "if(lt(t\\,5.5)\\,0.5\\,if(lt(t\\,10)\\,0.1\\,0.25))";
        await FfmpegAsync(t, ["-f", "lavfi", "-i", $"aevalsrc={level}*(0.8*sin(440*2*PI*t)+0.2*random(0))|{level}*(0.8*sin(660*2*PI*t)+0.2*random(1)):s={CdRate}:d={AlbumSeconds}",
            "-c:a", "flac", "-sample_fmt", "s16", Path.Combine(folder, "Album.flac")], ct);
        await FfmpegAsync(t, ["-f", "lavfi", "-i", "testsrc2=size=300x300", "-frames:v", "1", Path.Combine(folder, "cover.png")], ct);
        var sheet = new StringBuilder($"REM GENRE Test\r\nREM DATE 2024\r\nPERFORMER \"{AlbumArtist}\"\r\nTITLE \"{AlbumTitle}\"\r\nFILE \"C:\\Rips\\CDImage.wav\" WAVE\r\n");
        for (int i = 0; i < TrackTitles.Length; i++)
        {
            long frames = TrackStarts[i] / SamplesPerFrame;
            sheet.Append(CultureInfo.InvariantCulture, $"  TRACK {i + 1:00} AUDIO\r\n    TITLE \"{TrackTitles[i]}\"\r\n    INDEX 01 00:{frames / FramesPerSecond:00}:{frames % FramesPerSecond:00}\r\n");
        }
        await File.WriteAllBytesAsync(Path.Combine(folder, "Album.cue"), CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(sheet.ToString()), ct);
        return folder;
    }

    private async Task MusicChecksAsync(FfmpegTools t, string area, CancellationToken ct)
    {
        string? album = null;
        await StepAsync(L.T("Test clips"), L.T("An album in one file, with its CUE sheet"), async () =>
        {
            album = await AlbumClipAsync(t, ct);
            return (CheckState.Ok, "FLAC + CUE");
        }, ct, FlowTag);
        if (album is null) return;
        foreach (var format in new[] { MusicFormat.Flac, MusicFormat.Opus, MusicFormat.Aac })
            await StepAsync(area, L.T("Album split into its tracks: {0}", MusicFormats.Name(format)), async () =>
            {
                var results = Path.Combine(_dir, "out", "music-" + format);
                var job = _queue.AddMusic([album], new MusicSettings { Format = format, ReplayGain = MusicGain.Compute, OutputFolder = results }).Single();
                var end = JobEndAsync(job, ct);
                _queue.Start();
                await end;
                _lastLog = job.Log;
                if (Failure(job) is { } failure) return failure;
                var wrong = new List<string>();
                await CompareAlbumAsync(t, wrong, Path.Combine(album, "Album.flac"), job.Music!, format, ct);
                return Outcome(wrong, string.Join(", ", job.Music!.Tracks.Select(x => Path.GetFileName(x.Output))));
            }, ct, FlowTag);
    }

    private async Task CompareAlbumAsync(FfmpegTools t, List<string> wrong, string image, MusicJob music, MusicFormat format, CancellationToken ct)
    {
        var tracks = music.Tracks;
        if (tracks.Count != TrackTitles.Length || tracks.Any(x => x.Output is null || !File.Exists(x.Output)))
        {
            wrong.Add($"{tracks.Count(x => x.Output is not null && File.Exists(x.Output))} ≠ {TrackTitles.Length} " + L.T("tracks"));
            return;
        }
        bool opus = format == MusicFormat.Opus;
        // The loudness is measured here by FFmpeg's own summary, not with KnA's reading of it.
        double reference = opus ? MusicLoudness.R128Reference : MusicLoudness.ReplayGainReference;
        for (int i = 0; i < tracks.Count; i++)
        {
            var file = tracks[i].Output!;
            var name = Path.GetFileName(file);
            void Same(string what, string? want, string? got) { if (want != got) wrong.Add($"{name}, {what}: {got ?? "–"} ≠ {want}"); }
            var m = await MusicProbe.ProbeAsync(t.Ffprobe, file, ct);
            Same("codec", format switch { MusicFormat.Flac => "flac", MusicFormat.Opus => "opus", _ => "aac" }, m.Codec);
            Same("title", TrackTitles[i], m.Tag("title"));
            Same("album", AlbumTitle, m.Tag("album"));
            Same("artist", AlbumArtist, m.Tag("artist"));
            Same("track", (i + 1).ToString(CultureInfo.InvariantCulture), m.Tag("track", "tracknumber")?.Split('/')[0]);
            if (m.PictureIndex is null) wrong.Add($"{name}: " + L.T("no cover"));

            long samples = TrackStarts[i + 1] - TrackStarts[i];
            if (format == MusicFormat.Flac)
            {
                // Every sample where the sheet puts it, not only as many.
                var cut = string.Create(CultureInfo.InvariantCulture, $"atrim=start_sample={TrackStarts[i]}:end_sample={TrackStarts[i + 1]}");
                if (await PcmAsync(t, image, ["-af", cut], ct) != await PcmAsync(t, file, [], ct)) wrong.Add($"{name}: " + L.T("the data of {0} changed", "0:a"));
            }
            else if (Math.Abs(m.Duration.TotalSeconds - (double)samples / CdRate) > 0.1)
                wrong.Add($"{name}: {m.Duration.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture)} s");

            var text = m.Tag(opus ? "r128_track_gain" : "replaygain_track_gain");
            double? gain = double.TryParse(text?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var g) ? opus ? g / 256 : g : null;
            var r = await ProcessRunner.RunAsync(t.Ffmpeg, ["-hide_banner", "-nostdin", "-nostats", "-i", file, "-map", "0:a:0", "-af", "ebur128", "-f", "null", "-"], timeout: TimeSpan.FromMinutes(1), ct: ct);
            var loudness = Regex.Matches(r.StdErr, @"\bI:\s+(-?[\d.]+) LUFS");
            double want = loudness.Count == 0 ? double.NaN : reference - double.Parse(loudness[^1].Groups[1].Value, CultureInfo.InvariantCulture);
            if (gain is null || !(Math.Abs(gain.Value - want) <= 0.3))
                wrong.Add(string.Create(CultureInfo.InvariantCulture, $"{name}, gain: {text ?? "–"} ≠ {want:0.0} dB"));
            if (m.Tag(opus ? "r128_album_gain" : "replaygain_album_gain") is null) wrong.Add($"{name}: " + L.T("no album gain"));
        }
    }

    /// <summary>Fingerprint of the decoded samples.</summary>
    private Task<string> PcmAsync(FfmpegTools t, string file, IReadOnlyList<string> filter, CancellationToken ct) =>
        OutputAsync(t, ["-i", file, "-map", "0:a:0", .. filter, "-c:a", "pcm_s16le", "-f", "md5", "-"], ct);

    // ---------------------------------------------------------------- the watched folder

    /// <summary>
    /// A film copied slowly into a watched folder: taken only when it is all there, encoded without a Start, its source put
    /// away; the film that was there before and the result itself are left alone.
    /// </summary>
    private async Task WatchCheckAsync(FfmpegTools t, string area, EncoderBackend b, MediaInfo film, CancellationToken ct) =>
        await StepAsync(area, L.T("A film copied into a watched folder"), async () =>
        {
            var folder = Path.Combine(_dir, "watched");
            Directory.CreateDirectory(folder);
            string old = Path.Combine(folder, "old.mkv"), arriving = Path.Combine(folder, "new.mkv"), away = Path.Combine(folder, WatchFolderService.DoneFolderName, "new.mkv");
            File.Copy(film.Path, old);
            var s = FlowSettings(b) with { Subtitles = SubtitleMode.Softsub };
            var queued = new List<QueueJob>();
            using var watch = new WatchFolderService(_queue);
            watch.JobsQueued += jobs => { lock (queued) queued.AddRange(jobs); };
            var entry = new WatchFolder { Path = folder, Settings = s, AfterSuccess = WatchAfterSuccess.MoveToDoneFolder, SettleSeconds = 1, IntervalSeconds = 86400 };
            watch.Save([entry]);
            var wrong = new List<string>();
            try
            {
                var bytes = await File.ReadAllBytesAsync(film.Path, ct);
                await using (var copy = new FileStream(arriving, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                    for (int i = 0; i < 6; i++)
                    {
                        await copy.WriteAsync(bytes.AsMemory(bytes.Length * i / 6, bytes.Length * (i + 1) / 6 - bytes.Length * i / 6), ct);
                        await copy.FlushAsync(ct);
                        watch.ScanNow(entry.Id);
                        if (i < 5) await Task.Delay(400, ct);
                    }
                lock (queued) if (queued.Count > 0) return (CheckState.Failed, L.T("taken before it was all there"));

                QueueJob? job = null;
                for (var end = DateTime.UtcNow.AddMinutes(10); DateTime.UtcNow < end; await Task.Delay(200, ct))
                {
                    watch.ScanNow(entry.Id);
                    lock (queued) job = queued.FirstOrDefault();
                    if (job is not null && job.Status is not (JobStatus.Ready or JobStatus.Running) && !_queue.IsRunning) break;
                }
                if (job is null) return (CheckState.Failed, L.T("the film was not taken"));
                _lastLog = job.Log;
                if (Failure(job) is { } failure) return failure;
                // Long enough for the result to be taken as another new film, if it could.
                for (int i = 0; i < 8; i++) { watch.ScanNow(entry.Id); await Task.Delay(200, ct); }
                lock (queued) if (queued.Count > 1) wrong.Add(L.T("also taken: {0}", string.Join(", ", queued.Skip(1).Select(j => j.FileName))));
                if (File.Exists(arriving) || !File.Exists(away) || !(await File.ReadAllBytesAsync(away, ct)).AsSpan().SequenceEqual(bytes)) wrong.Add(L.T("the source was not put away"));
                if (!File.Exists(old)) wrong.Add(L.T("missing: {0}", "old.mkv"));
                var m = await new MediaProber(t.Ffprobe).ProbeAsync(job.OutputPath!, ct);
                await CompareVideoAsync(t, wrong, m, s.Codec, FlowFrames, ct);
                CompareTracks(wrong, film, m, codecs: true);
                CompareChapters(wrong, m);
                return Outcome(wrong, Describe(m));
            }
            finally
            {
                if (_queue.IsRunning) await _queue.StopAsync();
                watch.Save([]);
            }
        }, ct, FlowTag);
}
