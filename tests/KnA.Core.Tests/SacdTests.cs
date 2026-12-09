using System.Buffers.Binary;
using KnA.Core.Music;
using KnA.Core.Processing;
using KnA.Core.Queue;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Tests;

/// <summary>
/// Writes small SACD ISO images in the Scarlet Book layout libsacd reads (sacd-ripper's scarletbook.h): Master TOC at
/// sector 510 with its text, a stereo area (and optionally a 6-channel one) with track lists, track text and plain DSD
/// audio sectors (a first-order sigma-delta sine at 50 % modulation, i.e. SACD's 0 dB reference).
/// </summary>
internal static class SacdImageWriter
{
    private const int S = 2048, Frame = 4704;   // bytes per channel per 1/75 s frame (588 × 64 bits / 8)

    public sealed record Track(string Title, string? Performer, int Frames);

    public static void Write(string path, IReadOnlyList<Track> tracks, string album = "Synthetic Album", string artist = "KnA Tester",
        bool multichannel = false, bool damagedToc = false, bool dst = false)
    {
        const int tocSize = 6;
        int a1 = 544, a1b = a1 + tocSize, a2 = a1b + tocSize, a2b = a2 + tocSize;
        int audioStart = (multichannel ? a2b : a1b) + tocSize;
        var data = new Dictionary<int, byte[]>();
        int lsn = audioStart, t = 0;
        var starts = new List<int>(); var lens = new List<int>(); var tstarts = new List<int>();
        for (int i = 0; i < tracks.Count; i++)
        {
            var secs = AudioSectors(DsdFrames(tracks[i].Frames, 2, 440 * (i + 1)), t);
            starts.Add(lsn); lens.Add(secs.Count); tstarts.Add(t);
            foreach (var s in secs) data[lsn++] = s;
            t += tracks[i].Frames;
        }
        int audioEnd = lsn - 1, total = lsn + 10;

        var m = new byte[S];
        Ascii(m, 0, "SACDMTOC"); m[8] = 1; m[9] = 20;
        U16(m, 16, 1); U16(m, 18, 1);
        Ascii(m, 24, "KNA-0001".PadRight(16));
        U32(m, 64, (uint)a1); U32(m, 68, (uint)a1b);
        if (multichannel) { U32(m, 72, (uint)a2); U32(m, 76, (uint)a2b); U16(m, 86, tocSize); }
        U16(m, 84, tocSize);
        Ascii(m, 88, "KNA-0001".PadRight(16));
        U16(m, 120, 2026); m[122] = 12; m[123] = 9;
        m[128] = 1; Ascii(m, 136, "en"); m[138] = 2;
        var mt = new byte[S];
        Ascii(mt, 0, "SACDText");
        int pos = 64;
        foreach (var (off, val) in new[] { (16, album), (18, artist), (32, album), (34, artist) })
        {
            U16(mt, off, pos);
            var b = System.Text.Encoding.Latin1.GetBytes(val + "\0");
            b.CopyTo(mt, pos); pos += b.Length;
            while (pos % 4 != 0) pos++;
        }
        var empty = new byte[S]; Ascii(empty, 0, "SACDText");
        var man = new byte[S]; Ascii(man, 0, "SACD_Man");
        data[510] = m; data[511] = mt;
        for (int k = 2; k < 9; k++) data[510 + k] = empty;
        data[519] = man;

        byte[] Area(bool two)
        {
            var a = new byte[S];
            Ascii(a, 0, two ? "TWOCHTOC" : "MULCHTOC"); a[8] = 1; a[9] = 20;
            U16(a, 10, tocSize);
            U32(a, 16, 9408 * 75);
            a[20] = 4; a[21] = (byte)(dst ? 0 : 2);   // 64 fs; DST or DSD 3-in-14
            a[32] = (byte)(two ? 2 : 6); a[33] = (byte)(two ? 0 : 4 << 3); a[34] = a[32];
            a[64] = (byte)(t / 4500); a[65] = (byte)(t / 75 % 60); a[66] = (byte)(t % 75);
            a[69] = (byte)tracks.Count;
            U32(a, 72, (uint)audioStart); U32(a, 76, (uint)audioEnd);
            a[80] = 1; Ascii(a, 88, "en"); a[90] = 2;
            U16(a, 128, 5);
            var trl1 = new byte[S]; Ascii(trl1, 0, "SACDTRL1");
            var trl2 = new byte[S]; Ascii(trl2, 0, "SACDTRL2");
            for (int i = 0; i < tracks.Count; i++)
            {
                U32(trl1, 8 + 4 * i, (uint)starts[i]); U32(trl1, 8 + 1020 + 4 * i, (uint)lens[i]);
                Msf(trl2, 8 + 4 * i, tstarts[i]); Msf(trl2, 8 + 1020 + 4 * i, tracks[i].Frames);
            }
            var igl = new byte[2 * S]; Ascii(igl, 0, "SACD_IGL");
            Ascii(igl, 8, "ITKNA2600001");
            var tt = new byte[S]; Ascii(tt, 0, "SACDTTxt");
            int p = 8 + 2 * tracks.Count;
            while (p % 4 != 0) p++;
            for (int i = 0; i < tracks.Count; i++)
            {
                U16(tt, 8 + 2 * i, p);
                var items = new List<byte> { (byte)(tracks[i].Performer is null ? 1 : 2), 0, 0, 0 };
                items.AddRange(Item(1, tracks[i].Title));
                if (tracks[i].Performer is { } perf) items.AddRange(Item(2, perf));
                items.CopyTo(tt, p); p += items.Count;
            }
            return [.. a, .. trl1, .. trl2, .. igl, .. tt];
        }
        void Put(int first, byte[] area)
        {
            for (int k = 0; k < tocSize; k++) data[first + k] = area.AsSpan(k * S, S).ToArray();
        }
        Put(a1, Area(true)); Put(a1b, Area(true));
        if (damagedToc) data[a1] = new byte[S];   // the first copy unreadable: the backup is used
        if (multichannel) { Put(a2, Area(false)); Put(a2b, Area(false)); }

        using var f = File.Create(path);
        var zero = new byte[S];
        for (int k = 0; k < total; k++) f.Write(data.GetValueOrDefault(k, zero));
    }

