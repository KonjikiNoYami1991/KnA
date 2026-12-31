using System.Text.RegularExpressions;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;
using Xunit;

namespace KnA.Core.Tests;

/// <summary>Why a job failed or lost something, in plain words; a cause that is not known is said not to be.</summary>
public class KnownCausesTests
{
    private const string Source = "/films/No space left on device.mkv", Command = "Command: ffmpeg -i x\n";

    private static string Of(string message, string log = "", Exception? ex = null) =>
        string.Join(",", KnownCauses.Of(JobStatus.Error, message, log, ex, Source));

    [Theory]
    [InlineData("disk-full", "[out#0/matroska @ 0x5] Error writing trailer: No space left on device")]
    [InlineData("driver-old", "[h264_nvenc @ 0x5] The minimum required Nvidia driver for nvenc is 570.0 or newer")]
    [InlineData("card-full", "[h264_nvenc @ 0x5] OpenEncodeSessionEx failed: out of memory (10): (no details)\n[h264_nvenc @ 0x5] No capable devices found")]
    [InlineData("card-cannot", "[av1_nvenc @ 0x5] Codec not supported\n[av1_nvenc @ 0x5] No capable devices found")]
    [InlineData("card-silent", "[AVHWDeviceContext @ 0x5] No VA display found for device /dev/dri/renderD128.")]
    [InlineData("card-silent", "[h264_nvenc @ 0x5] Cannot load libnvidia-encode.so.1")]
    [InlineData("denied", "[out#0/mp4 @ 0x5] Error opening output /out/a.mp4: Permission denied")]
    [InlineData("read-lost", "[in#0/matroska @ 0x5] Error during demuxing: Input/output error")]
    [InlineData("incomplete", "[mov,mp4 @ 0x5] moov atom not found\n[in#0 @ 0x5] Error opening input: Invalid data found when processing input\nError opening input file " + Source + ".")]
    [InlineData("unreadable", "[in#0 @ 0x5] Error opening input: Invalid data found when processing input\nError opening input file " + Source + ".")]
    [InlineData("ffmpeg-lacks", "[vost#0:0 @ 0x5] Unknown encoder 'libsvtav1'")]
    [InlineData("option", "Unrecognized option 'crff'.")]
    [InlineData("memory", "x264 [error]: malloc of size 3110400 failed")]
    [InlineData("stuck", "ERROR: no progress for 10 minutes, FFmpeg looks stuck.")]
    // Not known, or not certain: said so, never guessed.
    [InlineData("?", "[enc @ 0x5] something nobody has seen")]
    [InlineData("?", "[h264_nvenc @ 0x5] OpenEncodeSessionEx failed: generic error (20)\n[h264_nvenc @ 0x5] No capable devices found")]
    [InlineData("?", "[in#0 @ 0x5] Error opening input: Invalid data found when processing input\nError opening input file pipe:0.")]
    [InlineData("?", "[mov,mp4 @ 0x5] moov atom not found\nError opening input file /work/part001.mp4.")]
    [InlineData("?", "/dev/dri/renderD128: Permission denied")]
    [InlineData("?", "    title           : No space left on device\nInput #0, matroska, from '" + Source + "':")]
    public void The_reason_is_found_in_the_last_lines_of_the_program(string id, string lines) =>
        Assert.Equal(id, Of("Conversion failed!", Command + lines + "\nConversion failed!\n"));

    [Fact]
    public void What_an_earlier_program_said_is_not_the_reason()
    {
        // The graphics card failed and was replaced; then something else stopped the job.
        Assert.Equal("?", Of("Conversion failed!", Command + "The minimum required Nvidia driver for nvenc is 570.0 or newer\nCommand (resumable): ffmpeg -i x\nodd\nConversion failed!\n"));
        Assert.Equal("?", Of("Conversion failed!", "Permission denied\nCommand (NVEncC, FFmpeg pipe): nvencc -i -\nodd\n"));
    }

