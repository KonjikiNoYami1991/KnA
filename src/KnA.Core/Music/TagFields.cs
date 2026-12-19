using System.Globalization;

namespace KnA.Core.Music;

/// <summary>
/// The Autotagger's tags by one name each (Vorbis comment style) and where each lives in every tag format, as
/// MusicBrainz Picard writes them (picard-docs.musicbrainz.org, "Picard Tag Mapping"; recording id in
/// MUSICBRAINZ_TRACKID / ID3 UFID, the release's track id in MUSICBRAINZ_RELEASETRACKID / TXXX "MusicBrainz Release
/// Track Id", as MetaBrainz staff explain on community.metabrainz.org). Read and written with TagLibSharp.
/// </summary>
public static class TagFields
{
    private sealed record Def(string Key, string? Id3Frame, string? Txxx, string? Mp4Atom, string? Mp4Dash, string Ape);

    private static readonly Def[] Text =
    [
        new("TITLE", "TIT2", null, "©nam", null, "Title"),
        new("ARTIST", "TPE1", null, "©ART", null, "Artist"),
        new("ALBUM", "TALB", null, "©alb", null, "Album"),
        new("ALBUMARTIST", "TPE2", null, "aART", null, "Album Artist"),
        new("DATE", null, null, "©day", null, "Year"),   // ID3: TDRC (v2.4) / TYER (v2.3), below
        new("MUSICBRAINZ_RELEASETRACKID", null, "MusicBrainz Release Track Id", null, "MusicBrainz Release Track Id", "MUSICBRAINZ_RELEASETRACKID"),
        new("MUSICBRAINZ_ALBUMID", null, "MusicBrainz Album Id", null, "MusicBrainz Album Id", "MUSICBRAINZ_ALBUMID"),
        new("MUSICBRAINZ_ARTISTID", null, "MusicBrainz Artist Id", null, "MusicBrainz Artist Id", "MUSICBRAINZ_ARTISTID"),
        new("MUSICBRAINZ_ALBUMARTISTID", null, "MusicBrainz Album Artist Id", null, "MusicBrainz Album Artist Id", "MUSICBRAINZ_ALBUMARTISTID"),
        new("MUSICBRAINZ_RELEASEGROUPID", null, "MusicBrainz Release Group Id", null, "MusicBrainz Release Group Id", "MUSICBRAINZ_RELEASEGROUPID"),
        new("RELEASESTATUS", null, "MusicBrainz Album Status", null, "MusicBrainz Album Status", "MUSICBRAINZ_ALBUMSTATUS"),
        new("RELEASETYPE", null, "MusicBrainz Album Type", null, "MusicBrainz Album Type", "MUSICBRAINZ_ALBUMTYPE"),
        new("RELEASECOUNTRY", null, "MusicBrainz Album Release Country", null, "MusicBrainz Album Release Country", "RELEASECOUNTRY"),
        new("BARCODE", null, "BARCODE", null, "BARCODE", "BARCODE"),
        new("CATALOGNUMBER", null, "CATALOGNUMBER", null, "CATALOGNUMBER", "CATALOGNUMBER"),
        new("LABEL", "TPUB", null, null, "LABEL", "Label"),
        new("MEDIA", "TMED", null, null, "MEDIA", "Media"),
    ];

    private static readonly string[] Numbers = ["TRACKNUMBER", "TRACKTOTAL", "DISCNUMBER", "DISCTOTAL"];

    /// <summary>
    /// The embedded front picture: read as "(embedded)" when the file has one; set with an image file's path, added only
    /// where the file has no picture (never replaced); null removes the pictures (undo of an added one).
    /// </summary>
    public const string Picture = "PICTURE";
    private const string Embedded = "(embedded)";

    /// <summary>Every name this class knows.</summary>
    public static IEnumerable<string> Keys => Text.Select(d => d.Key).Concat(Numbers).Append("MUSICBRAINZ_TRACKID").Append(Picture);

    /// <summary>The tag format the file should carry (created when missing).</summary>
    private static TagLib.TagTypes Preferred(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".flac" or ".ogg" or ".oga" or ".opus" => TagLib.TagTypes.Xiph,
        ".m4a" or ".mp4" or ".alac" => TagLib.TagTypes.Apple,
        ".wv" or ".ape" or ".mpc" => TagLib.TagTypes.Ape,
        ".wma" => TagLib.TagTypes.Asf,
        _ => TagLib.TagTypes.Id3v2,
    };