    private static byte[] Item(byte type, string s)
    {
        var b = new List<byte> { type, 0x20 };
        b.AddRange(System.Text.Encoding.Latin1.GetBytes(s));
        b.Add(0);
        while (b.Count % 4 != 0) b.Add(0);
        return [.. b];
    }

    /// <summary>A first-order sigma-delta of a sine at half modulation, MSB first, channel-interleaved bytes.</summary>
    private static List<byte[]> DsdFrames(int frames, int ch, double freq)
    {
        var result = new List<byte[]>();
        var integ = new double[ch];
        long n = 0;
        for (int f = 0; f < frames; f++)
        {
            var buf = new byte[Frame * ch];
            for (int b = 0; b < Frame; b++)
            {
                var vals = new int[ch];
                for (int bit = 0; bit < 8; bit++)
                {
                    double x = 0.5 * Math.Sin(2 * Math.PI * freq * n++ / 2822400);
                    for (int c = 0; c < ch; c++)
                    {
                        double y = integ[c] >= 0 ? 1 : -1;
                        integ[c] += x - y;
                        vals[c] = (vals[c] << 1) | (y > 0 ? 1 : 0);
                    }
                }
                for (int c = 0; c < ch; c++) buf[b * ch + c] = (byte)vals[c];
            }
            result.Add(buf);
        }
        return result;
    }

    /// <summary>Plain DSD frames packed into audio sectors: a header byte, 2-byte packet infos, 3-byte frame timecodes, the data.</summary>
    private static List<byte[]> AudioSectors(List<byte[]> frames, int timecode)
    {
        var sectors = new List<byte[]>();
        int fi = 0, pos = 0, tc = timecode;
        while (fi < frames.Count)
        {
            var packets = new List<(bool Start, byte[] Data, int Tc)>();
            int room = S - 1;
            while (fi < frames.Count && packets.Count < 7)
            {
                bool start = pos == 0;
                int overhead = 2 + (start ? 3 : 0);
                if (room <= overhead) break;
                int take = Math.Min(Math.Min(frames[fi].Length - pos, room - overhead), 2045);
                packets.Add((start, frames[fi].AsSpan(pos, take).ToArray(), tc));
                room -= overhead + take;
                pos += take;
                if (pos == frames[fi].Length) { fi++; pos = 0; tc++; }
            }
            var s = new List<byte> { (byte)((packets.Count << 5) | (packets.Count(p => p.Start) << 2)) };
            foreach (var p in packets) { s.Add((byte)((p.Start ? 0x80 : 0) | (2 << 3) | (p.Data.Length >> 8))); s.Add((byte)(p.Data.Length & 0xFF)); }
            foreach (var p in packets.Where(p => p.Start)) { s.Add((byte)(p.Tc / 4500)); s.Add((byte)(p.Tc / 75 % 60)); s.Add((byte)(p.Tc % 75)); }
            foreach (var p in packets) s.AddRange(p.Data);
            var sector = new byte[S];
            s.CopyTo(sector);
            sectors.Add(sector);
        }
        return sectors;
    }

