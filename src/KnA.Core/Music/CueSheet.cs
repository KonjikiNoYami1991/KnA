using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace KnA.Core.Music;

/// <summary>
/// A CUE sheet: the album's text (title, performer, REM lines) and its files, each with the tracks whose INDEX 01
/// falls in it. Positions are CD frames (1/75 s) for a text sheet, samples for a FLAC CUESHEET block
/// (<see cref="PositionsPerSecond"/> = 0). Format: the CDRWIN cue sheet as documented in CUETools' and libFLAC's
/// references (FILE / TRACK / INDEX / PREGAP / POSTGAP / REM / CATALOG / ISRC / PERFORMER / TITLE / SONGWRITER).
/// </summary>
public sealed class CueSheet
{
    public string? Title { get; set; }
    public string? Performer { get; set; }
    public string? Songwriter { get; set; }
    public string? Catalog { get; set; }
    /// <summary>REM lines ("GENRE", "DATE", "DISCNUMBER", "REPLAYGAIN_ALBUM_GAIN"…), upper-case keys.</summary>
    public Dictionary<string, string> Rem { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The FILE entries, in order: the name as the sheet writes it.</summary>
    public List<string> Files { get; } = [];
    public List<CueTrack> Tracks { get; } = [];
    /// <summary>Positions per second: 75 (CD frames) for a text sheet, 0 for samples (FLAC CUESHEET block).</summary>
    public int PositionsPerSecond { get; set; } = 75;
    /// <summary>The text encoding the sheet was read with ("utf-8", "windows-1252", "shift_jis"…).</summary>
    public string Encoding { get; set; } = "utf-8";

    public IEnumerable<CueTrack> AudioTracks => Tracks.Where(t => t.Audio);

    public static bool IsCueFile(string path) => Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a .cue file: its encoding detected (<see cref="CueText.Decode"/>), not assumed.</summary>
    public static CueSheet Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = CueText.Decode(bytes, out var enc);
        var sheet = Parse(text);
        sheet.Encoding = enc;
        return sheet;
    }

    public static CueSheet Parse(string text)
    {
        var sheet = new CueSheet();
        CueTrack? track = null;
        int file = -1;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            var (cmd, rest) = Split(line);
            switch (cmd.ToUpperInvariant())
            {
                case "FILE":
                    sheet.Files.Add(FileName(rest));
                    file = sheet.Files.Count - 1;
                    break;
                case "TRACK":
                {
                    var (num, type) = Split(rest);
                    track = new CueTrack
                    {
                        Number = int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : sheet.Tracks.Count + 1,
                        Audio = type.Trim().Equals("AUDIO", StringComparison.OrdinalIgnoreCase),
                    };
                    sheet.Tracks.Add(track);
                    break;
                }
                case "INDEX" when track is not null && file >= 0:
                {
                    var (num, time) = Split(rest);
                    if (int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && Frames(time) is { } f)
                        track.Indexes[n] = new CueIndex(file, f);
                    break;
                }
                case "PREGAP" when track is not null: track.Pregap = Frames(rest); break;
                case "POSTGAP" when track is not null: track.Postgap = Frames(rest); break;
                case "ISRC" when track is not null: track.Isrc = Value(rest); break;
                case "TITLE": if (track is null) sheet.Title = Value(rest); else track.Title = Value(rest); break;
                case "PERFORMER": if (track is null) sheet.Performer = Value(rest); else track.Performer = Value(rest); break;
                case "SONGWRITER": if (track is null) sheet.Songwriter = Value(rest); else track.Songwriter = Value(rest); break;
                case "CATALOG": sheet.Catalog = Value(rest); break;
                case "REM":
                {
                    var (key, value) = Split(rest);
                    if (key.Length == 0) break;
                    var v = Value(value);
                    if (v.Length == 0) break;
                    if (track is null) sheet.Rem[key.ToUpperInvariant()] = v;
                    else track.Rem[key.ToUpperInvariant()] = v;
                    break;
                }
            }
        }
        return sheet;
    }

    /// <summary>"mm:ss:ff" (minutes may pass 99) → CD frames.</summary>
    public static long? Frames(string time)
    {
        var p = time.Trim().Split(':');
        if (p.Length != 3) return null;
        if (!long.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
            || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
            || !int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var f) || s > 59 || f > 74 || m < 0 || s < 0 || f < 0) return null;
        return (m * 60 + s) * 75 + f;
    }

    private static (string Head, string Tail) Split(string s)
    {
        s = s.TrimStart();
        int i = s.IndexOfAny([' ', '\t']);
        return i < 0 ? (s, "") : (s[..i], s[(i + 1)..].Trim());
    }

    /// <summary>A value: quoted ("A, B") or the rest of the line.</summary>
    private static string Value(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && s[0] == '"' && s.LastIndexOf('"') is var j and > 0) return s[1..j].Trim();
        return s.Trim('"');
    }

    /// <summary>FILE "name" TYPE: the quoted name, or an unquoted one without its last word (the type).</summary>
    private static string FileName(string s)
    {
        s = s.Trim();
        if (s.StartsWith('"') && s.LastIndexOf('"') is var j and > 0) return s[1..j];
        int k = s.LastIndexOfAny([' ', '\t']);
        return k > 0 ? s[..k].Trim() : s;
    }
}