    private static readonly TagLib.TagTypes[] Kinds = [TagLib.TagTypes.Xiph, TagLib.TagTypes.Id3v2, TagLib.TagTypes.Apple, TagLib.TagTypes.Ape, TagLib.TagTypes.Asf];

    /// <summary>The file's values of the names (null: absent), from its main tag.</summary>
    public static Dictionary<string, string[]?> Read(string path, IEnumerable<string> keys)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.GetTag(Preferred(path), false) ?? file.Tag;
        return keys.Distinct().ToDictionary(k => k, k => k == Picture ? (file.Tag.Pictures.Length > 0 ? [Embedded] : null) : Get(tag, k));
    }

    /// <summary>
    /// Sets the names (null or empty: removed) in every tag the file has, on a copy that replaces it when complete and
    /// read back. Returns what the file had before, for undo.
    /// </summary>
    public static Dictionary<string, string[]?> Apply(string path, IReadOnlyDictionary<string, string[]?> values)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(dir, MusicRunner.TempPrefix + "tag-" + Path.GetFileName(path));
        Dictionary<string, string[]?> before;
        double length;
        using (var original = TagLib.File.Create(path))
        {
            var main = original.GetTag(Preferred(path), false) ?? original.Tag;
            before = values.Keys.ToDictionary(k => k, k => k == Picture ? (original.Tag.Pictures.Length > 0 ? [Embedded] : null) : Get(main, k));
            length = original.Properties?.Duration.TotalSeconds ?? 0;
        }
        try
        {
            File.Copy(path, temp, true);
            using (var file = TagLib.File.Create(temp))
            {
                file.GetTag(Preferred(path), true);
                var tags = Kinds.Select(k => file.GetTag(k, false)).OfType<TagLib.Tag>().Distinct().ToList();
                if (values.TryGetValue(Picture, out var pic))
                {
                    // FLAC keeps pictures in its own metadata blocks: the file's combined tag puts them in the right place
                    if (pic is null) file.Tag.Pictures = [];
                    else if (file.Tag.Pictures.Length == 0 && pic.FirstOrDefault() is { } image && File.Exists(image))
                        file.Tag.Pictures = [new TagLib.Picture(image) { Type = TagLib.PictureType.FrontCover }];
                }
                foreach (var (k, v) in values.Where(kv => kv.Key != Picture))
                    foreach (var t in tags) Set(t, k, v is { Length: > 0 } && v.Any(x => x.Length > 0) ? v.Where(x => x.Length > 0).ToArray() : null);
                file.Save();
            }
            using (var check = TagLib.File.Create(temp))
            {
                var now = check.Properties?.Duration.TotalSeconds ?? 0;
                if (Math.Abs(now - length) > 0.5) throw new IOException($"The tagged copy reads {now:0.0} s instead of {length:0.0} s: the file is left as it was.");
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return before;
    }

    /// <summary>An MP4 atom name: four Latin-1 bytes ("©nam").</summary>
    private static TagLib.ByteVector Atom(string name) => TagLib.ByteVector.FromString(name, TagLib.StringType.Latin1);

    private static string[]? Nullify(IEnumerable<string>? values) =>
        values?.Where(v => !string.IsNullOrWhiteSpace(v)).ToArray() is { Length: > 0 } a ? a : null;

    private static string[]? Num(uint n) => n > 0 ? [n.ToString(CultureInfo.InvariantCulture)] : null;

    private static string[]? Get(TagLib.Tag tag, string key)
    {
        switch (key)
        {
            case "TRACKNUMBER": return Num(tag.Track);
            case "TRACKTOTAL": return Num(tag.TrackCount);
            case "DISCNUMBER": return Num(tag.Disc);
            case "DISCTOTAL": return Num(tag.DiscCount);
            case "MUSICBRAINZ_TRACKID": return Nullify([tag.MusicBrainzTrackId]);
        }
        if (Text.FirstOrDefault(d => d.Key == key) is not { } def) return null;
        return tag switch
        {
            TagLib.Ogg.XiphComment x => Nullify(x.GetField(key)),
            TagLib.Id3v2.Tag i when key == "DATE" => Nullify(i.GetTextAsString(i.Version >= 4 ? "TDRC" : "TYER") is { } d ? [d] : null),
            TagLib.Id3v2.Tag i when def.Id3Frame is { } f => Nullify(i.GetFrames<TagLib.Id3v2.TextInformationFrame>(f).FirstOrDefault()?.Text),
            TagLib.Id3v2.Tag i when def.Txxx is { } d => Nullify(TagLib.Id3v2.UserTextInformationFrame.Get(i, d, false)?.Text),
            TagLib.Mpeg4.AppleTag a when def.Mp4Atom is { } atom => Nullify(a.GetText(Atom(atom))),
            TagLib.Mpeg4.AppleTag a when def.Mp4Dash is { } dash => Nullify(a.GetDashBoxes("com.apple.iTunes", dash)),
            TagLib.Ape.Tag p => Nullify(p.GetItem(def.Ape)?.ToStringArray()),
            _ => key switch
            {
                "TITLE" => Nullify([tag.Title]),
                "ARTIST" => Nullify(tag.Performers),
                "ALBUM" => Nullify([tag.Album]),
                "ALBUMARTIST" => Nullify(tag.AlbumArtists),
                "DATE" => Num(tag.Year),
                _ => null,
            },
        };
    }

    private static void Set(TagLib.Tag tag, string key, string[]? v)
    {
        uint N() => v is { Length: > 0 } && uint.TryParse(v[0].Split('/')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        switch (key)
        {
            case "TRACKNUMBER": tag.Track = N(); return;
            case "TRACKTOTAL": tag.TrackCount = N(); return;
            case "DISCNUMBER": tag.Disc = N(); return;
            case "DISCTOTAL": tag.DiscCount = N(); return;
            case "MUSICBRAINZ_TRACKID": tag.MusicBrainzTrackId = v?[0]; return;
        }
        if (Text.FirstOrDefault(d => d.Key == key) is not { } def) return;
        switch (tag)
        {
            case TagLib.Ogg.XiphComment x:
                if (v is null) x.RemoveField(key); else x.SetField(key, v);
                break;
            case TagLib.Id3v2.Tag i when key == "DATE":
                i.RemoveFrames("TDRC");
                i.RemoveFrames("TYER");
                if (v is not null)
                {
                    if (i.Version >= 4) i.SetTextFrame("TDRC", v[0]);
                    else if (v[0].Length >= 4 && uint.TryParse(v[0][..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)) i.Year = y;
                }
                break;
            case TagLib.Id3v2.Tag i when def.Id3Frame is { } f:
                i.SetTextFrame(f, v ?? []);
                break;
            case TagLib.Id3v2.Tag i when def.Txxx is { } d:
                if (v is null) { if (TagLib.Id3v2.UserTextInformationFrame.Get(i, d, false) is { } old) i.RemoveFrame(old); }
                else TagLib.Id3v2.UserTextInformationFrame.Get(i, d, true).Text = v;
                break;
            case TagLib.Mpeg4.AppleTag a when def.Mp4Atom is { } atom:
                if (v is null) a.ClearData(Atom(atom)); else a.SetText(Atom(atom), v);
                break;
            case TagLib.Mpeg4.AppleTag a when def.Mp4Dash is { } dash:
                if (v is null) a.SetDashBox("com.apple.iTunes", dash, null); else a.SetDashBoxes("com.apple.iTunes", dash, v);
                break;
            case TagLib.Ape.Tag p:
                if (v is null) p.RemoveItem(def.Ape); else p.SetValue(def.Ape, v);
                break;
            default:
                switch (key)
                {
                    case "TITLE": tag.Title = v?[0]; break;
                    case "ARTIST": tag.Performers = v ?? []; break;
                    case "ALBUM": tag.Album = v?[0]; break;
                    case "ALBUMARTIST": tag.AlbumArtists = v ?? []; break;
                    case "DATE": tag.Year = v is { Length: > 0 } && v[0].Length >= 4 && uint.TryParse(v[0][..4], out var y) ? y : 0; break;
                }
                break;
        }
    }
}
