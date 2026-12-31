using KnA.Core.Encoding;
using KnA.Core.Media;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.Core.Tests;

/// <summary>Track list (all tracks, per-track output), chapters, attachments and multi-segment cuts.</summary>
public class EditTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    private QueueService NewQueue(string name) => new(new SettingsStore(Path.Combine(fx.Dir, "data-edit-" + name)), restoreQueue: false);

    private static readonly JobSettings Fast = new()
    {
        Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Quality = QualityLevel.Draft, Resolution = 0, Subtitles = SubtitleMode.Softsub,
    };

    private static async Task Finish(QueueService q, params QueueJob[] jobs)
    {
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(4));
        foreach (var job in jobs) Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
    }

    private async Task<MediaInfo> Probe(string path) => await new MediaProber(fx.Tools!.Ffprobe).ProbeAsync(path, requireVideo: false);

    // ------------------------------------------------------------------ pure

    [Fact]
    public void Kept_parts_are_sorted_clamped_and_stored_canonically()
    {
        var e = new JobEdit().WithParts([new TrimSegment(30, 40), new TrimSegment(5, 10)], 60);
        Assert.True(e.IsMultiSegment);
        Assert.Equal([(5.0, 10.0), (30.0, 40.0)], e.KeptParts(60));
        var single = new JobEdit().WithParts([new TrimSegment(0, 60)], 60);
        Assert.False(single.IsTrimmed);
        var one = new JobEdit().WithParts([new TrimSegment(2, null)], 60);
        Assert.Equal(2, one.TrimStart);
        Assert.Null(one.Segments);
        Assert.Null(e.Untrimmed.Segments);
    }

    [Fact]
    public void Chapters_are_remapped_onto_the_joined_parts()
    {
        var marks = new List<ChapterMark> { new(0, "Intro"), new(12, "Middle"), new(15, "Gone"), new(31, "End") };
        var r = Chapters.Remap(marks, [(0, 10), (20, 40)]);
        // "Middle" and "Gone" are in the removed part → both at the start of the 2nd part (10 s): the last one wins.
        Assert.Equal(["Intro", "Gone", "End"], r.Select(c => c.Title));
        Assert.Equal(10, r[1].Start, 3);
        Assert.Equal(21, r[2].Start, 3);
        var meta = Chapters.ToFfmetadata([new ChapterMark(0, "A=B"), new ChapterMark(5, null)], 10);
        Assert.Contains("title=A\\=B", meta);
        Assert.Contains("START=5000", meta);
        Assert.Contains("END=10000", meta);
    }

    [Fact]
    public void Subtitle_choice_respects_the_container()
    {
        var text = new SubtitleStream { Index = 2, Kind = "subtitle", CodecName = "subrip" };
        var pgs = new SubtitleStream { Index = 3, Kind = "subtitle", CodecName = "hdmv_pgs_subtitle" };
        Assert.Equal("ass", Containers.ChosenSubtitleCodec("mkv", text, null, "ass"));
        Assert.Null(Containers.ChosenSubtitleCodec("mp4", text, null, "srt"));
        Assert.Equal("mov_text", Containers.ChosenSubtitleCodec("mp4", text, null, "mov_text"));
        Assert.Null(Containers.ChosenSubtitleCodec("mkv", pgs, null, "srt"));
        Assert.Equal("copy", Containers.ChosenSubtitleCodec("mkv", pgs, null, "copy"));
    }

    // ------------------------------------------------------------------ with FFmpeg

    [Fact]
    public async Task Every_track_is_listed_even_in_demux_and_old_custom_plans()
    {
        if (fx.Tools is null) return;
        using var q = NewQueue("list");
        var job = Assert.Single(q.AddPaths([fx.Black], new JobSettings { Profile = ProfileKind.Demux }));
        var a = await q.AnalyzeAsync(job);
        Assert.Contains(a.Tracks, t => t.Kind == "audio" && t.Include);
        // A saved plan without the audio track (older versions) gets it back, switched off.
        await q.SetEditAsync(job.Id, new JobEdit { Tracks = [.. a.Tracks.Where(t => t.Kind == "video")] });
        a = await q.AnalyzeAsync(job);
        Assert.Contains(a.Tracks, t => t.Kind == "audio" && !t.Include);
        Assert.DoesNotContain("0:1", a.CommandLine!);   // unticked → not extracted
    }

    [Fact]
    public async Task Multi_segment_job_joins_parts_and_moves_chapters()
    {
        if (fx.Tools is null) return;
        using var q = NewQueue("join");
        var job = Assert.Single(q.AddPaths([fx.Black], Fast));
        await q.AnalyzeAsync(job);
        var edit = new JobEdit { Chapters = [new(0, "One"), new(14, "Two")] }.WithParts([new TrimSegment(2, 5), new TrimSegment(12, 16)], 20);
        var a = await q.SetEditAsync(job.Id, edit);
        Assert.DoesNotContain(a.Issues, i => i.IsError);
        Assert.Equal(7, a.OutputDuration.TotalSeconds, 1);
        await Finish(q, job);
        var m = await Probe(job.OutputPath!);
        Assert.InRange(m.Duration.TotalSeconds, 6.7, 7.4);
        Assert.Single(m.Audio);
        Assert.Equal(["One", "Two"], m.Chapters.Select(c => c.Title));
        Assert.InRange(m.Chapters[1].Start, 4.9, 5.1);   // 14 s → 3 s of part 1 + 2 s into part 2
    }

    [Fact]
    public async Task Joined_segments_keep_subtitles_and_attachments()
    {
        if (fx.Tools is null || !File.Exists(fx.Font)) return;
        using var q = NewQueue("join-mkv");
        var job = Assert.Single(q.AddPaths([fx.Black], Fast));
        var a = await q.AnalyzeAsync(job);
        await q.SetEditAsync(job.Id, new JobEdit { ExternalFiles = [fx.ExtSubs] });
        a = await q.AnalyzeAsync(job);
        var tracks = a.Tracks.Select(t => t.File == fx.ExtSubs ? t with { Include = true } : t).Append(TrackPlanner.Attachment(fx.Font)).ToList();
        await q.SetEditAsync(job.Id, new JobEdit { ExternalFiles = [fx.ExtSubs], Tracks = tracks }.WithParts([new TrimSegment(1, 4), new TrimSegment(9, 13)], 20));
        await Finish(q, job);
        var m = await Probe(job.OutputPath!);
        Assert.InRange(m.Duration.TotalSeconds, 6.7, 7.4);
        Assert.Single(m.Subtitles);
        Assert.Single(m.Attachments);
        Assert.Empty(m.Chapters);
    }

    [Fact]
    public async Task Segments_split_into_separate_jobs_with_part_names()
    {
        if (fx.Tools is null) return;
        using var q = NewQueue("split");
        var job = Assert.Single(q.AddPaths([fx.Black], Fast));
        await q.AnalyzeAsync(job);
        await q.SetEditAsync(job.Id, new JobEdit().WithParts([new TrimSegment(1, 3), new TrimSegment(10, 12), new TrimSegment(15, 16)], 20));
        var jobs = q.SplitSegments(job.Id);
        Assert.Equal(3, jobs.Count);
        Assert.Same(job, jobs[0]);
        Assert.All(jobs, j => Assert.False(j.Edit.IsMultiSegment));
        Assert.Equal(10, jobs[1].Edit.TrimStart);
        await Finish(q, [.. jobs]);
        Assert.Contains("part 2", Path.GetFileName(jobs[1].OutputPath!));
        Assert.InRange((await Probe(jobs[2].OutputPath!)).Duration.TotalSeconds, 0.8, 1.2);
    }

    [Fact]
    public async Task Per_track_output_attachments_and_custom_chapters()
    {
        if (fx.Tools is null || !File.Exists(fx.Font)) return;
        using var q = NewQueue("tracks");
        var job = Assert.Single(q.AddPaths([fx.Black], Fast));
        var a = await q.AnalyzeAsync(job);
        var cover = Path.Combine(fx.Dir, "notes.txt");
        await File.WriteAllTextAsync(cover, "hello");
        var tracks = a.Tracks.Select(t => t.Kind == "audio" ? t with { Output = "Opus", Bitrate = 96 } : t)
            .Append(TrackPlanner.Attachment(cover)).Append(TrackPlanner.Attachment(fx.Font)).ToList();
        await q.SetEditAsync(job.Id, new JobEdit { Tracks = tracks, Chapters = [new(0, "Start"), new(10, "Half")], TrimEnd = 15 });
        await Finish(q, job);
        var m = await Probe(job.OutputPath!);
        Assert.Equal("opus", Assert.Single(m.Audio).CodecName);
        Assert.Equal(2, m.Attachments.Count);
        Assert.Contains(m.Attachments, x => x.FileName == "notes.txt" && x.MimeType == "text/plain");
        Assert.Equal(["Start", "Half"], m.Chapters.Select(c => c.Title));
    }

    [Fact]
    public async Task Video_can_be_copied_from_the_track_list()
    {
        if (fx.Tools is null) return;
        using var q = NewQueue("vcopy");
        var job = Assert.Single(q.AddPaths([fx.Black], Fast with { Codec = VideoCodec.HEVC }));
        var a = await q.AnalyzeAsync(job);
        var tracks = a.Tracks.Select(t => t.Kind == "video" ? t with { Output = "copy" } : t).ToList();
        a = await q.SetEditAsync(job.Id, new JobEdit { Tracks = tracks });
        Assert.Contains("-c:v copy", a.CommandLine!);
        await Finish(q, job);
        Assert.Equal("h264", (await Probe(job.OutputPath!)).PrimaryVideo!.CodecName);
    }

    [Fact]
    public async Task Demux_extracts_only_the_chosen_attachment_and_edited_chapters()
    {
        if (fx.Tools is null || !File.Exists(fx.Font)) return;
        var withFonts = Path.Combine(fx.Dir, "fonts.mkv");
        var other = Path.Combine(fx.Dir, "Other.ttf");
        File.Copy(fx.Font, other, true);
        var r = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-i", fx.Black, "-t", "3", "-map", "0", "-c", "copy",
            "-attach", fx.Font, "-metadata:s:2", "mimetype=application/x-truetype-font", "-attach", other, "-metadata:s:3", "mimetype=application/x-truetype-font", withFonts]);
        Assert.Equal(0, r.ExitCode);
        using var q = NewQueue("demux");
        var job = Assert.Single(q.AddPaths([withFonts], new JobSettings { Profile = ProfileKind.Demux }));
        var a = await q.AnalyzeAsync(job);
        var tracks = a.Tracks.Select(t => t.Kind == "attachment" && t.Stream == 3 ? t with { Include = false } : t).ToList();
        await q.SetEditAsync(job.Id, new JobEdit { Tracks = tracks, Chapters = [new(0, "Only")] });
        await Finish(q, job);
        var files = Directory.GetFiles(job.OutputPath!).Select(Path.GetFileName).ToList();
        Assert.Contains("MyFont.ttf", files);
        Assert.DoesNotContain("Other.ttf", files);
        var chapters = Assert.Single(Directory.GetFiles(job.OutputPath!, "*.chapters.txt"));
        Assert.Contains("title=Only", await File.ReadAllTextAsync(chapters));
    }
}