public sealed record CueIndex(int File, long Position);

public sealed class CueTrack
{
    public int Number { get; init; }
    public bool Audio { get; init; } = true;
    public string? Title { get; set; }
    public string? Performer { get; set; }
    public string? Songwriter { get; set; }
    public string? Isrc { get; set; }
    public Dictionary<string, string> Rem { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>INDEX number → (file, position). INDEX 00 is the pregap, INDEX 01 where the track starts.</summary>
    public SortedDictionary<int, CueIndex> Indexes { get; } = [];
    /// <summary>PREGAP / POSTGAP: silence that is not in the file (written by a burner), in frames.</summary>
    public long? Pregap { get; set; }
    public long? Postgap { get; set; }

    /// <summary>Where the track starts: INDEX 01, or the first index there is.</summary>
    public CueIndex? Start => Indexes.TryGetValue(1, out var i) ? i : Indexes.Values.FirstOrDefault(x => x is not null);
}

/// <summary>The text of a CUE sheet in whatever encoding the ripper wrote it.</summary>
public static class CueText
{
    // Candidates after UTF-8: the ANSI code pages rippers write in (EAC on Windows uses the system's), in this order
    // of preference when two read equally well.
    private static readonly int[] CodePages = [1252, 1251, 932, 949, 936, 950, 1250, 1253];

    /// <summary>
    /// UTF-16 / UTF-8 by their BOM; UTF-8 when the bytes are valid UTF-8; otherwise the code page whose reading looks
    /// most like real text (letters of one script per word, no control characters or stray symbols).
    /// </summary>
    public static string Decode(byte[] bytes, out string encoding)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) { encoding = "utf-16"; return System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2); }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) { encoding = "utf-16BE"; return System.Text.Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2); }
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        var strictUtf8 = new UTF8Encoding(false, true);
        try
        {
            var s = strictUtf8.GetString(bytes, start, bytes.Length - start);
            encoding = "utf-8";
            return s;
        }
        catch (DecoderFallbackException) { }
        string? best = null;
        string bestName = "windows-1252";
        double bestScore = double.MinValue;
        foreach (var cp in CodePages)
        {
            var enc = CodePagesEncodingProvider.Instance.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (enc is null) continue;
            string text;
            try { text = enc.GetString(bytes); }
            catch (DecoderFallbackException) { continue; }
            var score = Score(text);
            if (score > bestScore) { bestScore = score; best = text; bestName = enc.WebName; }
        }
        encoding = bestName;
        return best ?? System.Text.Encoding.Latin1.GetString(bytes);
    }

    private enum Script { None, Latin, Cyrillic, Greek, Kana, Han, Hangul }

    private static Script Of(char c) => c switch
    {
        < '\u0080' => char.IsLetter(c) ? Script.Latin : Script.None,
        >= 'À' and <= 'ɏ' when char.IsLetter(c) => Script.Latin,
        >= 'Ͱ' and <= 'Ͽ' => Script.Greek,
        >= 'Ѐ' and <= 'ӿ' => Script.Cyrillic,
        >= '぀' and <= 'ヿ' => Script.Kana,
        >= '一' and <= '鿿' => Script.Han,
        >= '가' and <= '힯' => Script.Hangul,
        _ => Script.None,
    };

    /// <summary>How much a reading looks like real text.</summary>
    internal static double Score(string text)
    {
        double score = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsLetter(c))
            {
                // a word: letters together; a word that mixes scripts, or a long run of accented Latin letters without
                // plain ones ("Ïðèâåò": Cyrillic read as Windows-1252), is what a wrong code page gives
                int j = i;
                var scripts = new HashSet<Script>();
                int ascii = 0, accented = 0;
                while (j < text.Length && char.IsLetter(text[j]))
                {
                    var s = Of(text[j]);
                    if (s != Script.None) scripts.Add(s);
                    if (text[j] < '\u0080') ascii++;
                    else if (s == Script.Latin) accented++;
                    j++;
                }
                int len = j - i;
                bool mixed = scripts.Count > 1 && !(scripts.SetEquals([Script.Kana, Script.Han]) || scripts.SetEquals([Script.Kana]) || scripts.SetEquals([Script.Han]));
                if (mixed) score -= 3 * (len - ascii);
                else if (accented >= 3 && ascii <= accented) score -= 2 * accented;
                else
                {
                    // per byte of the source: a CJK character is two bytes, a Cyrillic or accented letter one
                    for (int k = i; k < j; k++)
                        score += text[k] < '\u0080' ? 0 : Of(text[k]) switch
                        {
                            Script.Kana => 4, Script.Han or Script.Hangul => 2, Script.None => -3, _ => 1,
                        };
                    // case flipping inside a word ("ЦРОДёиЗъ", "ÃƒÂ©") is what a wrong reading gives
                    for (int k = i + 1; k < j; k++)
                        if (char.IsUpper(text[k]) && char.IsLower(text[k - 1]) && text[k] >= '\u0080') score -= 2;
                }
                i = j;
                continue;
            }
            if (c >= '\u0080')
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (c is '�' || char.IsControl(c) || cat is UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned) score -= 10;
                else if (c is '’' or '‘' or '“' or '”' or '–' or '—' or '…' or '·' or ' ' or '×' or '°' or '´') score += 0;
                else if (c is >= '\u3000' and <= '\u303F' or >= '\uFF01' and <= '\uFF5E') score += 0;   // CJK punctuation, full-width forms
                else if (c is >= '\uFF61' and <= '\uFF9F') score -= 2;   // half-width katakana: rare in titles, common in misreadings
                else score -= 2;
            }
            i++;
        }
        return score;
    }
}

