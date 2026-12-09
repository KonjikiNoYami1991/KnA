using System.Text;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

public sealed class CueSheetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-cue-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Sheet = """
        REM GENRE "Progressive Rock"
        REM DATE 1973
        REM DISCNUMBER 1
        REM TOTALDISCS 2
        REM REPLAYGAIN_ALBUM_GAIN -7.50 dB
        CATALOG 0724382975229
        PERFORMER "The Band"
        TITLE "The Album"
        FILE "The Album.wav" WAVE
          TRACK 01 AUDIO
            TITLE "Opening"
            ISRC GBAYE7300001
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Second, Part 1"
            PERFORMER "Guest"
            SONGWRITER "Writer"
            REM REPLAYGAIN_TRACK_GAIN -6.10 dB
            INDEX 00 03:10:20
            INDEX 01 03:12:00
          TRACK 03 AUDIO
            TITLE "Closing"
            PREGAP 00:02:00
            INDEX 01 107:00:74
        """;

    [Fact]
    public void Parses_titles_rem_indexes_and_long_positions()
    {
        var s = CueSheet.Parse(Sheet);
        Assert.Equal("The Album", s.Title);
        Assert.Equal("The Band", s.Performer);
        Assert.Equal("0724382975229", s.Catalog);
        Assert.Equal("Progressive Rock", s.Rem["GENRE"]);
        Assert.Equal("-7.50 dB", s.Rem["REPLAYGAIN_ALBUM_GAIN"]);
        Assert.Equal(["The Album.wav"], s.Files);
        Assert.Equal(3, s.Tracks.Count);
        var t2 = s.Tracks[1];
        Assert.Equal("Second, Part 1", t2.Title);
        Assert.Equal("Guest", t2.Performer);
        Assert.Equal("-6.10 dB", t2.Rem["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal((3 * 60 + 10) * 75 + 20, t2.Indexes[0].Position);
        Assert.Equal((3 * 60 + 12) * 75, t2.Start!.Position);
        Assert.Equal(150, s.Tracks[2].Pregap);
        Assert.Equal((107 * 60 + 0) * 75 + 74, s.Tracks[2].Start!.Position);   // minutes past 99
        Assert.Equal("GBAYE7300001", s.Tracks[0].Isrc);
    }

    [Fact]
    public void Unquoted_file_name_keeps_its_spaces_and_data_tracks_are_left_out()
    {
        var s = CueSheet.Parse("FILE My Album.flac WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\nTRACK 02 MODE1/2352\nINDEX 01 10:00:00\n");
        Assert.Equal("My Album.flac", s.Files[0]);
        Assert.Single(s.AudioTracks);
    }

    [Theory]
    [InlineData("utf-8-bom", "Ünïcödé 日本 Привет")]
    [InlineData("windows-1252", "Café Müller – Für Elise")]
    [InlineData("windows-1252", "Perché è così, Ça va")]
    [InlineData("windows-1252", "Björk – Jóga")]
    [InlineData("windows-1252", "Sigur Rós - Ágætis byrjun")]
    [InlineData("windows-1251", "Привет мир, песня")]
    [InlineData("windows-1251", "Кино – Группа крови")]
    [InlineData("shift_jis", "日本語のタイトル「春」")]
    [InlineData("shift_jis", "ドラゴンボール")]
    [InlineData("shift_jis", "宇多田ヒカル - First Love")]
    [InlineData("gbk", "中文歌曲的标题")]
    [InlineData("gbk", "周杰伦 - 晴天")]
    [InlineData("euc-kr", "한국어 노래 제목")]
    [InlineData("euc-kr", "아이유 - 좋은 날")]
    public void Encoding_is_detected_not_assumed(string encoding, string title)
    {
        var text = $"TITLE \"{title}\"\nFILE \"a.wav\" WAVE\nTRACK 01 AUDIO\nTITLE \"{title}\"\nINDEX 01 00:00:00\n";
        byte[] bytes = encoding == "utf-8-bom"
            ? [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(text)]
            : CodePagesEncodingProvider.Instance.GetEncoding(encoding)!.GetBytes(text);
        var path = Path.Combine(_dir, "a.cue");
        File.WriteAllBytes(path, bytes);
        var s = CueSheet.Load(path);
        Assert.Equal(title, s.Title);
        Assert.Equal(title, s.Tracks[0].Title);
    }

    private string Touch(string name, int bytes = 10)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    private string WriteCue(string name, string file, int tracks = 3, string? title = "Album")
    {
        var sb = new StringBuilder($"TITLE \"{title}\"\nPERFORMER \"Artist\"\nFILE \"{file}\" WAVE\n");
        for (int i = 1; i <= tracks; i++) sb.Append($"  TRACK {i:00} AUDIO\n    TITLE \"Song {i}\"\n    INDEX 01 0{i - 1}:00:00\n");
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, sb.ToString());
        return p;
    }

    [Theory]
    [InlineData("Album.wav", "Album.flac")]                          // compressed after ripping: the most common case
    [InlineData(@"C:\Users\ripper\Music\Album.wav", "Album.flac")]   // a stale path of the ripping PC
    [InlineData("ALBUM.FLAC", "album.flac")]                          // another case
    [InlineData("CDImage.wav", "Album.ape")]                          // the sheet's own name
    [InlineData("Range.wav", "Whatever name.wv")]                     // the only audio file there
    public void Finds_the_real_file(string written, string actual)
    {
        var cue = WriteCue("Album.cue", written);
        var real = Touch(actual);
        var job = MusicLibrary.Create(_dir, [cue], new MusicSettings());
        Assert.Equal(3, job.Tracks.Count);
        Assert.All(job.Tracks, t => Assert.Equal(real, t.Source));
        Assert.Equal("01 - Song 1" + Path.GetExtension(actual), job.Tracks[0].Relative);
        if (!Path.GetFileName(written.Replace('\\', '/')).Equals(actual, StringComparison.Ordinal))
            Assert.Contains(actual, job.Tracks[0].Cue!.Note);
    }

    [Fact]
    public void Of_several_files_the_one_long_enough_is_taken()
    {
        var cue = WriteCue("Sheet.cue", "Missing.wav");
        string shortOne = Touch("a.flac"), longOne = Touch("b.flac");
        (int, long)? Length(string f) => f == longOne ? (44100, 44100L * 60 * 4) : (44100, 44100L * 60);
        var claimed = new HashSet<string>();
        var tracks = CueAlbum.Tracks(_dir, [cue], [shortOne, longOne], claimed, Length);
        Assert.Equal(3, tracks.Count);
        Assert.All(tracks, t => Assert.Equal(longOne, t.Source));
        Assert.Contains(longOne, claimed);
        Assert.DoesNotContain(shortOne, claimed);
    }

    [Fact]
    public void A_sheet_that_matches_nothing_is_said_and_the_files_stay_whole()
    {
        var cue = WriteCue("Sheet.cue", "Missing.wav");
        string a = Touch("a.flac"), b = Touch("b.flac");
        var job = MusicLibrary.Create(_dir, [a, b, cue], new MusicSettings());
        var problem = Assert.Single(job.Tracks, t => t.Cue is not null);
        Assert.Equal(MusicTrackStatus.Error, problem.Status);
        Assert.Contains("Missing.wav", problem.Message);
        Assert.Equal(2, job.Tracks.Count(t => t.Cue is null));
    }

    [Fact]
    public void Two_sheets_of_one_rip_give_one_set_of_tracks()
    {
        var image = Touch("Album.flac");
        var imageCue = WriteCue("Album.cue", "Album.wav");
        // the split-files sheet of the same rip (EAC "noncompliant"): its files are not here
        var split = new StringBuilder("TITLE \"Album\"\n");
        for (int i = 1; i <= 3; i++) split.Append($"FILE \"{i:00} - Song {i}.wav\" WAVE\n  TRACK {i:00} AUDIO\n    TITLE \"Song {i}\"\n    INDEX 01 00:00:00\n");
        var splitCue = Path.Combine(_dir, "Album (split).cue");
        File.WriteAllText(splitCue, split.ToString());
        var job = MusicLibrary.Create(_dir, [image, imageCue, splitCue], new MusicSettings());
        Assert.Equal(3, job.Tracks.Count);
        Assert.All(job.Tracks, t => { Assert.Equal(image, t.Source); Assert.Null(t.Cue!.Problem); });
    }

    [Fact]
    public void Split_files_sheet_with_gaps_appended_keeps_every_file_whole()
    {
        string f1 = Touch("01.flac"), f2 = Touch("02.flac");
        var cue = Path.Combine(_dir, "split.cue");
        File.WriteAllText(cue, """
            FILE "01.wav" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 00 03:00:00
            FILE "02.wav" WAVE
                INDEX 01 00:00:00
            """);
        var job = MusicLibrary.Create(_dir, [f1, f2, cue], new MusicSettings());
        Assert.Equal(2, job.Tracks.Count);
        Assert.Equal(f1, job.Tracks[0].Source);
        Assert.Equal(0, job.Tracks[0].Cue!.Start);
        Assert.Null(job.Tracks[0].Cue!.End);          // the pregap of track 2 stays at the end of track 1, as in the file
        Assert.Equal(f2, job.Tracks[1].Source);
        Assert.Null(job.Tracks[1].Cue!.End);
        Assert.Equal("Two", job.Tracks[1].Cue!.Tags["title"]);
    }

    [Fact]
    public void Hidden_track_one_audio_becomes_track_zero()
    {
        var image = Touch("Album.flac");
        var cue = Path.Combine(_dir, "Album.cue");
        File.WriteAllText(cue, "FILE \"Album.flac\" WAVE\nTRACK 01 AUDIO\nTITLE \"First\"\nINDEX 00 00:00:00\nINDEX 01 01:30:00\nTRACK 02 AUDIO\nINDEX 01 05:00:00\n");
        var job = MusicLibrary.Create(_dir, [image, cue], new MusicSettings());
        Assert.Equal(3, job.Tracks.Count);
        Assert.Equal(0, job.Tracks[0].Cue!.Number);
        Assert.Equal(90 * 75, job.Tracks[0].Cue!.End);
        Assert.StartsWith("00 - ", job.Tracks[0].Relative);
        Assert.Equal(90 * 75, job.Tracks[1].Cue!.Start);
        Assert.Equal("1/2", job.Tracks[1].Cue!.Tags["track"]);
    }

    [Fact]
    public void A_short_silent_pregap_goes_to_track_one()
    {
        var image = Touch("Album.flac");
        var cue = Path.Combine(_dir, "Album.cue");
        File.WriteAllText(cue, "FILE \"Album.flac\" WAVE\nTRACK 01 AUDIO\nINDEX 00 00:00:00\nINDEX 01 00:02:00\nTRACK 02 AUDIO\nINDEX 01 05:00:00\n");
        var job = MusicLibrary.Create(_dir, [image, cue], new MusicSettings());
        Assert.Equal(2, job.Tracks.Count);
        Assert.Equal(0, job.Tracks[0].Cue!.Start);
    }

    [Fact]
    public void Tags_come_from_the_sheet()
    {
        Touch("The Album.flac");
        var cue = Path.Combine(_dir, "The Album.cue");
        File.WriteAllText(cue, Sheet.Replace("107:00:74", "07:00:74"));
        var job = MusicLibrary.Create(_dir, [cue], new MusicSettings());
        var t = job.Tracks[1].Cue!.Tags;
        Assert.Equal("Second, Part 1", t["title"]);
        Assert.Equal("Guest", t["artist"]);
        Assert.Equal("The Band", t["album_artist"]);
        Assert.Equal("The Album", t["album"]);
        Assert.Equal("Writer", t["composer"]);
        Assert.Equal("2/3", t["track"]);
        Assert.Equal("1/2", t["disc"]);
        Assert.Equal("1973", t["date"]);
        Assert.Equal("Progressive Rock", t["genre"]);
        Assert.Equal("-6.10 dB", t["replaygain_track_gain"]);
        Assert.Equal("-7.50 dB", t["replaygain_album_gain"]);
        Assert.Equal("0724382975229", t["barcode"]);
        Assert.Equal("The Band", job.Tracks[0].Cue!.Tags["artist"]);
    }

    [Fact]
    public void An_image_dropped_alone_finds_its_sheet_and_a_sheet_alone_finds_its_image()
    {
        var image = Touch("Album.flac");
        WriteCue("Album.cue", "Album.wav");
        Touch("cover.jpg");
        var (root, files) = MusicLibrary.Albums([image]).Single();
        Assert.Equal(3, MusicLibrary.Create(root, files, new MusicSettings()).Tracks.Count);
        var (root2, files2) = MusicLibrary.Albums([Path.Combine(_dir, "Album.cue")]).Single();
        Assert.Equal(3, MusicLibrary.TrackCount(root2, files2));
    }

    [Fact]
    public void Planner_cuts_sample_exact_and_copy_stays_lossless()
    {
        var src = new MusicSource
        {
            Path = "/m/Album.ape", Codec = "ape", SampleRate = 44100, Bits = 16, Channels = 2, SampleFormat = "s16p", Duration = TimeSpan.FromMinutes(10),
            Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["album"] = "Image album", ["cuesheet"] = "FILE…", ["title"] = "Whole image", ["label"] = "Label" },
        };
        var cue = new MusicCue { Sheet = "/m/Album.cue", Start = 75 * 60, End = 75 * 120, Tags = new(StringComparer.OrdinalIgnoreCase) { ["title"] = "Song" } };
        var t = src.ForCue(cue);
        Assert.Equal(60, t.Duration.TotalSeconds, 3);
        Assert.Equal("Label", t.Tag("label"));
        Assert.Null(t.Tag("cuesheet"));
        Assert.Equal("Song", t.Tag("title"));
        var p = MusicPlanner.Plan(t, new MusicSettings { Format = MusicFormat.Copy }, "/o/01.flac", MusicEnvironment.Default);
        var af = p.Args[p.Args.ToList().IndexOf("-af") + 1];
        Assert.StartsWith("atrim=start_sample=2646000:end_sample=5292000,asetpts=N/SR/TB", af);
        Assert.Equal("flac", p.Muxer);
        Assert.Equal("s16le", p.VerifyAs);
        Assert.Contains(p.Notes, n => n.Contains("APE"));
        Assert.Contains("-map_chapters", p.Args);
        Assert.Contains("title=Song", p.Args);
        Assert.Equal(".flac", MusicPlanner.Extension(new MusicSettings { Format = MusicFormat.Copy }, src.Path, t));
        // a lossy image: cut without re-encoding
        var mp3 = (src with { Codec = "mp3", Path = "/m/Album.mp3", Bits = 0 }).ForCue(cue);
        var q = MusicPlanner.Plan(mp3, new MusicSettings { Format = MusicFormat.Copy }, "/o/01.mp3", MusicEnvironment.Default);
        Assert.Equal("60", q.Args[q.Args.ToList().IndexOf("-ss") + 1]);
        Assert.Equal("120", q.Args[q.Args.ToList().IndexOf("-to") + 1]);
        Assert.Contains("copy", q.Args);
        Assert.NotEmpty(q.Notes);
        // encoding to Opus: cut first, then resampled
        var o = MusicPlanner.Plan(t, new MusicSettings { Format = MusicFormat.Opus }, "/o/01.opus", MusicEnvironment.Default);
        Assert.StartsWith("atrim=", o.Args[o.Args.ToList().IndexOf("-af") + 1]);
        Assert.Contains("aresample=48000", o.Args[o.Args.ToList().IndexOf("-af") + 1]);
    }

    [Fact]
    public void Frames_become_exact_samples()
    {
        var cue = new MusicCue { Sheet = "x", Start = 1 };
        Assert.Equal(588, cue.Samples(1, 44100));
        Assert.Equal(640, cue.Samples(1, 48000));
        Assert.Equal(2560, cue.Samples(1, 192000));
        Assert.Equal(1234, new MusicCue { Sheet = "x", PositionsPerSecond = 0 }.Samples(1234, 44100));
    }
}