public class AiRuntimeTests
{
    [Fact]
    public void Portable_python_picks_the_newest_patch_of_the_preferred_minor()
    {
        string[] names =
        [
            "cpython-3.11.14+20251031-x86_64-pc-windows-msvc-install_only.tar.gz",
            "cpython-3.12.11+20251031-x86_64-pc-windows-msvc-install_only.tar.gz",
            "cpython-3.12.12+20251031-x86_64-pc-windows-msvc-install_only.tar.gz",
            "cpython-3.12.12+20251031-x86_64-pc-windows-msvc-install_only_stripped.tar.gz",
            "cpython-3.13.9+20251031-x86_64-pc-windows-msvc-install_only.tar.gz",
            "cpython-3.12.12+20251031-x86_64-unknown-linux-gnu-install_only.tar.gz",
        ];
        Assert.Equal("cpython-3.12.12+20251031-x86_64-pc-windows-msvc-install_only.tar.gz",
            KnA.Core.Tools.ComponentManager.PickPortablePython(names, "x86_64-pc-windows-msvc"));
        Assert.Null(KnA.Core.Tools.ComponentManager.PickPortablePython(names, "aarch64-apple-darwin"));
    }

    [Fact]
    public void Torch_index_gives_the_builds_of_the_newest_version()
    {
        const string html = """
            <a href="/whl/cu126/torch-2.9.0%2Bcu126-cp312-cp312-win_amd64.whl#sha256=1">torch-2.9.0+cu126-cp312-cp312-win_amd64.whl</a>
            <a href="/whl/cu130/torch-2.10.0%2Bcu130-cp312-cp312-win_amd64.whl#sha256=2">torch-2.10.0+cu130-cp312-cp312-win_amd64.whl</a>
            <a href="/whl/cu128/torch-2.10.0%2Bcu128-cp313-cp313t-win_amd64.whl#sha256=3">x</a>
            <a href="/whl/cu132/torch-2.10.0%2Bcu132-cp312-cp312-manylinux_2_28_x86_64.whl#sha256=4">x</a>
            <a href="/whl/rocm7.1/torch-2.10.0%2Brocm7.1-cp312-cp312-manylinux_2_28_x86_64.whl#sha256=5">x</a>
            """;
        var win = KnA.Core.Tools.ComponentManager.ParseTorchTags(html, "cu", "win_amd64");
        Assert.Equal(["cu130", "cu128"], win);
        Assert.Equal(["cu132"], KnA.Core.Tools.ComponentManager.ParseTorchTags(html, "cu", "x86_64"));
        Assert.Equal(["rocm7.1"], KnA.Core.Tools.ComponentManager.ParseTorchTags(html, "rocm", "x86_64"));
        Assert.Equal(12.8, KnA.Core.Tools.ComponentManager.CudaOf("cu128"), 3);
        Assert.Equal(13.0, KnA.Core.Tools.ComponentManager.CudaOf("cu130"), 3);
    }
}

