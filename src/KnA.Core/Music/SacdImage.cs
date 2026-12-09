using System.Buffers.Binary;
using KnA.Core.Localization;

namespace KnA.Core.Music;

/// <summary>Which audio area of a SACD is converted.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SacdArea>))]
public enum SacdArea
{
    /// <summary>The 2-channel area (every SACD has one, nearly always).</summary>
    Stereo,
    /// <summary>The multichannel area (5 or 6 channels), when the disc has one.</summary>
    Multichannel,
}

/// <summary>One track of an audio area: its number, times (SACD frames, 75 per second) and text.</summary>
public sealed record SacdTrack(int Number, long StartFrame, long Frames, string? Title, string? Performer, string? Composer, string? Songwriter,
    string? Arranger, string? Isrc)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Frames / (double)SacdImage.FramesPerSecond);
}

/// <summary>An audio area of a SACD: stereo or multichannel, plain DSD or DST-compressed.</summary>
public sealed record SacdAreaInfo(SacdArea Kind, int Channels, bool Dst, int SampleRate, IReadOnlyList<SacdTrack> Tracks)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Tracks.Sum(t => t.Frames) / (double)SacdImage.FramesPerSecond);
}

/// <summary>
/// Reads the table of contents of a SACD ISO image (Scarlet Book layout as implemented by the sacd-ripper project's
/// libsacd, scarletbook.h / scarletbook_read.c): the Master TOC at sector 510 ("SACDMTOC": album and disc text,
/// catalogue number, date, where the area TOCs are), and each Area TOC ("TWOCHTOC" / "MULCHTOC": channels, DSD or DST,
/// track list with times, track text). Every number is big-endian; sectors are 2048 bytes. Only the table is read
/// here — the audio itself is extracted by sacd_extract (<see cref="MusicRunner"/>), which also decodes DST.
/// </summary>
public sealed class SacdImage
{
    public const int SectorSize = 2048;
    public const int MasterTocSector = 510;
    public const int FramesPerSecond = 75;
    private const int MasterTocSectors = 10;

    public required string Path { get; init; }
    public string? AlbumTitle { get; init; }
    public string? AlbumArtist { get; init; }
    public string? DiscTitle { get; init; }
    public string? DiscArtist { get; init; }
    public string? Publisher { get; init; }
    public string? Copyright { get; init; }
    public string? CatalogNumber { get; init; }
    /// <summary>"2026-12-09", "2026-12" or "2026"; null when the disc has none.</summary>
    public string? Date { get; init; }
    public int AlbumSetSize { get; init; } = 1;
    public int AlbumSequence { get; init; } = 1;
    public IReadOnlyList<SacdAreaInfo> Areas { get; init; } = [];
    /// <summary>Things worth saying about the image (a damaged TOC read from its backup copy…).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public SacdAreaInfo? Area(SacdArea kind) => Areas.FirstOrDefault(a => a.Kind == kind);

    /// <summary>The area KnA converts: the one asked for, or the other when the disc has only that one.</summary>
    public SacdAreaInfo? Pick(SacdArea wanted) => Area(wanted) ?? Areas.FirstOrDefault();