/// <summary>Images cut by their CUE sheets with the FFmpeg of the machine (skipped without one).</summary>
public sealed class CueRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-cue-run-").FullName;
    private readonly FfmpegTools? _tools;

    public CueRunnerTests() => _tools = FfmpegLocator.Locate(null, _dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static async Task Run(string exe, params string[] args)
    {
        var r = await ProcessRunner.RunAsync(exe, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args]);
        if (r.ExitCode != 0) throw new InvalidOperationException(r.StdErr);
    }

    /// <summary>10 s of stereo noise and tones at 44.1 kHz (different in every sample, so a lost or doubled sample shows).</summary>
    private async Task<string> ImageAsync(string album, string name, params string[] codec)
    {
        Directory.CreateDirectory(album);
        var path = Path.Combine(album, name);
        await Run(_tools!.Ffmpeg, ["-f", "lavfi", "-i", "aevalsrc=0.4*sin(440*2*PI*t)+0.2*random(0)|0.4*sin(660*2*PI*t)+0.2*random(1):s=44100:d=10",
            .. codec, path]);
        return path;
    }

    // track 2's pregap at 3 s 10 frames, its start at 3 s 40 frames; track 3 at 7 s 1 frame (588 samples per frame)
    private const long Start2 = (3 * 75 + 40) * 588, Start3 = (7 * 75 + 1) * 588, Total = 441000;

    private static string CueText(string file) => $"""
        REM GENRE Test
        REM DATE 2024
        PERFORMER "Bänd"
        TITLE "Älbum"
        FILE "{file}" WAVE
          TRACK 01 AUDIO
            TITLE "Café"
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Naïve"
            INDEX 00 00:03:10
            INDEX 01 00:03:40
          TRACK 03 AUDIO
            TITLE "Über"
            INDEX 01 00:07:01
        """;

    private async Task<QueueJob> ConvertAsync(string path, MusicSettings s)
    {
        var (root, files) = MusicLibrary.Albums([path]).Single();
        var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
        var store = new SettingsStore(Path.Combine(_dir, "data"));
        var ctx = new RunnerContext(_tools!, new AppSettings(), store, new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        return job;
    }

    private async Task<byte[]> PcmAsync(string file)
    {
        var raw = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".raw");
        await Run(_tools!.Ffmpeg, "-i", file, "-map", "0:a:0", "-f", "s16le", "-c:a", "pcm_s16le", raw);
        return await File.ReadAllBytesAsync(raw);
    }

    private async Task<string> TagsAsync(string file)
    {
        var r = await ProcessRunner.RunAsync(_tools!.Ffprobe, ["-v", "error", "-show_entries", "format_tags:stream_tags", "-of", "default=nw=1", file]);
        return r.StdOut;
    }

    [Fact]
    public async Task Flac_image_with_a_windows_1252_sheet_naming_a_wav_is_cut_sample_exact()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Älbum");
        var image = await ImageAsync(album, "Album.flac", "-c:a", "flac", "-sample_fmt", "s16");
        File.WriteAllBytes(Path.Combine(album, "Album.cue"), CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(CueText("Album.wav")));
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Copy });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        var m = job.Music!;
        Assert.Equal(3, m.Tracks.Count);
        Assert.All(m.Tracks, t => Assert.EndsWith(".flac", t.Output));
        Assert.Contains("Album.flac", m.Tracks[0].Message);   // "the CUE sheet names Album.wav: using Album.flac"
        Assert.Contains("samples identical", job.Log);
        // every sample once: the tracks together are the image
        var whole = await PcmAsync(image);
        var parts = new List<byte>();
        long[] expected = [Start2, Start3 - Start2, Total - Start3];
        for (int i = 0; i < 3; i++)
        {
            var pcm = await PcmAsync(m.Tracks[i].Output!);
            Assert.Equal(expected[i], pcm.Length / 4);
            parts.AddRange(pcm);
        }
        Assert.Equal(whole, parts.ToArray());
        var tags = await TagsAsync(m.Tracks[1].Output!);
        Assert.Contains("Naïve", tags);
        Assert.Contains("Älbum", tags);
        Assert.Contains("Bänd", tags);
        Assert.Contains("2/3", tags);
        Assert.DoesNotContain("CUESHEET", tags, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("02 - Naïve.flac", Path.GetFileName(m.Tracks[1].Output));
    }

    [Fact]
    public async Task Wav_image_is_cut_into_wav_and_encoded_tracks_keep_their_length()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Wav");
        await ImageAsync(album, "Range.wav", "-c:a", "pcm_s16le");
        File.WriteAllText(Path.Combine(album, "Range.cue"), CueText("Range.wav"));
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Copy });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.All(job.Music!.Tracks, t => Assert.EndsWith(".wav", t.Output));
        Assert.Equal(Start3 - Start2, (await PcmAsync(job.Music.Tracks[1].Output!)).Length / 4);

        var opus = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Opus, OutputFolder = Path.Combine(_dir, "opus") });
        Assert.True(opus.Status is JobStatus.Done or JobStatus.Warning, opus.Message + "\n" + opus.Log);
        // decoded (pre-skip dropped): the track's length at 48 kHz, within the resampler's rounding
        var decoded = (await PcmAsync(opus.Music!.Tracks[1].Output!)).Length / 4;
        Assert.InRange(decoded, (Start3 - Start2) * 48000 / 44100 - 2, (Start3 - Start2) * 48000 / 44100 + 2);
        Assert.Contains("Naïve", await TagsAsync(opus.Music.Tracks[1].Output!));
    }

    [Fact]
    public async Task Sheet_inside_the_flac_is_used()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Embedded");
        var image = await ImageAsync(album, "Image.flac", "-c:a", "flac", "-metadata", "CUESHEET=" + CueText("Image.wav"), "-metadata", "album=Tagged album");
        var job = await ConvertAsync(image, new MusicSettings { Format = MusicFormat.Flac });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.Equal(3, job.Music!.Tracks.Count);
        Assert.True(job.Music.Tracks[0].Cue!.Embedded);
        Assert.Equal(Start2, (await PcmAsync(job.Music.Tracks[0].Output!)).Length / 4);
    }

    /// <summary>
    /// A FLAC CUESHEET metadata block (RFC 9639 §8.7) inserted after STREAMINFO, as `metaflac --import-cuesheet-from`
    /// writes one: track offsets in samples, index offsets relative to their track, lead-out track 170.
    /// </summary>
    private static byte[] WithCueBlock(byte[] flac, (long Offset, int Number, long[] Indexes)[] tracks)
    {
        var block = new List<byte>(new byte[128]);
        block.AddRange(BitConverter.GetBytes(88200L).Reverse());
        block.Add(0x80);
        block.AddRange(new byte[258]);
        block.Add((byte)tracks.Length);
        foreach (var (offset, number, indexes) in tracks)
        {
            block.AddRange(BitConverter.GetBytes(offset).Reverse());
            block.Add((byte)number);
            block.AddRange(new byte[12]);
            block.AddRange(new byte[14]);
            block.Add((byte)indexes.Length);
            for (int i = 0; i < indexes.Length; i++)
            {
                block.AddRange(BitConverter.GetBytes(indexes[i]).Reverse());
                block.Add((byte)(indexes.Length == 2 ? i : 1));
                block.AddRange(new byte[3]);
            }
        }
        int streamInfoEnd = 4 + 4 + 34;
        Assert.Equal(0, flac[4] & 0x7F);
        Assert.Equal(0, flac[4] & 0x80);   // STREAMINFO is not the last block
        var header = new byte[] { 5, (byte)(block.Count >> 16), (byte)(block.Count >> 8), (byte)block.Count };
        return [.. flac[..streamInfoEnd], .. header, .. block, .. flac[streamInfoEnd..]];
    }

    [Fact]
    public async Task Cuesheet_block_inside_the_flac_is_used()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Block");
        var image = await ImageAsync(album, "Image.flac", "-c:a", "flac", "-sample_fmt", "s16");
        long pregap2 = Start2 - 30 * 588;
        File.WriteAllBytes(image, WithCueBlock(File.ReadAllBytes(image),
        [
            (0, 1, [0]), (pregap2, 2, [0, Start2 - pregap2]), (Start3, 3, [0]), (Total, 170, []),
        ]));
        var sheet = EmbeddedCue.Read(image);
        Assert.NotNull(sheet);
        Assert.Equal(0, sheet!.PositionsPerSecond);
        Assert.Equal([0L, Start2, Start3], sheet.AudioTracks.Select(t => t.Start!.Position).ToArray());
        var job = await ConvertAsync(image, new MusicSettings { Format = MusicFormat.Copy });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.Equal(3, job.Music!.Tracks.Count);
        long[] expected = [Start2, Start3 - Start2, Total - Start3];
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], (await PcmAsync(job.Music.Tracks[i].Output!)).Length / 4);
        Assert.DoesNotContain("Chapter", await TagsAsync(job.Music.Tracks[0].Output!));
    }

    [Fact]
    public async Task Lossy_image_is_cut_without_re_encoding()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Mp3");
        await ImageAsync(album, "Album.mp3", "-c:a", "libmp3lame", "-q:a", "2");
        File.WriteAllText(Path.Combine(album, "Album.cue"), CueText("Album.mp3"));
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Copy });
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        Assert.All(job.Music!.Tracks, t => Assert.EndsWith(".mp3", t.Output));
        Assert.Contains("nearest frame", job.Log);
        var r = await ProcessRunner.RunAsync(_tools!.Ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", job.Music.Tracks[1].Output!]);
        Assert.Equal((Start3 - Start2) / 44100.0, double.Parse(r.StdOut.Trim(), System.Globalization.CultureInfo.InvariantCulture), 1);
    }

    [Fact]
    public async Task A_sheet_longer_than_its_file_cuts_nothing()
    {
        if (_tools is null) return;
        var album = Path.Combine(_dir, "Wrong");
        await ImageAsync(album, "Album.flac", "-c:a", "flac");
        File.WriteAllText(Path.Combine(album, "Album.cue"), CueText("Album.flac").Replace("00:07:01", "00:59:00"));
        var job = await ConvertAsync(album, new MusicSettings { Format = MusicFormat.Flac });
        Assert.True(job.Status == JobStatus.Error, job.Message + "\n" + job.Log + string.Join("\n", job.Music!.Tracks.Select(t => t.Relative + " " + t.Status + " " + t.Message)));
        Assert.All(job.Music!.Tracks, t => { Assert.Equal(MusicTrackStatus.Error, t.Status); Assert.Contains("does not match", t.Message); });
        Assert.All(job.Music.Tracks, t => Assert.Null(t.Output));
    }
}