/// <summary>What KnA reads itself from an audio file's header: its length, and a CUE sheet stored inside it.</summary>
public static class EmbeddedCue
{
    /// <summary>Sample rate and number of samples of a FLAC (STREAMINFO) or WAV file; null for other formats or when unknown.</summary>
    public static (int Rate, long Samples)? Length(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".flac") return FlacBlocks(fs).Info;
            if (ext == ".wav") return WavLength(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException) { }
        return null;
    }

    /// <summary>
    /// The sheet stored in the file itself: a CUESHEET Vorbis comment (FLAC) or APEv2 item (APE, WavPack, TAK) with
    /// the full text, otherwise FLAC's binary CUESHEET block (positions in samples, no titles). Null when none.
    /// </summary>
    public static CueSheet? Read(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            CueSheet? sheet = null;
            if (ext == ".flac")
            {
                var (_, text, block) = FlacBlocks(fs);
                sheet = text is not null ? CueSheet.Parse(text) : block;
            }
            else if (ext is ".ape" or ".wv" or ".tak" or ".mpc" or ".ofr" or ".tta")
            {
                if (ApeTag(fs, "CUESHEET") is { } text) sheet = CueSheet.Parse(text);
            }
            if (sheet is null || sheet.AudioTracks.Count() < 2) return null;
            // an embedded sheet describes the file it is in, whatever name its FILE line says
            if (sheet.Files.Count == 0) sheet.Files.Add(Path.GetFileName(path));
            return sheet;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException) { return null; }
    }

    /// <summary>
    /// FLAC metadata blocks (FLAC format specification, RFC 9639 §8): STREAMINFO (rate, total samples), the Vorbis
    /// comment's CUESHEET field, and the CUESHEET block (§8.7: catalog 128 bytes, lead-in 8, flags + reserved 259,
    /// track count; per track offset 8, number 1, ISRC 12, flags + reserved 14, index count 1, then 12 bytes per index).
    /// </summary>
    private static ((int Rate, long Samples)? Info, string? Text, CueSheet? Block) FlacBlocks(Stream fs)
    {
        Span<byte> head = stackalloc byte[4];
        fs.ReadExactly(head);
        if (!head.SequenceEqual("fLaC"u8)) throw new EndOfStreamException();
        (int, long)? info = null;
        string? text = null;
        CueSheet? block = null;
        for (int n = 0; n < 128; n++)
        {
            fs.ReadExactly(head);
            bool last = (head[0] & 0x80) != 0;
            int type = head[0] & 0x7F;
            int size = (head[1] << 16) | (head[2] << 8) | head[3];
            if (type is 0 or 4 or 5 && size < (16 << 20))
            {
                var b = new byte[size];
                fs.ReadExactly(b);
                if (type == 0 && size >= 18)
                {
                    int rate = (b[10] << 12) | (b[11] << 4) | (b[12] >> 4);
                    long total = ((long)(b[13] & 0x0F) << 32) | BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(14));
                    info = (rate, total);
                }
                else if (type == 4) text = VorbisComment(b, "CUESHEET");
                else if (type == 5) block = CueBlock(b);
            }
            else fs.Seek(size, SeekOrigin.Current);
            if (last) break;
        }
        return (info, text, block);
    }

    private static string? VorbisComment(byte[] b, string key)
    {
        int p = 0;
        int vendor = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p)); p += 4 + vendor;
        int count = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p)); p += 4;
        for (int i = 0; i < count && p + 4 <= b.Length; i++)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p)); p += 4;
            if (len < 0 || p + len > b.Length) break;
            var c = System.Text.Encoding.UTF8.GetString(b, p, len);
            p += len;
            int eq = c.IndexOf('=');
            if (eq > 0 && c[..eq].Equals(key, StringComparison.OrdinalIgnoreCase)) return c[(eq + 1)..];
        }
        return null;
    }

    private static CueSheet? CueBlock(byte[] b)
    {
        if (b.Length < 396) return null;
        var sheet = new CueSheet { PositionsPerSecond = 0 };
        var catalog = System.Text.Encoding.ASCII.GetString(b, 0, 128).TrimEnd('\0', ' ');
        if (catalog.Length > 0) sheet.Catalog = catalog;
        int count = b[395];
        int p = 396;
        for (int t = 0; t < count && p + 36 <= b.Length; t++)
        {
            long offset = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p));
            int number = b[p + 8];
            var isrc = System.Text.Encoding.ASCII.GetString(b, p + 9, 12).TrimEnd('\0', ' ');
            bool audio = (b[p + 21] & 0x80) == 0;
            int indexes = b[p + 35];
            p += 36;
            var track = new CueTrack { Number = number, Audio = audio && number is not (170 or 255), Isrc = isrc.Length > 0 ? isrc : null };
            for (int i = 0; i < indexes && p + 12 <= b.Length; i++, p += 12)
                track.Indexes[b[p + 8]] = new CueIndex(0, offset + (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p)));
            if (track.Audio) sheet.Tracks.Add(track);
        }
        return sheet;
    }

    /// <summary>An item of the APEv2 tag at the end of the file (APE tag specification: 32-byte footer "APETAGEX").</summary>
    private static string? ApeTag(Stream fs, string key)
    {
        if (fs.Length < 64) return null;
        Span<byte> footer = stackalloc byte[32];
        // the footer is the last 32 bytes, or sits before a 128-byte ID3v1 tag
        foreach (var end in new[] { fs.Length, fs.Length - 128 })
        {
            if (end < 32) continue;
            fs.Seek(end - 32, SeekOrigin.Begin);
            fs.ReadExactly(footer);
            if (!footer[..8].SequenceEqual("APETAGEX"u8)) continue;
            int size = BinaryPrimitives.ReadInt32LittleEndian(footer[12..]);
            int items = BinaryPrimitives.ReadInt32LittleEndian(footer[16..]);
            if (size < 32 || size > (16 << 20) || end - size < 0) return null;
            var b = new byte[size - 32];
            fs.Seek(end - size, SeekOrigin.Begin);
            fs.ReadExactly(b);
            int p = 0;
            for (int i = 0; i < items && p + 8 < b.Length; i++)
            {
                int len = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p));
                int flags = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p + 4));
                p += 8;
                int z = Array.IndexOf(b, (byte)0, p);
                if (z < 0 || len < 0 || z + 1 + len > b.Length) return null;
                var k = System.Text.Encoding.ASCII.GetString(b, p, z - p);
                p = z + 1;
                if (k.Equals(key, StringComparison.OrdinalIgnoreCase) && (flags & 0x6) == 0) return System.Text.Encoding.UTF8.GetString(b, p, len);
                p += len;
            }
            return null;
        }
        return null;
    }

    private static (int, long)? WavLength(Stream fs)
    {
        Span<byte> h = stackalloc byte[12];
        fs.ReadExactly(h);
        if (!h[..4].SequenceEqual("RIFF"u8) || !h[8..12].SequenceEqual("WAVE"u8)) return null;
        int rate = 0, align = 0;
        Span<byte> c = stackalloc byte[8];
        while (fs.Position + 8 <= fs.Length)
        {
            fs.ReadExactly(c);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(c[4..]);
            if (c[..4].SequenceEqual("fmt "u8))
            {
                var f = new byte[Math.Min(size, 64u)];
                fs.ReadExactly(f);
                rate = BinaryPrimitives.ReadInt32LittleEndian(f.AsSpan(4));
                align = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(12));
                fs.Seek(size - f.Length + (size & 1), SeekOrigin.Current);
            }
            else if (c[..4].SequenceEqual("data"u8))
            {
                long bytes = Math.Min(size, fs.Length - fs.Position);
                return rate > 0 && align > 0 ? (rate, bytes / align) : null;
            }
            else fs.Seek(size + (size & 1), SeekOrigin.Current);
        }
        return null;
    }
}