    /// <summary>An .iso whose sector 510 starts with "SACDMTOC" (a DVD / Blu-ray image has none: it stays a video disc).</summary>
    public static bool IsSacd(string path)
    {
        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
            if (f.Length < (long)(MasterTocSector + 1) * SectorSize) return false;
            f.Position = (long)MasterTocSector * SectorSize;
            Span<byte> id = stackalloc byte[8];
            return f.ReadAtLeast(id, 8, throwOnEndOfStream: false) == 8 && id.SequenceEqual("SACDMTOC"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Reads the TOC; throws <see cref="InvalidDataException"/> with a plain reason when it is not a SACD or is damaged.</summary>
    public static SacdImage Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(f, path);
    }

    public static SacdImage Read(Stream f, string path)
    {
        long sectors = f.Length / SectorSize;
        var master = ReadSectors(f, MasterTocSector, MasterTocSectors)
                     ?? throw new InvalidDataException(L.T("Not a SACD image: the file is too short."));
        if (!Id(master, 0, "SACDMTOC")) throw new InvalidDataException(L.T("Not a SACD image (no SACD table of contents)."));
        int major = master[8], minor = master[9];
        // libsacd reads discs up to Scarlet Book 1.20; newer ones are said but still tried
        var notes = new List<string>();
        if (major > 1 || (major == 1 && minor > 20)) notes.Add(L.T("SACD table of contents version {0}.{1}: newer than the ones known (1.20).", major, minor));

        int setSize = BinaryPrimitives.ReadUInt16BigEndian(master.AsSpan(16)), sequence = BinaryPrimitives.ReadUInt16BigEndian(master.AsSpan(18));
        string? catalog = Ascii(master, 24, 16);
        uint a1t1 = U32(master, 64), a1t2 = U32(master, 68), a2t1 = U32(master, 72), a2t2 = U32(master, 76);
        int a1Size = BinaryPrimitives.ReadUInt16BigEndian(master.AsSpan(84)), a2Size = BinaryPrimitives.ReadUInt16BigEndian(master.AsSpan(86));
        int year = BinaryPrimitives.ReadUInt16BigEndian(master.AsSpan(120)), month = master[122], day = master[123];
        string? date = year is >= 1900 and < 2200
            ? month is >= 1 and <= 12 ? day is >= 1 and <= 31 ? $"{year:0000}-{month:00}-{day:00}" : $"{year:0000}-{month:00}" : $"{year:0000}"
            : null;
        int charset = master[128] > 0 ? master[136 + 2] & 0x07 : 2;

        // Master_Text of the first text channel (the second sector of the Master TOC)
        string? album = null, artist = null, publisher = null, copyright = null, discTitle = null, discArtist = null;
        if (Id(master, SectorSize, "SACDText"))
        {
            string? Text(int ptrOffset)
            {
                var mt = master.AsSpan(SectorSize, SectorSize);
                int p = BinaryPrimitives.ReadUInt16BigEndian(mt[ptrOffset..]);
                return p is > 0 and < SectorSize ? Decode(mt[p..], charset) : null;
            }
            album = Text(16); artist = Text(18); publisher = Text(20); copyright = Text(22);
            discTitle = Text(32); discArtist = Text(34);
        }

        var areas = new List<SacdAreaInfo>();
        foreach (var (toc1, toc2, size, label) in new[] { (a1t1, a1t2, a1Size, "2"), (a2t1, a2t2, a2Size, "M") })
        {
            if (toc1 == 0 && toc2 == 0) continue;
            SacdAreaInfo? area = null;
            string? problem = null;
            foreach (var start in new[] { toc1, toc2 }.Where(s => s > 0).Distinct())
            {
                try
                {
                    if (size is < 1 or > 64) throw new InvalidDataException("size");
                    if (start + size > sectors) throw new InvalidDataException("past the end");
                    area = ReadArea(ReadSectors(f, start, size) ?? throw new InvalidDataException("unreadable"), size);
                    if (start != toc1) notes.Add(L.T("The SACD's {0} table of contents is damaged: its backup copy was used.",
                        label == "2" ? L.T("stereo") : L.T("multichannel")));
                    break;
                }
                catch (InvalidDataException ex) { problem = ex.Message; }
            }
            if (area is not null) areas.Add(area);
            else notes.Add(L.T("The SACD's {0} area cannot be read (damaged table of contents: {1}).", label == "2" ? L.T("stereo") : L.T("multichannel"), problem ?? "?"));
        }
        if (areas.Count == 0) throw new InvalidDataException(L.T("The SACD image is damaged: none of its audio areas can be read."));
        return new SacdImage
        {
            Path = path, AlbumTitle = album, AlbumArtist = artist, DiscTitle = discTitle, DiscArtist = discArtist, Publisher = publisher,
            Copyright = copyright, CatalogNumber = catalog, Date = date, AlbumSetSize = Math.Max(1, setSize), AlbumSequence = Math.Max(1, sequence),
            Areas = areas, Notes = notes,
        };
    }

    private static SacdAreaInfo ReadArea(byte[] a, int size)
    {
        bool two = Id(a, 0, "TWOCHTOC");
        if (!two && !Id(a, 0, "MULCHTOC")) throw new InvalidDataException("no TWOCHTOC / MULCHTOC signature");
        int fsCode = a[20];
        int frameFormat = a[21] & 0x0F;
        int channels = a[32];
        int speakers = a[33] >> 3;
        int trackCount = a[69];
        int textChannels = a[80];
        int charset = textChannels > 0 ? a[88 + 2] & 0x07 : 2;
        int trackTextPtr = BinaryPrimitives.ReadUInt16BigEndian(a.AsSpan(128));
        if (trackCount is < 1 or > 255) throw new InvalidDataException("no tracks");
        if (channels is not (2 or 5 or 6)) throw new InvalidDataException("channels " + channels);

        var starts = new long[trackCount];
        var frames = new long[trackCount];
        var isrc = new string?[trackCount];
        var text = new Dictionary<int, string>[trackCount];
        bool list2 = false;
        int s = 1;
        while (s < size)
        {
            int o = s * SectorSize;
            if (Id(a, o, "SACDTRL1")) { s++; continue; }
            if (Id(a, o, "SACDTRL2"))
            {
                for (int i = 0; i < trackCount; i++)
                {
                    starts[i] = TimeFrames(a, o + 8 + 4 * i);
                    frames[i] = TimeFrames(a, o + 8 + 1020 + 4 * i);
                }
                list2 = true;
                s++;
                continue;
            }
            if (Id(a, o, "SACD_IGL"))
            {
                for (int i = 0; i < trackCount; i++) isrc[i] = Ascii(a, o + 8 + 12 * i, 12);
                s += 2;
                continue;
            }
            if (Id(a, o, "SACD_ACC")) { s += 32; continue; }
            if (trackTextPtr != 0 && Id(a, o, "SACDTTxt"))
            {
                // only the first text channel, as libsacd; one sector per channel
                if (text[0] is null) ReadTrackText(a.AsSpan(o, SectorSize), trackCount, charset, text);
                s++;
                continue;
            }
            break;
        }
        if (!list2) throw new InvalidDataException("no track list");
        var tracks = new List<SacdTrack>();
        for (int i = 0; i < trackCount; i++)
        {
            var t = text[i] ?? [];
            tracks.Add(new SacdTrack(i + 1, starts[i], frames[i], t.GetValueOrDefault(1), t.GetValueOrDefault(2), t.GetValueOrDefault(4),
                t.GetValueOrDefault(3), t.GetValueOrDefault(5), string.IsNullOrWhiteSpace(isrc[i]) ? null : isrc[i]));
        }
        // FS code 4 = 64 × 44.1 kHz (2.8224 MHz), the only rate of the Scarlet Book
        if (fsCode != 4) throw new InvalidDataException("sampling frequency code " + fsCode);
        const int rate = 2822400;
        _ = speakers;
        return new SacdAreaInfo(two ? SacdArea.Stereo : SacdArea.Multichannel, channels, frameFormat == 0, rate, tracks);
    }

    /// <summary>Track_Text: a pointer per track to N items of {type, 0x20, string, padding to 4 bytes}.</summary>
    private static void ReadTrackText(ReadOnlySpan<byte> sector, int trackCount, int charset, Dictionary<int, string>[] text)
    {
        for (int i = 0; i < trackCount; i++)
        {
            var d = new Dictionary<int, string>();
            text[i] = d;
            int p = BinaryPrimitives.ReadUInt16BigEndian(sector[(8 + 2 * i)..]);
            if (p <= 0 || p + 4 >= sector.Length) continue;
            int items = sector[p];
            p += 4;
            for (int j = 0; j < items && p + 2 < sector.Length; j++)
            {
                int type = sector[p];
                p += 2;
                int end = sector[p..].IndexOf((byte)0);
                if (end < 0) end = sector.Length - p;
                if (end > 0 && Decode(sector.Slice(p, end), charset) is { } v) d.TryAdd(type, v);
                p += end;
                while (p < sector.Length && sector[p] == 0) p++;   // terminator and padding
            }
        }
    }

    private static long TimeFrames(byte[] a, int o) => a[o] * 60L * FramesPerSecond + a[o + 1] * (long)FramesPerSecond + a[o + 2];

    /// <summary>A zero-terminated Special_String in the text channel's character set (1 ISO 646, 2 ISO 8859-1, 3 Shift-JIS, 4 KS C 5601, 5 GB 2312, 6 Big5, 7 ISO 8859-1).</summary>
    internal static string? Decode(ReadOnlySpan<byte> bytes, int charset)
    {
        int end = bytes.IndexOf((byte)0);
        if (end >= 0) bytes = bytes[..end];
        if (bytes.IsEmpty) return null;
        int codePage = charset switch { 3 => 932, 4 => 949, 5 => 936, 6 => 950, _ => 28591 };
        System.Text.Encoding enc;
        try { enc = codePage == 28591 ? System.Text.Encoding.Latin1 : System.Text.CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? System.Text.Encoding.Latin1; }
        catch (ArgumentException) { enc = System.Text.Encoding.Latin1; }
        // control characters some discs carry inside names are spaces (libsacd does the same)
        var s = new string(enc.GetString(bytes).Select(c => c < ' ' ? ' ' : c).ToArray()).Trim();
        return s.Length == 0 ? null : s;
    }

    private static string? Ascii(byte[] a, int o, int n)
    {
        var s = new string(a.AsSpan(o, n).ToArray().Select(b => b is >= 32 and < 127 ? (char)b : ' ').ToArray()).Trim();
        return s.Length == 0 ? null : s;
    }

    private static uint U32(byte[] a, int o) => BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(o));

