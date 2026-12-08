using System.Globalization;
using System.Text.Json;
using KnA.Core.Processing;

namespace KnA.Core.Music;

/// <summary>What ffprobe says about one audio file: its first audio track, its tags and its cover.</summary>
public sealed record MusicSource
{
    public required string Path { get; init; }
    public string Container { get; init; } = "";
    public string Codec { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public string? ChannelLayout { get; init; }
    /// <summary>Bits per sample of the source (0 when the codec has none, as lossy ones).</summary>
    public int Bits { get; init; }
    public string SampleFormat { get; init; } = "";
    public TimeSpan Duration { get; init; }
    /// <summary>Index of the audio stream in the file.</summary>
    public int AudioIndex { get; init; }
    /// <summary>Index of the embedded picture stream, if any.</summary>
    public int? PictureIndex { get; init; }
    public string? PictureCodec { get; init; }
    /// <summary>Tags of the file and of its audio track (Ogg keeps them on the track), lower-case keys.</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    /// <summary>The tags are on the audio track rather than the file (Ogg, Opus).</summary>
    public bool StreamTags { get; init; }

    public bool IsFloat => SampleFormat.StartsWith("flt", StringComparison.Ordinal) || SampleFormat.StartsWith("dbl", StringComparison.Ordinal);

    public bool IsLossless => Codec.StartsWith("pcm_", StringComparison.Ordinal) || MusicProbe.LosslessCodec(Codec);
    public bool IsDsd => Codec.StartsWith("dsd_", StringComparison.Ordinal);

    public string? Tag(params string[] keys)
    {
        foreach (var k in keys)
            if (Tags.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return null;
    }

    public string Summary =>
        $"{Codec} {(SampleRate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture)} kHz"
        + (Bits > 0 ? $" {Bits}-bit" : "") + $" {Channels}ch";
}

public static class MusicProbe
{
    public static async Task<MusicSource> ProbeAsync(string ffprobe, string path, CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", path], timeout: TimeSpan.FromMinutes(2), ct: ct);
        if (r.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.StdErr) ? "ffprobe failed." : r.StdErr.Trim());
        return Parse(path, r.StdOut);
    }

    public static MusicSource Parse(string path, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string container = "";
        TimeSpan duration = TimeSpan.Zero;
        if (root.TryGetProperty("format", out var fmt))
        {
            container = Str(fmt, "format_name") ?? "";
            duration = Seconds(fmt, "duration") ?? TimeSpan.Zero;
            AddTags(fmt, tags);
        }
        JsonElement? audio = null;
        int? pic = null;
        string? picCodec = null;
        if (root.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                var type = Str(s, "codec_type");
                if (type == "audio" && audio is null) audio = s;
                else if (type == "video" && pic is null && s.TryGetProperty("disposition", out var d)
                         && d.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1)
                {
                    pic = Int(s, "index");
                    picCodec = Str(s, "codec_name");
                }
            }
        if (audio is not { } a) throw new InvalidOperationException("No audio track.");
        bool streamTags = tags.Count(t => !t.Key.Equals("encoder", StringComparison.OrdinalIgnoreCase)) == 0 && HasTags(a);
        AddTags(a, tags);
        int bits = Int(a, "bits_per_raw_sample") ?? 0;
        if (bits == 0) bits = Int(a, "bits_per_sample") ?? 0;
        var sfmt = Str(a, "sample_fmt") ?? "";
        var codec = Str(a, "codec_name") ?? "";
        bool lossy = !(codec.StartsWith("pcm_", StringComparison.Ordinal) || LosslessCodec(codec));
        if (lossy) bits = 0;
        else if (bits == 0) bits = sfmt.StartsWith("s16", StringComparison.Ordinal) ? 16 : sfmt.StartsWith("u8", StringComparison.Ordinal) ? 8 : sfmt.StartsWith("s32", StringComparison.Ordinal) || sfmt.StartsWith("flt", StringComparison.Ordinal) ? 32 : 0;
        return new MusicSource
        {
            Path = path, Container = container, Codec = codec,
            SampleRate = int.TryParse(Str(a, "sample_rate"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sr) ? sr : 0,
            Channels = Int(a, "channels") ?? 2, ChannelLayout = Str(a, "channel_layout"), Bits = bits, SampleFormat = sfmt,
            Duration = Seconds(a, "duration") is { } ad && ad > TimeSpan.Zero ? ad : duration,
            AudioIndex = Int(a, "index") ?? 0, PictureIndex = pic, PictureCodec = picCodec, Tags = tags, StreamTags = streamTags,
        };
    }

    internal static bool LosslessCodec(string c) => c is "flac" or "alac" or "wavpack" or "tta" or "ape" or "tak" or "wmalossless" or "mlp" or "truehd" or "shorten"
                                                  || c.StartsWith("dsd_", StringComparison.Ordinal);

    private static bool HasTags(JsonElement e) => e.TryGetProperty("tags", out var t) && t.EnumerateObject().Any(p => !p.NameEquals("encoder"));

    private static void AddTags(JsonElement e, Dictionary<string, string> tags)
    {
        if (!e.TryGetProperty("tags", out var t) || t.ValueKind != JsonValueKind.Object) return;
        foreach (var p in t.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String) tags.TryAdd(p.Name.ToLowerInvariant(), p.Value.GetString()!);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;

    private static int? Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var j)) return j;
        return null;
    }

    private static TimeSpan? Seconds(JsonElement e, string name) =>
        double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? TimeSpan.FromSeconds(s) : null;
}