public class ToneMapTests
{
    [Fact]
    public void Sdr_conversion_is_static_by_default_and_drops_hdr_metadata()
    {
        var v = new VideoStream { Width = 3840, Height = 2160, ColorTransfer = "smpte2084", Hdr = new HdrInfo { Format = HdrFormat.Hdr10, MaxCll = 991 } };
        var env = new HdrEnvironment(true, true, false, false);
        var s = new JobSettings { Codec = VideoCodec.H264, Hdr = HdrMode.ToneMapSdr };
        var plan = HdrPlanner.Plan(v, s, false, false, env);
        Assert.Equal(HdrAction.ToneMap, plan.Action);
        Assert.Contains("tonemapping=spline", plan.Filter);
        Assert.Contains("peak_detect=0", plan.Filter);
        Assert.Contains("contrast_recovery=0", plan.Filter);
        Assert.EndsWith(HdrPlanner.StripHdrSideData, plan.Filter);

        var dyn = HdrPlanner.Plan(v, s with { ToneMap = ToneMapCurve.Bt2446a, ToneMapDynamic = true }, false, false, env);
        Assert.Contains("tonemapping=bt.2446a", dyn.Filter);
        Assert.DoesNotContain("peak_detect=0", dyn.Filter);

        var zs = HdrPlanner.Plan(v, s with { ToneMap = ToneMapCurve.Mobius }, false, false, env with { HasLibplacebo = false });
        Assert.Contains("tonemap=mobius", zs.Filter);
        Assert.EndsWith(HdrPlanner.StripHdrSideData, zs.Filter);
    }