    private static bool Id(byte[] a, int o, string id)
    {
        if (o + id.Length > a.Length) return false;
        for (int i = 0; i < id.Length; i++) if (a[o + i] != id[i]) return false;
        return true;
    }

    private static byte[]? ReadSectors(Stream f, long first, int count)
    {
        long pos = first * SectorSize;
        if (pos + (long)count * SectorSize > f.Length) return null;
        var buf = new byte[count * SectorSize];
        f.Position = pos;
        return f.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false) == buf.Length ? buf : null;
    }

    /// <summary>The tags of a track as KnA writes them (sacd_extract's own DSF tags, read by ffprobe, may differ by tool version).</summary>
    public IReadOnlyDictionary<string, string> Tags(SacdAreaInfo area, SacdTrack t)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Set(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) tags[k] = v.Trim(); }
        Set("album", AlbumTitle ?? DiscTitle);
        Set("album_artist", AlbumArtist ?? DiscArtist);
        Set("artist", t.Performer ?? AlbumArtist ?? DiscArtist);
        Set("title", t.Title);
        Set("composer", t.Composer ?? t.Songwriter);
        Set("date", Date);
        Set("publisher", Publisher);
        Set("copyright", Copyright);
        Set("catalognumber", CatalogNumber);
        Set("isrc", t.Isrc);
        tags["track"] = t.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + area.Tracks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        tags["disc"] = AlbumSequence.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + AlbumSetSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return tags;
    }
}
