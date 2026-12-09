using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using KnA.Core.Processing;

namespace KnA.Core.Music;

/// <summary>
/// The loudness of a track: its 400 ms momentary loudness every 100 ms (the gating blocks of ITU-R BS.1770, as
/// FFmpeg's ebur128 filter integrates them), the integrated loudness gated from them, and the sample peak (linear).
/// </summary>
public sealed record MusicLoudness(IReadOnlyList<double> Blocks, double Peak)
{
    /// <summary>ReplayGain 2.0's reference loudness (rsgain's README: "-18 LUFS target loudness").</summary>
    public const double ReplayGainReference = -18;
    /// <summary>RFC 7845 §5.2.1: R128_TRACK_GAIN / R128_ALBUM_GAIN normalise to EBU R128's −23 LUFS.</summary>
    public const double R128Reference = -23;

    public double Integrated => Integrate(Blocks);

    /// <summary>An album: every block of its tracks gated together (not an average of the tracks' values), the highest peak.</summary>
    public static MusicLoudness Album(IEnumerable<MusicLoudness> tracks)
    {
        var list = tracks.ToList();
        return new MusicLoudness(list.SelectMany(t => t.Blocks).ToList(), list.Count == 0 ? 0 : list.Max(t => t.Peak));
    }

    /// <summary>
    /// BS.1770-4 gating: blocks below −70 LUFS dropped, then those more than 10 LU below the mean of the rest; the
    /// integrated loudness is the mean power of what is left. −∞ for silence.
    /// </summary>
    public static double Integrate(IEnumerable<double> blocks)
    {
        static double Power(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);
        static double Lufs(double power) => -0.691 + 10 * Math.Log10(power);
        var loud = blocks.Where(b => !double.IsNaN(b) && b >= -70).ToList();
        if (loud.Count == 0) return double.NegativeInfinity;
        double relative = Lufs(loud.Average(Power)) - 10;
        var kept = loud.Where(b => b >= relative).ToList();
        return kept.Count == 0 ? double.NegativeInfinity : Lufs(kept.Average(Power));
    }

    /// <summary>
    /// The filters that measure: the track's own cut (CUE) and downmix first, as the conversion does them, then
    /// astats for the sample peak (before ebur128, whose 100 ms frames leave out the last partial one) and ebur128 with
    /// its per-frame metadata printed (FFmpeg's filters.texi: ebur128 "metadata", ametadata "print").
    /// </summary>
    public static string Filter(MusicSource src, int channels)
    {
        var f = new List<string>();
        if (src.Segment is { } seg) f.Add(seg.Filter);
        if (channels > 0 && channels < src.Channels) f.Add("aformat=channel_layouts=" + (channels == 1 ? "mono" : "stereo"));
        f.Add("astats=measure_perchannel=none:measure_overall=Peak_level");
        f.Add("ebur128=metadata=1");
        f.Add("ametadata=mode=print:key=lavfi.r128.M");
        return string.Join(",", f);
    }