    [Fact]
    public void Tone_mapped_av1_stays_ten_bit_and_h264_is_eight_bit()
    {
        var v = new VideoStream { Width = 3840, Height = 2160, ColorTransfer = "smpte2084", Hdr = new HdrInfo { Format = HdrFormat.Hdr10 } };
        var env = new HdrEnvironment(true, true, false, false);
        var av1 = new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.AV1, TenBit = true, Hdr = HdrMode.ToneMapSdr };
        Assert.Contains("format=yuv420p10le", HdrPlanner.Plan(v, av1, false, false, env).Filter);
        var h264 = av1 with { Codec = VideoCodec.H264 };
        Assert.DoesNotContain("yuv420p10le", HdrPlanner.Plan(v, h264, false, false, env).Filter);
    }

    [Fact]
    public void Dolby_vision_rpu_in_frames_without_configuration_record_is_detected()
    {
        var v = new VideoStream { Width = 3840, Height = 2160, ColorTransfer = "smpte2084", Hdr = new HdrInfo { Format = HdrFormat.Hdr10 } };
        var media = new MediaInfo { Path = "x.mkv", Video = [v] };
        FfprobeParser.ApplyFrameSideData(media, """{"frames":[{"side_data_list":[{"side_data_type":"Dolby Vision Metadata","rpu_type":2,"el_bit_depth":10,"disable_residual_flag":1}]}]}""");
        Assert.Equal(HdrFormat.DolbyVision, v.Hdr.Format);
        Assert.False(v.Hdr.DolbyVisionWithoutFallback);
    }
}

