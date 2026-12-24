using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Music;

/// <summary>A preset of foobar2000's converter, read as a KnA music preset.</summary>
/// <param name="Name">Its name in foobar2000 (the file's).</param>
/// <param name="Settings">What KnA converts with; null when it cannot be imported (<paramref name="Problem"/> says why).</param>
/// <param name="Notes">What is not exactly the same in KnA, said before importing.</param>
public sealed record FoobarPreset(string Name, MusicSettings? Settings, string? Problem, IReadOnlyList<string> Notes);

/// <summary>
/// Imports foobar2000's converter presets (slice 7.F5). Since 2.26 (foobar2000.org/changelog) each one is a text file,
/// <c>&lt;profile&gt;/converter presets/&lt;name&gt;.ini</c>. The quality is a binary block nobody documents: the layouts
/// below were read from presets a real foobar2000 2.26.4 saved in KnA's CI (2026-12-24), one dialog position at a time.
/// A block that is not as expected is refused with the reason, never guessed.
/// </summary>
public static partial class FoobarPresets
{
    /// <summary>The preset foobar2000 keeps the converter's last, unsaved settings in.</summary>
    private const string Current = "[default]";

    public static string? Folder(Foobar2000Install? fb)
    {
        if (fb?.Profile is not { } profile) return null;
        var folder = Path.Combine(profile, "converter presets");
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>Every preset of this foobar2000, by name.</summary>
    public static IReadOnlyList<FoobarPreset> List(Foobar2000Install? fb) => Folder(fb) is not { } folder ? [] :
        [.. Directory.EnumerateFiles(folder, "*.ini").Order(StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (name == Current) name = L.T("Current settings of foobar2000's converter");
            try { return Parse(name, File.ReadAllText(f)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new FoobarPreset(name, null, e.Message, []); }
        })];

    /// <summary>
    /// The chosen presets (null: all) added to a list. A preset of KnA's with the same name is not touched: the imported one gets a number,
    /// unless it is the same already.
    /// </summary>
    public static (List<MusicPreset> List, int Added) Import(IReadOnlyList<MusicPreset> list, IEnumerable<FoobarPreset> presets, IReadOnlyCollection<string>? names)
    {
        var result = list.ToList();
        var added = 0;
        foreach (var p in presets.Where(p => p.Settings is not null && names?.Contains(p.Name) != false))
        {
            var clean = p.Name.Length > MusicPresets.MaxName - 5 ? p.Name[..(MusicPresets.MaxName - 5)] : p.Name;
            var name = clean;
            MusicPreset? there;
            for (var n = 2; (there = result.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is not null && there.Settings != p.Settings; n++)
                name = $"{clean} ({n})";
            if (there is not null) continue;
            (result, _) = MusicPresets.Save(result, name, p.Settings!);
            added++;
        }
        return (result, added);
    }

    public static FoobarPreset Parse(string name, string ini)
    {
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ini.TrimStart('\uFEFF').Split('\n'))
            if (line.IndexOf('=') is var i and > 0) v[line[..i].Trim()] = line[(i + 1)..].Trim('\r');
        string Get(string key) => v.GetValueOrDefault(key, "");

        var notes = new List<string>();
        MusicSettings s;
        try { s = Encoding(Get("encodingID"), Get("encodingParams"), notes); }
        catch (NotSupportedException e) { return new(name, null, e.Message, []); }
        catch (Exception e) when (e is ArgumentException or FormatException or IndexOutOfRangeException)
        {
            return new(name, null, L.T("Its encoder settings are not in the form KnA knows (foobar2000 2.26)."), []);
        }

        var info = MusicFormats.Of(s.Format);
        if (info.Lossless)
        {
            var bits = Get("bitDepth").ToLowerInvariant();
            s = s with { MaxBitDepth = bits switch { "" or "auto" => 0, "int8" or "int16" => 16, _ => 24 } };
            if (bits is "int8") notes.Add(L.T("8-bit output becomes 16-bit."));
            else if (bits is not ("" or "auto" or "int16" or "int24")) notes.Add(L.T("32-bit output becomes 24-bit, the most KnA writes for music."));
            if (Get("dither") == "never" && bits is "int8" or "int16") notes.Add(L.T("KnA always dithers when it lowers the bit depth to 16."));
        }
        if (Get("transferPictures") == "0") s = s with { Cover = MusicCover.None };
        if (Get("transferTags") == "0") notes.Add(L.T("foobar2000 leaves the tags out; KnA always carries them over."));
        if (Get("dspChain") is { Length: > 0 } dsp)
        {
            s = s with { Foobar2000Dsp = Foobar2000Companion.ChainPrefix + dsp };
            notes.Add(L.T("Its DSP chain is kept and runs in your foobar2000: it needs foo_kna 1.4 or newer there."));
        }
        s = Gain(s, v, notes);

        var (template, problem) = Template(Get("fileNamePattern"));
        s = s with { NameTemplate = template };
        if (problem is not null) notes.Add(L.T("File names stay the source's: KnA has no equivalent for {0} in the name pattern.", problem));
        if (Get("grouping") is { Length: > 0 }) notes.Add(L.T("foobar2000 joins the tracks into one file; KnA writes a file per track."));
        if (Get("outputFolder") is { Length: > 0 } folder && folder is not ("{ask}" or "{same}"))
            notes.Add(L.T("foobar2000 writes to {0}: in KnA the output folder is chosen in the Music window.", folder));
        return new(name, s, null, notes);
    }

    private static MusicSettings Gain(MusicSettings s, Dictionary<string, string> v, List<string> notes)
    {
        var processing = v.GetValueOrDefault("replayGainProcessing", "");
        var source = v.GetValueOrDefault("replayGainSource", "");
        if (processing.Length == 0 || source.Length == 0) return s;
        if (processing.Contains("gain", StringComparison.OrdinalIgnoreCase) && source is "track" or "album")
        {
            notes.Add(L.T("foobar2000 applies the volume of the ReplayGain tags; KnA measures the loudness itself and aims at the same level (−18 LUFS)."));
            if (v.Keys.Any(k => k.Contains("preamp", StringComparison.OrdinalIgnoreCase))) notes.Add(L.T("The ReplayGain preamp is not imported."));
            return s with { Normalize = source == "album" ? MusicNormalize.Album : MusicNormalize.Track, TargetLufs = -18 };
        }
        notes.Add(L.T("Its ReplayGain processing is not imported."));
        return s;
    }

    // ---- the encoder

    private static MusicSettings Encoding(string id, string base64, List<string> notes)
    {
        switch (id.ToUpperInvariant())
        {
            case "1E0FBBB1-A82E-4752-B408-6BCF3F509802": return new() { Format = MusicFormat.Wav };
            case "E2F23111-F775-4093-B406-6352FF17530C": return new() { Format = MusicFormat.Aiff };
            case "03BD9C69-E146-45FA-BA5A-A3EA68FA3F37": return Instead(MusicFormat.Wav, "AU", notes);
            case "8F757DEC-0906-4B56-AC36-85C4699F33D3": return new() { Format = MusicFormat.Wav };   // RF64: KnA's WAV past 4 GB
            case "887427C2-A625-4BA6-B8AD-22C20F6151C5": return Instead(MusicFormat.Wav, "Wave64", notes);
            case "F2B9BA60-9610-4A47-A3EC-2AB67A7E76FC": break;
            default: throw new NotSupportedException(L.T("KnA does not know its output format."));
        }

        var block = Convert.FromBase64String(base64);
        var p = block.AsSpan(16);
        switch (Convert.ToHexString(block, 0, 16))
        {
            case "0136206CD29A574588E35F63BDE6AED7": return new() { Format = MusicFormat.Flac, FlacLevel = Within(Int(p, 0), 0, 8) };
            case "E53F0D380FDC7C448028AF4089AB65BD": return new() { Format = MusicFormat.Alac };
            case "75EA9BB9456D5F4CB7B6D99A4BE8FD68": return Instead(MusicFormat.Flac, "Monkey's Audio", notes);
            case "C44978F5FCC1A449A5F19AC01FD71B5C": return Instead(MusicFormat.Flac, "TAK", notes);
            case "32B0FE4E73A6E845B5B4D1BE9A638A88": throw new NotSupportedException(L.T("KnA does not write {0}.", "Musepack"));
            case "B858168ABDB5F949911E9192613967E4":   // preset, extra, hybrid, correction file, its bitrate
                if (p[8] != 0) notes.Add(L.T("WavPack's lossy (hybrid) mode becomes lossless WavPack."));
                return new() { Format = MusicFormat.WavPack };
            case "1652D0D54E605B49B34626553E2D4AF5":
                return p[0] == 0xFF ? Mp3Cbr(320) : new() { Format = MusicFormat.Mp3, Mp3Vbr = Within(p[0], 0, 9) };
            case "0FAB41A0BFAA2B4CBB02A6DEA9F1BF46":
                var q = Within(Int(p, 0), -200, 1000) / 100.0;
                if (q < 0) notes.Add(L.T("Vorbis quality below 0 becomes 0."));
                return new() { Format = MusicFormat.Vorbis, VorbisQuality = Math.Max(0, q) };
            case "2A366F451A42E741B618C5CFA5D579B4":   // …, kbps, 0 VBR / 1 constrained / 2 constant, speech or music tuning
                if (Int(p, 8) != 0) NotVbr("Opus", notes);
                return new() { Format = MusicFormat.Opus, Kbps = Within(Int(p, 4), 6, 512) };
            case "F03CFC0971CB7141BA9C680D77C0A048":   // 0 TVBR quality, 1 CVBR / 2 ABR / 3 CBR kbps; HE-AAC
                if (Int(p, 8) != 0) He(notes);
                return Within(Int(p, 0), 0, 3) == 0 ? Aac(TvbrKbps(Within(Int(p, 4), 0, 127)), true, notes) : Aac(Int(p, 4), false, notes);
            case "92DD85EF60C89F449A8CF900BB440500":   // VBR mode or 0; kbps; LC / HE / HEv2
                if (Int(p, 8) != 0) He(notes);
                return Within(Int(p, 0), 0, 5) is > 0 and var fdk ? Aac(((int[])[64, 80, 112, 128, 192])[fdk - 1], true, notes) : Aac(Int(p, 4), false, notes);
            case "69F42902AE613949BFAAE0E6D1579090":   // 0 VBR 1-6, 1 kbps; LC / HE / HEv2
                return Within(Int(p, 0), 0, 1) == 0 ? Aac(((int[])[64, 96, 112, 128, 192, 256])[Within(Int(p, 4), 1, 6) - 1], true, notes) : Aac(Int(p, 4), false, notes);
            case "2FB4303F2D9FB244916595491B09E11B":   // exhale's preset, 1-9 or a-g (with SBR)
                notes.Add(L.T("xHE-AAC becomes AAC-LC, which every player reads."));
                var preset = (char)p[0];
                return preset is >= '1' and <= '9' ? Aac(48 + 16 * (preset - '0'), true, notes) : Aac(96, true, notes);
            case "8C4992AFCF5E33448AB849885C71D154": return Custom(p, notes);
            default: throw new NotSupportedException(L.T("KnA does not know its encoder."));
        }
    }

    private static int Int(ReadOnlySpan<byte> b, int at) => at + 4 <= b.Length ? BinaryPrimitives.ReadInt32LittleEndian(b[at..]) : throw new FormatException();
    private static int Within(int value, int min, int max) => value >= min && value <= max ? value : throw new FormatException();

    private static MusicSettings Instead(MusicFormat format, string of, List<string> notes)
    {
        notes.Add(L.T("KnA does not write {0}: {1} instead, with the same samples.", of, MusicFormats.Name(format)));
        return new() { Format = format };
    }

    private static MusicSettings Mp3Cbr(int kbps) => new() { Format = MusicFormat.Mp3, Mp3Vbr = null, Kbps = Within(kbps, 8, 320) };

    private static MusicSettings Aac(int kbps, bool estimated, List<string> notes)
    {
        if (estimated) notes.Add(L.T("foobar2000 sets this encoder by quality; KnA uses about the same bitrate, {0} kbps.", kbps));
        return new() { Format = MusicFormat.Aac, Kbps = Within(kbps, 8, 512) };
    }

    private static void He(List<string> notes) => notes.Add(L.T("HE-AAC becomes AAC-LC at the same bitrate."));
    private static void NotVbr(string codec, List<string> notes) => notes.Add(L.T("{0} at a constant bitrate becomes variable, at the same average.", codec));

    /// <summary>
    /// Apple's true VBR quality as a bitrate. Only 64 = 128 kbps is stated (foobar2000's own dialog, qaac's wiki); the
    /// rest follows in proportion, except the top steps, which go past it. An estimate, and said to be one.
    /// </summary>
    private static int TvbrKbps(int q) => q >= 114 ? 320 : Math.Max(32, (int)Math.Round(q * 2 / 16.0) * 16);

    // ---- "Custom": the user's own command line

    private static MusicSettings Custom(ReadOnlySpan<byte> p, List<string> notes)
    {
        // two int32, then length-prefixed UTF-8: format name, program, extension, parameters
        var at = 8;
        var fields = new string[4];
        for (var i = 0; i < 4; i++)
        {
            var n = Within(Int(p, at), 0, p.Length - at - 4);
            fields[i] = System.Text.Encoding.UTF8.GetString(p.Slice(at + 4, n));
            at += 4 + n;
        }
        return CommandLine(fields[1], fields[3], notes);
    }

    /// <summary>The format and quality of a well-known encoder's command line; anything else is refused with the program's name.</summary>
    internal static MusicSettings CommandLine(string program, string arguments, List<string> notes)
    {
        var exe = Path.GetFileNameWithoutExtension(program.Replace('\\', '/').Split('/')[^1]).ToLowerInvariant();
        string? Value(string pattern) => Regex.Match(" " + arguments + " ", pattern, RegexOptions.CultureInvariant) is { Success: true } m ? m.Groups[1].Value : null;
        int? Number(string pattern) => double.TryParse(Value(pattern), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (int)Math.Round(d) : null;
        notes.Add(L.T("Read from its command line ({0} {1}): KnA converts with its own encoder and leaves the other options out.", Path.GetFileName(program.Replace('\\', '/')), arguments));
        switch (exe)
        {
            case "flac":
                return new() { Format = MusicFormat.Flac, FlacLevel = arguments.Contains("--best", StringComparison.Ordinal) ? 8 : Number(@"\s-(\d)(?=\s)") is { } l ? Math.Min(l, 8) : 5 };
            case "lame":
                // LAME's own presets (lame --longhelp): medium V4, standard V2, extreme V0, insane 320
                if (Number(@"\s-V\s*(\d(?:\.\d+)?)") is { } vbr) return new() { Format = MusicFormat.Mp3, Mp3Vbr = Math.Clamp(vbr, 0, 9) };
                if (Value(@"\s--(?:alt-)?preset\s+(?:fast\s+)?(?:cbr\s+)?(\w+)") is { } preset)
                    return preset switch
                    {
                        "insane" => Mp3Cbr(320),
                        "extreme" => new() { Format = MusicFormat.Mp3, Mp3Vbr = 0 },
                        "standard" => new() { Format = MusicFormat.Mp3, Mp3Vbr = 2 },
                        "medium" => new() { Format = MusicFormat.Mp3, Mp3Vbr = 4 },
                        _ => int.TryParse(preset, out var k) ? Mp3Cbr(k) : throw Unknown(program, arguments),
                    };
                return Mp3Cbr(Number(@"\s-b\s*(\d+)") ?? 128);
            case "opusenc":
                return new() { Format = MusicFormat.Opus, Kbps = Number(@"\s--bitrate[ =](\d+(?:\.\d+)?)") is { } o ? Within(o, 6, 512) : 0 };
            case "oggenc" or "oggenc2" or "venc":
                var quality = Value(@"\s(?:-q|--quality[ =]?)\s*(-?\d+(?:\.\d+)?)");
                if (quality is null && Value(@"\s-b\s*(\d+)") is not null) throw Unknown(program, arguments);
                return new() { Format = MusicFormat.Vorbis, VorbisQuality = quality is null ? 3 : Math.Clamp(double.Parse(quality, CultureInfo.InvariantCulture), 0, 10) };
            case "qaac" or "qaac64" or "refalac" or "refalac64":
                if (exe.StartsWith("refalac", StringComparison.Ordinal) || Regex.IsMatch(" " + arguments, @"\s(-A|--alac)\b")) return new() { Format = MusicFormat.Alac };
                if (Number(@"\s(?:-V|--tvbr)[ =]?\s*(\d+)") is { } t) return Aac(TvbrKbps(Within(t, 0, 127)), true, notes);
                if (Regex.IsMatch(" " + arguments, @"\s--he\b")) He(notes);
                if (Number(@"\s(?:-v|--cvbr|-a|--abr|-c|--cbr)[ =]?\s*(\d+)") is { } kbps and > 0) return Aac(kbps, false, notes);
                return Aac(TvbrKbps(91), true, notes);   // qaac's default
            case "fdkaac":
                if (Number(@"\s(?:-m|--bitrate-mode)[ =]?\s*(\d)") is { } m and >= 1 and <= 5) return Aac(((int[])[64, 80, 112, 128, 192])[m - 1], true, notes);
                return Number(@"\s(?:-b|--bitrate)[ =]?\s*(\d+)") is { } b ? Aac(b > 1000 ? b / 1000 : b, false, notes) : throw Unknown(program, arguments);
            case "wavpack":
                if (Regex.IsMatch(" " + arguments, @"\s-b\s*\d")) notes.Add(L.T("WavPack's lossy (hybrid) mode becomes lossless WavPack."));
                return new() { Format = MusicFormat.WavPack };
            case "mac": return Instead(MusicFormat.Flac, "Monkey's Audio", notes);
            case "takc": return Instead(MusicFormat.Flac, "TAK", notes);
            default: throw Unknown(program, arguments);
        }
    }

    private static NotSupportedException Unknown(string program, string arguments) =>
        new(L.T("KnA does not know this command line: {0} {1}", program, arguments));

    // ---- names

    /// <summary>
    /// A title-formatting pattern as KnA's name template; null = the source's names, with the part KnA has no field for
    /// when there is one. Only fields and separators are translated (foobar2000's functions make decisions KnA's names don't).
    /// </summary>
    internal static (string? Template, string? Unknown) Template(string pattern)
    {
        pattern = pattern.Trim();
        if (pattern.Length == 0 || pattern is "%filename%") return (null, null);
        var t = pattern;
        t = DiscField().Replace(t, "{disc}");
        t = TrackField().Replace(t, "{track}");
        t = YearField().Replace(t, "{year}");
        t = Field().Replace(t, m => m.Groups[1].Value.ToLowerInvariant() switch
        {
            "title" => "{title}", "artist" or "track artist" => "{artist}", "album artist" => "{albumartist}",
            "album" => "{album}", "date" or "year" => "{year}", "genre" => "{genre}", _ => m.Value,
        });
        // 'quoted' text is literal, '' a quote; [brackets] only hide a part whose fields are missing
        var text = new StringBuilder();
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '\'')
            {
                var end = t.IndexOf('\'', i + 1);
                if (end < 0) return (null, t[i..]);
                text.Append(end == i + 1 ? "'" : t[(i + 1)..end]);
                i = end;
            }
            else if (t[i] is '%' or '$')
                return (null, Regex.Match(t[i..], @"^(%[^%]*%|\$\w*)").Value is { Length: > 1 } part ? part : t[i..]);
            else if (t[i] is not ('[' or ']')) text.Append(t[i] == '\\' ? '/' : t[i]);
        }
        var result = text.ToString().Trim('/', ' ');
        return result.Length == 0 ? (null, null) : (result, null);
    }

    // KnA's {disc} is "2-" on multi-disc albums and nothing otherwise: it takes the separator with it
    [GeneratedRegex(@"\[?(?:\$num\(%disc ?number%,\d\)|%disc ?number%|%disc%)(?:\s?[-.]\s?|(?=[\[%$\]]))\]?|\[(?:%disc ?number%)\]", RegexOptions.IgnoreCase)] private static partial Regex DiscField();
    [GeneratedRegex(@"\$num\(%track ?number%,\d\)|%track ?number%|%track%", RegexOptions.IgnoreCase)] private static partial Regex TrackField();
    [GeneratedRegex(@"\$(?:year\(%(?:date|year)%\)|left\(%(?:date|year)%,4\))", RegexOptions.IgnoreCase)] private static partial Regex YearField();
    [GeneratedRegex(@"%([a-z ]+)%", RegexOptions.IgnoreCase)] private static partial Regex Field();
}