    [Fact]
    public void KnAs_own_sentences_are_understood_in_both_languages_and_need_no_excuse()
    {
        foreach (var template in new[] { "Not enough free space in {0} ({1} MB left).", L.ItalianTable["Not enough free space in {0} ({1} MB left)."] })
            Assert.Equal("disk-full", Of(string.Format(template, "/out", 12)));
        Assert.Equal("folder", Of(L.T("Cannot write to {0}: {1}", "/out", "Access denied")));
        Assert.Equal("disk-full", Of(L.T("Cannot write to {0}: {1}", "/out", "No space left on device")));
        // Already plain: nothing to add, and not "unknown" either, whatever the log says.
        Assert.Equal("", Of(L.T("The trim end must be after the start."), Command + "Permission denied\n"));
        Assert.Equal("", Of(string.Format(L.ItalianTable["Playlist {0} not found on the disc."], 5)));
        // A sentence that only hands on somebody else's words is not an explanation.
        Assert.Equal("?", Of(L.T("Segment {0} failed: {1}", 3, "Conversion failed!")));
        Assert.Equal("disk-full", Of(L.T("Segment {0} failed: {1}", 3, "Conversion failed!"), "Segment 3 failed:\nav_interleaved_write_frame(): No space left on device\n"));
    }

    [Fact]
    public void The_systems_errors_are_known_by_number_in_any_language()
    {
        var full = new IOException("Spazio esaurito", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
        Assert.Equal("disk-full", Of(full.Message, "", full));
        Assert.Equal("denied", Of("Accesso negato", "", new InvalidOperationException("x", new UnauthorizedAccessException())));
        Assert.Equal("?", Of("Boh", "", new IOException("Boh")));
    }

    [Fact]
    public void A_finished_job_says_what_it_lacks_and_a_mere_note_is_left_alone()
    {
        string Lost(string m) => string.Join(",", KnownCauses.Of(JobStatus.Warning, m, "Permission denied"));
        Assert.Equal("over-size,lost-subtitles", Lost(L.T("Subtitle track \"{0}\" ({1}) cannot be stored in {2}: skipped.", "Full", "PGS", "MP4") + " " + L.T("The file is {0} MB, over the limit of {1} MB.", "12", "10")));
        Assert.Equal("program-missing", Lost(L.T("dovi_tool is missing: the Dolby Vision layer is dropped, the HDR10 base is kept.")));
        Assert.Equal("", Lost("A note. Permission denied"));
        Assert.Empty(KnownCauses.Of(JobStatus.Stopped, L.T("Stopped by user."), "No space left on device"));
        Assert.Null(new QueueJob { SourcePath = Source, Status = JobStatus.Done }.Explanation);
    }

    [Fact]
    public void Who_does_not_run_the_server_reads_the_cause_but_not_its_machine()
    {
        var job = new QueueJob { SourcePath = Source, Status = JobStatus.Error, Message = "Cannot write to /srv/secret: x", Causes = ["folder"] };
        Assert.Equal(job.Message, job.ExplanationFor(admin: true)!.Detail);
        var user = job.ExplanationFor(admin: false)!;
        Assert.Null(user.Detail);
        Assert.Equal((job.Explanation!.Causes[0].Title, JobExplanation.AskAdmin), (user.Causes[0].Title, user.Causes[0].Advice));
        // About their own file they read everything.
        var file = new QueueJob { SourcePath = Source, Status = JobStatus.Error, Message = "x", Causes = ["unreadable"] };
        Assert.Equal(file.Explanation!.Causes, file.ExplanationFor(admin: false)!.Causes);
        Assert.Equal("x", file.ExplanationFor(admin: false)!.Detail);
        // Not known: no cause is made up.
        var odd = new QueueJob { SourcePath = Source, Status = JobStatus.Error, Message = "odd", Causes = [KnownCauses.Unknown] };
        Assert.Empty(odd.Explanation!.Causes);
        Assert.Equal("odd", odd.Explanation.Detail);
    }

    [Fact]
    public void An_album_is_explained_by_its_tracks()
    {
        MusicTrack Track(string message, MusicTrackStatus s = MusicTrackStatus.Error) => new() { Source = "/a/1.flac", Relative = "1.flac", Status = s, Message = message };
        var job = new QueueJob
        {
            SourcePath = "/a", Status = JobStatus.Warning, Message = "1 of 4",
            Music = new MusicJob { Root = "/a", Settings = new MusicSettings(), Tracks = [Track("av: No space left on device /srv"), Track("/a/1.flac: Invalid data found when processing input"), Track("av: No space left on device"), Track("fine", MusicTrackStatus.Done)] },
        };
        Assert.Equal(2, job.Explanation!.Causes.Count);
        Assert.Equal("1 of 4", job.ExplanationFor(admin: false)!.Detail);
        Assert.DoesNotContain("/srv", job.Music.Tracks[0].MessageFor(admin: false));
        Assert.Contains("/srv", job.Music.Tracks[0].MessageFor(admin: true));
    }

    [Fact]
    public void The_servers_explanation_stands_until_the_message_changes()
    {
        var job = new QueueJob { SourcePath = Source, Status = JobStatus.Error, Message = "a" };
        job.ExplainedAs(new JobExplanation([new CauseNote("The disk is full", "x", true)], "a"));
        Assert.True(job.ExplainedByServer);
        job.Message = "Upload failed";
        Assert.False(job.ExplainedByServer);
        Assert.Null(job.Explanation);
    }

    [Fact]
    public void Test_and_jobs_share_the_list_and_everything_is_translated()
    {
        Assert.Equal(L.T("The disk is full"), CheckCause.Known("No space left on device")!.Value.Title);
        Assert.NotNull(CheckCause.Known("The operation has timed out."));
        Assert.Equal("?", Of("The operation has timed out."));   // in a job it may be anything
        var texts = KnownCauses.All.SelectMany(c => new[] { c.Title, c.Advice, c.JobAdvice }).OfType<string>()
            .Concat([JobExplanation.UnknownTitle, JobExplanation.UnknownAdvice, JobExplanation.AskAdmin, "On the server: {0}", "Open the log"]);
        Assert.All(texts, k => Assert.True(L.ItalianTable.ContainsKey(k), "Italian missing: " + k));
        // The sentences it looks for are still the ones KnA writes.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "KnA.slnx"))) root = root.Parent;
        var text = File.ReadAllText(Path.Combine(root!.FullName, "src", "KnA.Core", "Queue", "KnownCauses.cs"));
        var own = Regex.Matches(text, @"Own\(((?:\s*""(?:[^""\\]|\\.)*"",?)+)\)").SelectMany(m => Regex.Matches(m.Groups[1].Value, @"""((?:[^""\\]|\\.)*)""")).Select(m => m.Groups[1].Value.Replace("\\\"", "\"")).ToList();
        Assert.True(own.Count > 15);
        Assert.All(own, k => Assert.True(L.ItalianTable.ContainsKey(k), "Not a sentence of KnA's: " + k));
    }

    [FfmpegFact]
    public async Task A_real_job_that_fails_is_explained_also_after_a_restart()
    {
        var dir = Directory.CreateTempSubdirectory("kna-causes-").FullName;
        try
        {
            var film = Path.Combine(dir, "film.mkv");
            File.WriteAllText(film, "this is not a film");
            var store = new SettingsStore(Path.Combine(dir, "data"));
            using (var queue = new QueueService(store, restoreQueue: false))
            {
                var job = Assert.Single(queue.AddPaths([film], new Encoding.JobSettings()));
                queue.Start();
                for (int i = 0; i < 200 && (queue.IsRunning || job.Status is JobStatus.Ready or JobStatus.Running); i++) await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.Equal(JobStatus.Error, job.Status);
                Assert.Equal("The file cannot be read", Assert.Single(job.Explanation!.Causes).Title);
                queue.SaveQueue();
            }
            using var again = new QueueService(store);
            Assert.Equal("The file cannot be read", Assert.Single(again.Jobs[0].Explanation!.Causes).Title);
        }
        finally { Directory.Delete(dir, true); }
    }
}