[Collection("streamed sources")]   // the length of the pieces is one for the process
public class ResumeTests(FeatureFixture fx) : IClassFixture<FeatureFixture>
{
    [Fact]
    public async Task Stopped_encode_resumes_where_it_was_with_every_frame()
    {
        if (fx.Tools is null) return;
        var src = Path.Combine(fx.Dir, "long.mkv");
        if (!File.Exists(src))
        {
            var g = await ProcessRunner.RunAsync(fx.Tools.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25:duration=60",
                "-f", "lavfi", "-i", "sine=duration=60", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", src]);
            Assert.Equal(0, g.ExitCode);
        }
        ResumableEncoder.PieceSeconds = 4;
        try
        {
            using var q = new QueueService(new SettingsStore(Path.Combine(fx.Dir, "data-resume")), restoreQueue: false);
            var job = Assert.Single(q.AddPaths([src], new JobSettings
            {
                Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.HEVC, Quality = QualityLevel.Normal, Resolution = 0, Subtitles = SubtitleMode.None,
            }));
            q.Start();
            var dir = ResumableEncoder.Folder(job, q.Store);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(dir, "piece_00002.mkv")) && sw.Elapsed < TimeSpan.FromMinutes(2)) await Task.Delay(50);
            await q.StopAsync();
            Assert.Equal(JobStatus.Stopped, job.Status);
            double kept = ResumableEncoder.ResumablePart(job, q.Store);
            Assert.InRange(kept, 7.9, 59);   // at least two finished pieces survived the stop

            var done = new TaskCompletionSource();
            q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
            q.Start();   // no question asked: the stopped job continues
            await done.Task.WaitAsync(TimeSpan.FromMinutes(4));
            Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
            Assert.Contains("Resuming:", job.Log);
            var frames = await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", job.OutputPath!]);
            Assert.True(1500 == int.Parse(frames.StdOut.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture), frames.StdOut + "\n" + job.Log);
            var m = await new MediaProber(fx.Tools.Ffprobe).ProbeAsync(job.OutputPath!);
            Assert.Single(m.Audio);
            Assert.InRange(m.Duration.TotalSeconds, 59.8, 60.3);
            Assert.False(Directory.Exists(dir));   // pieces removed after success
        }
        finally { ResumableEncoder.PieceSeconds = 60; }
    }

    /// <summary>
    /// What the hardware check's DVD found: the times of a DVD or a recording do not start at 0, and the end of the video was
    /// lost by as much. Here also a video that begins after its sound, whole or in segments made side by side.
    /// </summary>
    [FfmpegTheory]
    [InlineData("mpg", 0, false)]
    [InlineData("ts", 0, false)]
    [InlineData("ts", 0.6, false)]
    [InlineData("ts", 0.6, true)]
    [InlineData("ts", 0, true)]
    [InlineData("mkv", 0.6, false)]
    public async Task Every_frame_is_kept_at_its_time_whatever_time_the_file_starts_at(string container, double late, bool chunks)
    {
        var name = FormattableString.Invariant($"start-{late}-{chunks}");
        // Longer than what is read ahead of a segment of these formats, or no segment would really seek.
        int seconds = chunks ? 40 : 12;
        string src = Path.Combine(fx.Dir, $"{name}.{container}"), offset = late.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var g = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size=320x240:rate=25:duration={seconds}",
            "-f", "lavfi", "-i", $"sine=duration={seconds}", "-filter_complex", $"[0:v]setpts=PTS+{offset}/TB[v]", "-map", "[v]", "-map", "1:a", "-c:v", "mpeg2video", "-b:v", "2M", "-c:a", "ac3", src]);
        Assert.True(g.ExitCode == 0, g.StdErr);
        using var q = new QueueService(new SettingsStore(Path.Combine(fx.Dir, "data-" + name + container)), restoreQueue: false);
        var s = new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Quality = QualityLevel.Low, Resolution = 0, Subtitles = SubtitleMode.None };
        var job = Assert.Single(q.AddPaths([src], chunks ? s with { Chunks = new ChunkSettings { Enabled = true, Workers = 2, TargetSeconds = 8 } } : s));
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(job.Status is JobStatus.Done or JobStatus.Warning, job.Message + "\n" + job.Log);
        Assert.Contains(chunks ? "Chunks:" : "Command (resumable)", job.Log);
        async Task<List<double>> Times(string stream)
        {
            var r = await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-select_streams", stream, "-show_entries", "packet=pts_time", "-of", "csv=p=0", job.OutputPath!]);
            return r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        }
        var video = await Times("v:0");
        Assert.True(video.Count == seconds * 25, $"{video.Count} frames\n{job.Log}");
        Assert.InRange(video[0] - (await Times("a:0"))[0], late - 0.03, late + 0.03);
    }

    [FfmpegFact]
    public async Task Uneven_frames_keep_their_own_times()
    {
        var src = Path.Combine(fx.Dir, "uneven.mp4");
        var g = await ProcessRunner.RunAsync(fx.Tools!.Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=4",
            "-vf", "select='lt(t,2)+not(mod(n,3))'", "-fps_mode", "vfr", "-c:v", "libx264", "-preset", "ultrafast", src]);
        Assert.True(g.ExitCode == 0, g.StdErr);
        using var q = new QueueService(new SettingsStore(Path.Combine(fx.Dir, "data-uneven")), restoreQueue: false);
        var job = Assert.Single(q.AddPaths([src], new JobSettings { Profile = ProfileKind.UniversalMkv, Codec = VideoCodec.H264, Quality = QualityLevel.Low, Resolution = 0 }));
        var done = new TaskCompletionSource();
        q.QueueChanged += () => { if (!q.IsRunning) done.TrySetResult(); };
        q.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Contains("Command (resumable)", job.Log);
        var r = await ProcessRunner.RunAsync(fx.Tools.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", job.OutputPath!]);
        Assert.Equal(80, int.Parse(r.StdOut.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture));
    }
}