    public static async Task<MusicLoudness> MeasureAsync(string ffmpeg, MusicSource src, int channels, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-nostats", "-v", "info", "-i", src.Path,
            "-map", "0:" + src.AudioIndex.ToString(CultureInfo.InvariantCulture), "-vn", "-af", Filter(src, channels), "-f", "null", "-"],
            timeout: TimeSpan.FromHours(2), ct: ct);
        if (r.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.StdErr) ? "ffmpeg failed." : r.StdErr.Trim().Split('\n')[^1]);
        return Parse(r.StdErr);
    }

    /// <summary>Reads ametadata's "lavfi.r128.M=…" lines and astats' "Peak level dB: …".</summary>
    public static MusicLoudness Parse(string log)
    {
        var blocks = new List<double>();
        double peakDb = double.NegativeInfinity;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.Trim();
            int m = line.IndexOf("lavfi.r128.M=", StringComparison.Ordinal);
            if (m >= 0)
            {
                var v = line[(m + 13)..].Trim();
                blocks.Add(double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NegativeInfinity);
                continue;
            }
            int p = line.IndexOf("Peak level dB:", StringComparison.Ordinal);
            if (p >= 0 && double.TryParse(line[(p + 14)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var db)) peakDb = db;
        }
        return new MusicLoudness(blocks, double.IsNegativeInfinity(peakDb) ? 0 : Math.Pow(10, peakDb / 20));
    }

    // ---------------------------------------------------------------- tags

    public static readonly string[] GainKeys =
        ["REPLAYGAIN_TRACK_GAIN", "REPLAYGAIN_TRACK_PEAK", "REPLAYGAIN_ALBUM_GAIN", "REPLAYGAIN_ALBUM_PEAK", "R128_TRACK_GAIN", "R128_ALBUM_GAIN"];

    /// <summary>
    /// The gain that brings <paramref name="lufs"/> to <paramref name="reference"/>; a positive gain is lowered so the
    /// peak does not pass full scale (rsgain's default clipping protection: "for positive gain values only (0 dB max peak)").
    /// </summary>
    public static double Gain(double lufs, double peak, double reference)
    {
        if (double.IsNegativeInfinity(lufs)) return 0;
        double gain = reference - lufs;
        if (gain > 0 && peak > 0) gain = Math.Min(gain, Math.Max(0, -20 * Math.Log10(peak)));
        return gain;
    }

    public static string Db(double gain) => gain.ToString("0.00", CultureInfo.InvariantCulture) + " dB";
    public static string PeakText(double peak) => peak.ToString("0.000000", CultureInfo.InvariantCulture);

    /// <summary>Q7.8 fixed point (RFC 7845: an integer from −32768 to 32767).</summary>
    public static string Q78(double db) => Math.Clamp((int)Math.Round(db * 256), -32768, 32767).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The tags of a measured track: REPLAYGAIN_* (ReplayGain 2.0, −18 LUFS, sample peak) for every format but Opus,
    /// which gets RFC 7845's R128_TRACK_GAIN / R128_ALBUM_GAIN (−23 LUFS, no peak) and none of the REPLAYGAIN_* ones.
    /// <paramref name="applied"/> is a gain already put into the audio (normalisation): the tags tell what is left.
    /// Keys with an empty value are removed from the output.
    /// </summary>
    public static Dictionary<string, string> Tags(MusicLoudness track, MusicLoudness? album, MusicFormat format, double applied)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in GainKeys) tags[k] = "";
        double factor = Math.Pow(10, applied / 20);
        double ti = track.Integrated + applied, tp = track.Peak * factor;
        double? ai = album is null ? null : album.Integrated + applied;
        double ap = (album?.Peak ?? 0) * factor;
        if (format == MusicFormat.Opus)
        {
            // no clipping protection here: RFC 7845's gains are plain normalisation, peaks are not part of it
            if (!double.IsNegativeInfinity(ti)) tags["R128_TRACK_GAIN"] = Q78(R128Reference - ti);
            if (ai is { } a && !double.IsNegativeInfinity(a)) tags["R128_ALBUM_GAIN"] = Q78(R128Reference - a);
            return tags;
        }
        tags["REPLAYGAIN_TRACK_GAIN"] = Db(Gain(ti, tp, ReplayGainReference));
        tags["REPLAYGAIN_TRACK_PEAK"] = PeakText(tp);
        if (ai is { } al)
        {
            tags["REPLAYGAIN_ALBUM_GAIN"] = Db(Gain(al, ap, ReplayGainReference));
            tags["REPLAYGAIN_ALBUM_PEAK"] = PeakText(ap);
        }
        return tags;
    }

    /// <summary>
    /// Tags carried over to another format: REPLAYGAIN_* gains become R128_* for Opus (−5 dB: −18 → −23 LUFS) and back
    /// for the others (the peaks are not in R128 tags, so they are left out). Null when nothing needs changing.
    /// </summary>
    public static Dictionary<string, string>? Carried(IReadOnlyDictionary<string, string> source, MusicFormat format)
    {
        string? Get(string k) => source.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        static double? ParseDb(string? v) => v is not null && double.TryParse(v.Replace("dB", "", StringComparison.OrdinalIgnoreCase).Trim(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        static double? ParseQ(string? v) => v is not null && int.TryParse(v.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var q) ? q / 256.0 : null;
        const double shift = R128Reference - ReplayGainReference;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (format == MusicFormat.Opus)
        {
            if (Get("R128_TRACK_GAIN") is null && ParseDb(Get("REPLAYGAIN_TRACK_GAIN")) is { } tg) tags["R128_TRACK_GAIN"] = Q78(tg + shift);
            if (Get("R128_ALBUM_GAIN") is null && ParseDb(Get("REPLAYGAIN_ALBUM_GAIN")) is { } ag) tags["R128_ALBUM_GAIN"] = Q78(ag + shift);
            if (GainKeys.Take(4).Any(k => Get(k) is not null)) foreach (var k in GainKeys.Take(4)) tags[k] = "";
        }
        else
        {
            if (Get("REPLAYGAIN_TRACK_GAIN") is null && ParseQ(Get("R128_TRACK_GAIN")) is { } tg) tags["REPLAYGAIN_TRACK_GAIN"] = Db(tg - shift);
            if (Get("REPLAYGAIN_ALBUM_GAIN") is null && ParseQ(Get("R128_ALBUM_GAIN")) is { } ag) tags["REPLAYGAIN_ALBUM_GAIN"] = Db(ag - shift);
            if (Get("R128_TRACK_GAIN") is not null || Get("R128_ALBUM_GAIN") is not null) { tags["R128_TRACK_GAIN"] = ""; tags["R128_ALBUM_GAIN"] = ""; }
        }
        return tags.Count == 0 ? null : tags;
    }

    /// <summary>Every gain tag removed.</summary>
    public static Dictionary<string, string> Removed() => GainKeys.ToDictionary(k => k, _ => "", StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// iTunes "freeform" tags (----:com.apple.iTunes:NAME) written into an MP4 / M4A file FFmpeg has made, which keeps
/// only the tags it knows (movenc.c writes no custom keys but disc_subtitle). The atoms are the ones movenc.c's
/// mov_write_freeform_tag writes: "----" holding "mean" and "name" (4 zero flag bytes each) and a "data" atom of
/// type 1 (UTF-8). They go at the end of moov/udta/meta/ilst; the file must have its moov after the media data
/// (FFmpeg's default without +faststart), so no chunk offset moves.
/// </summary>
public static class Mp4Freeform
{
    public static bool Write(string path, IReadOnlyDictionary<string, string> tags)
    {
        var values = tags.Where(t => t.Value.Length > 0).ToList();
        if (values.Count == 0) return true;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        // top-level boxes: find moov, and check that no mdat comes after it
        long pos = 0, moovPos = -1, moovSize = 0;
        bool mdatAfter = false;
        Span<byte> h = stackalloc byte[8];
        while (pos + 8 <= fs.Length)
        {
            fs.Position = pos;
            fs.ReadExactly(h);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            var type = System.Text.Encoding.ASCII.GetString(h[4..]);
            if (size == 1) { Span<byte> l = stackalloc byte[8]; fs.ReadExactly(l); size = (long)BinaryPrimitives.ReadUInt64BigEndian(l); }
            else if (size == 0) size = fs.Length - pos;
            if (size < 8) return false;
            if (type == "moov") { moovPos = pos; moovSize = size; }
            else if (type == "mdat" && moovPos >= 0) mdatAfter = true;
            pos += size;
        }
        if (moovPos < 0 || mdatAfter || moovSize > int.MaxValue) return false;
        var moov = new byte[moovSize];
        fs.Position = moovPos;
        fs.ReadExactly(moov);
        var tail = new byte[fs.Length - moovPos - moovSize];
        fs.ReadExactly(tail);

        // the path moov → udta → meta (a full box: 4 more bytes) → ilst
        var chain = new List<int> { 0 };
        int Find(int parent, int parentSize, int headerExtra, string name)
        {
            int p = parent + 8 + headerExtra, end = parent + parentSize;
            while (p + 8 <= end)
            {
                int s = (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(p));
                if (s < 8 || p + s > end) return -1;
                if (System.Text.Encoding.ASCII.GetString(moov, p + 4, 4) == name) return p;
                p += s;
            }
            return -1;
        }
        int Size(int at) => (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(at));
        int udta = Find(0, moov.Length, 0, "udta");
        if (udta < 0) return false;
        int meta = Find(udta, Size(udta), 0, "meta");
        if (meta < 0) return false;
        int ilst = Find(meta, Size(meta), 4, "ilst");
        if (ilst < 0) return false;

        using var add = new MemoryStream();
        foreach (var (name, value) in values) add.Write(Atom(name, value));
        var extra = add.ToArray();
        int insertAt = ilst + Size(ilst);
        var updated = new byte[moov.Length + extra.Length];
        moov.AsSpan(0, insertAt).CopyTo(updated);
        extra.CopyTo(updated, insertAt);
        moov.AsSpan(insertAt).CopyTo(updated.AsSpan(insertAt + extra.Length));
        foreach (var at in new[] { 0, udta, meta, ilst })
            BinaryPrimitives.WriteUInt32BigEndian(updated.AsSpan(at), (uint)(Size(at) + extra.Length));
        fs.Position = moovPos;
        fs.Write(updated);
        fs.Write(tail);
        fs.SetLength(fs.Position);
        return true;
    }

    private static byte[] Atom(string name, string value)
    {
        var mean = System.Text.Encoding.ASCII.GetBytes("com.apple.iTunes");
        var n = System.Text.Encoding.UTF8.GetBytes(name);
        var v = System.Text.Encoding.UTF8.GetBytes(value);
        int size = 8 + (12 + mean.Length) + (12 + n.Length) + (16 + v.Length);
        var b = new byte[size];
        int p = 0;
        void U32(int x) { BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(p), (uint)x); p += 4; }
        void Raw(ReadOnlySpan<byte> x) { x.CopyTo(b.AsSpan(p)); p += x.Length; }
        U32(size); Raw("----"u8);
        U32(12 + mean.Length); Raw("mean"u8); U32(0); Raw(mean);
        U32(12 + n.Length); Raw("name"u8); U32(0); Raw(n);
        U32(16 + v.Length); Raw("data"u8); U32(1); U32(0); Raw(v);
        return b;
    }
}

/// <summary>What the loudness step gives a track: a gain put into the audio (normalisation, 0 for none) and the volume tags to write (an empty value removes one).</summary>
public sealed record MusicLevel(double GainDb, IReadOnlyDictionary<string, string> Tags);