    private static void Ascii(byte[] a, int o, string s) { for (int i = 0; i < s.Length; i++) a[o + i] = (byte)s[i]; }
    private static void U16(byte[] a, int o, int v) => BinaryPrimitives.WriteUInt16BigEndian(a.AsSpan(o), (ushort)v);
    private static void U32(byte[] a, int o, uint v) => BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(o), v);
    private static void Msf(byte[] a, int o, int t) { a[o] = (byte)(t / 4500); a[o + 1] = (byte)(t / 75 % 60); a[o + 2] = (byte)(t % 75); }
}

public sealed class SacdTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kna-sacd-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly SacdImageWriter.Track[] Tracks = [new("Première Lumière", "Ensemble Uno", 20), new("Second Wind", null, 15)];

    private string Iso(string name = "Album.iso", bool multichannel = false, bool damaged = false, bool dst = false)
    {
        var p = Path.Combine(_dir, name);
        SacdImageWriter.Write(p, Tracks, album: "Synthetic Älbum", multichannel: multichannel, damagedToc: damaged, dst: dst);
        return p;
    }

    [Fact]
    public void Table_of_contents_is_read_with_text_times_and_tags()
    {
        var disc = SacdImage.Read(Iso());
        Assert.Equal("Synthetic Älbum", disc.AlbumTitle);
        Assert.Equal("KnA Tester", disc.AlbumArtist);
        Assert.Equal("KNA-0001", disc.CatalogNumber);
        Assert.Equal("2026-12-09", disc.Date);
        var area = Assert.Single(disc.Areas);
        Assert.Equal(SacdArea.Stereo, area.Kind);
        Assert.Equal(2, area.Channels);
        Assert.False(area.Dst);
        Assert.Equal(2, area.Tracks.Count);
        Assert.Equal("Première Lumière", area.Tracks[0].Title);
        Assert.Equal("Ensemble Uno", area.Tracks[0].Performer);
        Assert.Equal("ITKNA2600001", area.Tracks[0].Isrc);
        Assert.Equal(20, area.Tracks[0].Frames);
        Assert.Equal(20, area.Tracks[1].StartFrame);
        var tags = disc.Tags(area, area.Tracks[1]);
        Assert.Equal("Second Wind", tags["title"]);
        Assert.Equal("KnA Tester", tags["artist"]);   // no performer: the album artist
        Assert.Equal("2/2", tags["track"]);
        Assert.Equal("Synthetic Älbum", tags["album"]);
        Assert.Empty(disc.Notes);
    }

    [Fact]
    public void Damaged_toc_uses_the_backup_and_multichannel_and_dst_are_seen()
    {
        var disc = SacdImage.Read(Iso(multichannel: true, damaged: true, dst: true));
        Assert.Equal(2, disc.Areas.Count);
        Assert.Contains(disc.Notes, n => n.Contains("backup", StringComparison.Ordinal));
        var mch = disc.Area(SacdArea.Multichannel)!;
        Assert.Equal(6, mch.Channels);
        Assert.True(mch.Dst);
        Assert.Equal(SacdArea.Multichannel, disc.Pick(SacdArea.Multichannel)!.Kind);
    }

    [Fact]
    public void Not_a_sacd_and_damaged_images_are_said_plainly()
    {
        var other = Path.Combine(_dir, "Film.iso");
        File.WriteAllBytes(other, new byte[600 * 2048]);
        Assert.False(SacdImage.IsSacd(other));
        Assert.Throws<InvalidDataException>(() => SacdImage.Read(other));
        // a Master TOC whose areas are all gone
        var broken = Iso("Broken.iso");
        using (var f = new FileStream(broken, FileMode.Open))
        {
            foreach (var sector in new[] { 544, 550 }) { f.Position = sector * 2048L; f.Write(new byte[2048]); }
        }
        Assert.True(SacdImage.IsSacd(broken));
        var ex = Assert.Throws<InvalidDataException>(() => SacdImage.Read(broken));
        Assert.Contains("damaged", ex.Message, StringComparison.Ordinal);
        var tracks = MusicLibrary.SacdTracks(broken, SacdArea.Stereo);
        Assert.NotNull(Assert.Single(tracks).Sacd!.Problem);
        Assert.Equal(DropKind.Rejected, DropClassifier.Classify([broken], new QueueService(new SettingsStore(Path.Combine(_dir, "data")))).Items.Single().Kind);
    }

    [Fact]
    public void A_sacd_image_is_music_and_its_own_album()
    {
        var iso = Iso(multichannel: true);
        Assert.Null(Media.Discs.DiscSource.Detect(iso));
        Assert.Empty(Media.Discs.DiscSource.FindDiscs(_dir));
        var queue = new QueueService(new SettingsStore(Path.Combine(_dir, "data")));
        var item = DropClassifier.Classify([iso], queue).Items.Single();
        Assert.Equal(DropKind.Music, item.Kind);
        Assert.Equal(2, item.Tracks);
        Assert.Equal(DropKind.Music, DropClassifier.Classify([_dir], queue).Items.Single().Kind);
        var (root, files) = MusicLibrary.Albums([_dir]).Single();
        Assert.Equal(iso, root);
        var job = MusicLibrary.Create(root, files, new MusicSettings());
        Assert.Equal(["01 - Première Lumière.dsf", "02 - Second Wind.dsf"], job.Tracks.Select(t => t.Relative));
        Assert.All(job.Tracks, t => Assert.Equal(SacdArea.Stereo, t.Sacd!.Area));
        // the area follows the settings
        job.Settings = job.Settings with { SacdArea = SacdArea.Multichannel };
        Assert.True(job.FollowSacdArea());
        Assert.All(job.Tracks, t => Assert.Equal(SacdArea.Multichannel, t.Sacd!.Area));
        Assert.Equal("audio", Files.FileOperations.KindOf(iso, false));
        Assert.Equal(Path.Combine(_dir, "Album [FLAC]"), MusicPlanner.OutputRoot(job, null));
    }

    private static MusicSource Dsd(string path = "/tmp/x.dsf") => new()
    {
        Path = path, Container = "dsf", Codec = "dsd_lsbf_planar", SampleRate = 352800, Channels = 2, Bits = 32, SampleFormat = "fltp",
        Duration = TimeSpan.FromSeconds(10),
    };

    [Fact]
    public void Dsd_to_pcm_rate_low_pass_and_copy()
    {
        var flac = MusicPlanner.Plan(Dsd(), new MusicSettings(), "/o/a.flac", MusicEnvironment.Default);
        Assert.Equal(88200, flac.SampleRate);
        Assert.Equal(24, flac.Bits);
        var af = flac.Args[flac.Args.ToList().IndexOf("-af") + 1];
        Assert.DoesNotContain("cutoff", af);   // 44.1 kHz of band: below the 50 kHz edge
        Assert.DoesNotContain("volume", af);   // the level stays
        var hi = MusicPlanner.Plan(Dsd(), new MusicSettings { DsdRate = 176400 }, "/o/a.flac", MusicEnvironment.Default);
        Assert.Equal(176400, hi.SampleRate);
        Assert.Contains("aresample=176400:resampler=soxr:precision=28:cutoff=0.5669", hi.Args[hi.Args.ToList().IndexOf("-af") + 1]);
        Assert.Contains(hi.Notes, n => n.Contains("50 kHz", StringComparison.Ordinal));
        // a limit still lowers it; lossy formats take their own rates
        Assert.Equal(48000, MusicPlanner.Plan(Dsd(), new MusicSettings { Format = MusicFormat.Opus }, "/o/a.opus", MusicEnvironment.Default).SampleRate);
        var copy = MusicPlanner.Plan(Dsd(), new MusicSettings { Format = MusicFormat.Copy }, "/o/a.dsf", MusicEnvironment.Default);
        Assert.True(copy.CopyFile);
        Assert.Empty(copy.Args);
        Assert.Equal(".dsf", MusicPlanner.Extension(new MusicSettings { Format = MusicFormat.Copy }, "/a/Album.iso", Dsd()));
        Assert.Equal(".dff", MusicPlanner.Extension(new MusicSettings { Format = MusicFormat.Copy }, "/a/x.dff"));
    }

    // ------------------------------------------------------------ with sacd_extract and FFmpeg

    private async Task<QueueJob?> ConvertAsync(string iso, MusicSettings s)
    {
        var tools = FfmpegLocator.Locate(null, _dir);
        if (tools?.SacdExtract is null) return null;   // KNA_SACD_EXTRACT or a bundled copy needed
        var (root, files) = MusicLibrary.Albums([iso]).Single();
        var job = new QueueJob { SourcePath = root, Music = MusicLibrary.Create(root, files, s) };
        var ctx = new RunnerContext(tools, new AppSettings(), new SettingsStore(Path.Combine(_dir, "data")), new ProcessGroup(), _ => { });
        await JobRunner.RunAsync(job, ctx, CancellationToken.None);
        return job;
    }

    private static async Task<string> ProbeAsync(string file, string entries)
    {
        var tools = FfmpegLocator.Locate(null, Path.GetTempPath())!;
        var r = await ProcessRunner.RunAsync(tools.Ffprobe, ["-v", "error", "-show_entries", entries, "-of", "default=nw=1", file]);
        return r.StdOut;
    }

    [Fact]
    public async Task Sacd_tracks_become_flac_with_the_disc_text_at_their_level()
    {
        var job = await ConvertAsync(Iso(), new MusicSettings { ReplayGain = MusicGain.Compute });
        if (job is null) return;
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        var t = job.Music!.Tracks;
        Assert.Equal(Path.Combine(_dir, "Album [FLAC]", "01 - Première Lumière.flac"), t[0].Output);
        var info = await ProbeAsync(t[0].Output!, "stream=sample_rate,bits_per_raw_sample,channels:format=duration:format_tags");
        Assert.Contains("sample_rate=88200", info);
        Assert.Contains("bits_per_raw_sample=24", info);
        Assert.Contains("TAG:TITLE=Première Lumière", info, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TAG:ARTIST=Ensemble Uno", info, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TAG:ALBUM=Synthetic Älbum", info, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("REPLAYGAIN_ALBUM_GAIN", info, StringComparison.OrdinalIgnoreCase);
        var duration = double.Parse(info.Split('\n').First(l => l.StartsWith("duration=", StringComparison.Ordinal))[9..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(duration, 20 / 75.0 - 0.002, 20 / 75.0 + 0.002);
        // SACD's 0 dB (half modulation) comes out at −6 dBFS: the level is not changed
        var tools = FfmpegLocator.Locate(null, _dir)!;
        var r = await ProcessRunner.RunAsync(tools.Ffmpeg, ["-hide_banner", "-nostdin", "-i", t[0].Output!, "-af", "atrim=start=0.05,astats=measure_overall=Peak_level:measure_perchannel=none", "-f", "null", "-"]);
        var peak = double.Parse(r.StdErr.Split('\n').Last(l => l.Contains("Peak level dB", StringComparison.Ordinal)).Split(':')[^1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(peak, -7.5, -4.5);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "data"), "*.dsf", SearchOption.AllDirectories));   // no extracted DSF left behind
    }

    [Fact]
    public async Task Sacd_copy_keeps_dsd_as_dsf()
    {
        var job = await ConvertAsync(Iso(), new MusicSettings { Format = MusicFormat.Copy });
        if (job is null) return;
        Assert.True(job.Status == JobStatus.Done, job.Message + "\n" + job.Log);
        var output = job.Music!.Tracks[1].Output!;
        Assert.Equal(Path.Combine(_dir, "Album [Copy]", "02 - Second Wind.dsf"), output);
        Assert.Equal("DSD "u8.ToArray(), File.ReadAllBytes(output)[..4]);
        Assert.Contains("codec_name=dsd_lsbf_planar", await ProbeAsync(output, "stream=codec_name"));
    }
}