public class EncoderAndPresetTests
{
    [Fact]
    public void X265_never_filters_the_picture_unless_asked()   // its slow presets do by themselves from 4.4 on (MCSTF)
    {
        var a = VideoEncoders.BuildArgs(new VideoEncodeRequest(VideoCodec.HEVC, EncoderBackend.Software, QualityLevel.VeryHigh, true, ProfileKind.UniversalMkv, 24, false));
        int i = a.IndexOf("-x265-params");
        Assert.Contains("mcstf=0", a[i + 1]);
        VideoEncoders.ApplyOverrides(a, new EncoderOverrides { Extra = "-x265-params mcstf=1" }, 24);
        Assert.True(a[i + 1].LastIndexOf("mcstf=1", StringComparison.Ordinal) > a[i + 1].IndexOf("mcstf=0", StringComparison.Ordinal));
    }

    [Fact]
    public void Hand_set_parameters_replace_the_automatic_ones()
    {
        var x265 = new List<string> { "-c:v", "libx265", "-preset", "medium", "-crf", "23", "-x265-params", "aq-mode=3:log-level=error" };
        VideoEncoders.ApplyOverrides(x265, new EncoderOverrides
        {
            RateControl = RateControl.Quality, QualityValue = 19.5, Speed = "slow", Tune = "animation", KeyframeSeconds = 10, BFrames = 8, Lookahead = 40,
            Extra = "-x265-params psy-rd=2 -profile:v main10",
        }, 23.976);
        Assert.Equal(["-c:v", "libx265", "-preset", "slow", "-crf", "19.5", "-x265-params", "aq-mode=3:log-level=error:rc-lookahead=40:psy-rd=2",
            "-tune", "animation", "-g", "240", "-bf", "8", "-profile:v", "main10"], x265);

        var nvenc = new List<string> { "-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", "28", "-b:v", "0" };
        VideoEncoders.ApplyOverrides(nvenc, new EncoderOverrides { RateControl = RateControl.Bitrate, BitrateKbps = 8000, MaxBitrateKbps = 12000 }, 24);
        Assert.DoesNotContain("-cq", nvenc);
        Assert.Equal(["-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-b:v", "8000k", "-maxrate", "12000k", "-bufsize", "24000k"], nvenc);

        var untouched = new List<string> { "-c:v", "libx264", "-crf", "20" };
        VideoEncoders.ApplyOverrides(untouched, new EncoderOverrides(), 25);
        Assert.Equal(["-c:v", "libx264", "-crf", "20"], untouched);
    }

    [Fact]
    public void Track_rules_leave_out_languages_commentaries_and_attachments()
    {
        var m = new MediaInfo
        {
            Path = "/x.mkv",
            Video = [new VideoStream { Index = 0, Kind = "video", CodecName = "hevc", Width = 1920, Height = 1080 }],
            Audio =
            [
                new AudioStream { Index = 1, Kind = "audio", CodecName = "ac3", Language = "eng", Channels = 6 },
                new AudioStream { Index = 2, Kind = "audio", CodecName = "ac3", Language = "ita", Channels = 6 },
                new AudioStream { Index = 3, Kind = "audio", CodecName = "aac", Language = "eng", Title = "Director's commentary", Channels = 2 },
            ],
            Subtitles = [new SubtitleStream { Index = 4, Kind = "subtitle", CodecName = "subrip", Language = "en" }, new SubtitleStream { Index = 5, Kind = "subtitle", CodecName = "subrip", Language = "it" }],
            Attachments = [new AttachmentStream { Index = 6, Kind = "attachment", CodecName = "ttf", FileName = "a.ttf", MimeType = "font/ttf" }],
        };
        var s = new JobSettings
        {
            Profile = ProfileKind.UniversalMkv, Subtitles = SubtitleMode.Softsub,
            TrackRules = new TrackRules { AudioLanguages = "ita, eng", SubtitleLanguages = "ita", DropCommentary = true, DropAttachments = true },
        };
        var plan = TrackPlanner.Default(m, s);
        Assert.Equal([2, 1], plan.Where(t => t.Kind == "audio" && t.Include).Select(t => t.Stream));   // Italian first, commentary out
        Assert.Equal([5], plan.Where(t => t.Kind == "subtitle" && t.Include).Select(t => t.Stream)); // "it" matches "ita"
        Assert.DoesNotContain(plan, t => t.Kind == "attachment" && t.Include);
        // A language nobody has never removes all the audio.
        var none = TrackPlanner.Default(m, s with { TrackRules = new TrackRules { AudioLanguages = "fra" } });
        Assert.Contains(none, t => t.Kind == "audio" && t.Include);
    }

    [Fact]
    public void Presets_apply_only_the_chosen_parts()
    {
        var file = new JobSettings { Codec = VideoCodec.HEVC, Resolution = 0, AudioCodec = AudioCodec.Copy, Subtitles = SubtitleMode.Softsub };
        var preset = new JobSettings { Codec = VideoCodec.AV1, Resolution = 720, AudioCodec = AudioCodec.Opus, Subtitles = SubtitleMode.Hardsub, PresetName = "P",
            Encoder = new EncoderOverrides { Speed = "6" } };
        var audioOnly = file.Merge(preset, PresetParts.Audio);
        Assert.Equal(VideoCodec.HEVC, audioOnly.Codec);
        Assert.Equal(AudioCodec.Opus, audioOnly.AudioCodec);
        Assert.Equal(SubtitleMode.Softsub, audioOnly.Subtitles);
        var video = file.Merge(preset, PresetParts.Video);
        Assert.Equal((VideoCodec.AV1, 720, "6", AudioCodec.Copy), (video.Codec, video.Resolution, video.Encoder.Speed, video.AudioCodec));
        Assert.Same(preset, file.Merge(preset, PresetParts.All));
    }
}
