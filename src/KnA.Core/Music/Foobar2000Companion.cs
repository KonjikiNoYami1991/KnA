using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KnA.Core.Localization;
using KnA.Core.Tools;

namespace KnA.Core.Music;

/// <summary>What foo_kna says of a file before its samples (protocol in docs/foo_kna-protocol.md).</summary>
/// <param name="Bits">The source's own bits per sample (0 when it has none, e.g. synthesised music).</param>
/// <param name="Float">The source itself is floating point.</param>
/// <param name="Lossless">foobar2000's "encoding" info is "lossless" (or the music is synthesised: nothing was lost).</param>
/// <param name="Dsp">The DSP chain or preset that ran on the way (null: none): the samples are no longer the source's.</param>
public sealed record FoobarDecodeInfo(int Rate, int Channels, uint Mask, int Bits, bool Float, bool Lossless, double Length,
    string? Codec, IReadOnlyDictionary<string, string> Tags, string? Dsp = null);

/// <summary>What foo_kna answers to hello: its version, foobar2000's, and the user's DSP preset names.</summary>
public sealed record FoobarHello(string Component, string? Foobar2000, IReadOnlyList<string> DspPresets);

/// <summary>
/// Talks to foo_kna, KnA's companion component inside the user's own foobar2000 (point 7, slice 7.F2a): files only
/// foobar2000's components read (OptimFROG, game and tracker music…) are decoded there and streamed back as PCM.
/// One request per connection over a local named pipe; the component itself is slice 7.F2b.
/// </summary>
public sealed class Foobar2000Companion(string? pipe = null)
{
    public const int ProtocolVersion = 1;

    /// <summary>A DSP chain itself instead of a name (foo_kna 1.4): this prefix, then base64 as in foobar2000's converter presets.</summary>
    public const string ChainPrefix = "chain:";

    /// <summary>One pipe per user: named pipes are machine-wide on Windows.</summary>
    public static string DefaultPipe => "kna-foobar2000-" + new string(Environment.UserName.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    public string Pipe { get; } = pipe ?? DefaultPipe;

    /// <summary>The component's and foobar2000's versions, or null when nothing answers within <paramref name="timeout"/>.</summary>
    public async Task<FoobarHello?> HelloAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await using var p = await ConnectAsync(timeout, ct);
            await SendAsync(p, new() { ["op"] = "hello", ["v"] = ProtocolVersion }, ct);
            using var doc = JsonDocument.Parse(await ReadLineAsync(p, ct) ?? "{}");
            var r = doc.RootElement;
            if (!r.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) return null;
            var presets = r.TryGetProperty("dspPresets", out var d) && d.ValueKind == JsonValueKind.Array
                ? d.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
            return new(Str(r, "component") ?? "?", Str(r, "foobar2000"), presets);
        }
        catch (Exception e) when (e is TimeoutException or IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Decodes <paramref name="source"/> (its <paramref name="subsong"/>) into a WAV at <paramref name="wav"/>: integer
    /// PCM at the source's own depth when it has one of 16 or 24 bits (foobar2000's float samples hold those exactly),
    /// 32-bit float otherwise. Throws with the component's reason when it fails, also in the middle of the stream.
    /// </summary>
    public async Task<FoobarDecodeInfo> DecodeAsync(string source, int subsong, string wav, Action<double>? progress, CancellationToken ct, string? dsp = null)
    {
        await using var p = await ConnectAsync(TimeSpan.FromSeconds(5), ct);
        var request = new Dictionary<string, object> { ["op"] = "decode", ["v"] = ProtocolVersion, ["path"] = source, ["subsong"] = subsong };
        if (dsp is { Length: > 0 }) request["dsp"] = dsp;
        await SendAsync(p, request, ct);
        var header = await ReadLineAsync(p, ct) ?? throw new IOException(L.T("foobar2000 closed the connection without an answer."));
        var info = ParseHeader(header);
        // after a DSP the samples are the DSP's float output: kept as float, never truncated to the source's depth
        int outBits = info.Dsp is null && !info.Float && info.Bits is 16 or 24 ? info.Bits : 32;
        long frames = 0;
        var tmp = wav + ".part";
        await using (var w = new WavWriter(tmp, info.Rate, info.Channels, info.Mask, outBits, outBits == 32))
        {
            var len = new byte[4];
            var buf = Array.Empty<byte>();
            while (true)
            {
                await p.ReadExactlyAsync(len, ct);
                var n = BinaryPrimitives.ReadInt32LittleEndian(len);
                if (n == 0) break;
                if (n < 0 || n % (4 * info.Channels) != 0) throw new InvalidDataException("foo_kna: bad block size " + n);
                if (buf.Length < n) buf = new byte[n];
                await p.ReadExactlyAsync(buf.AsMemory(0, n), ct);
                w.WriteFloat(buf.AsSpan(0, n));
                frames += n / (4 * info.Channels);
                if (progress is not null && info.Length > 0) progress(Math.Min(100, frames * 100.0 / (info.Length * info.Rate)));
            }
        }
        using (var trailer = JsonDocument.Parse(await ReadLineAsync(p, ct) ?? "{}"))
        {
            if (!trailer.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                File.Delete(tmp);
                throw new InvalidOperationException(L.T("foobar2000 could not decode it: {0}", Str(trailer.RootElement, "error") ?? L.T("the stream ended early")));
            }
        }
        File.Move(tmp, wav, overwrite: true);
        return info;
    }

    /// <summary>A file's length and tags as foobar2000 reads them: every field with all its values, foobar2000's own names.</summary>
    public Task<(double Seconds, Dictionary<string, string[]> Tags)> ReadTagsAsync(string path, CancellationToken ct) =>
        TagsAsync(new() { ["op"] = "tags", ["v"] = ProtocolVersion, ["path"] = path, ["subsong"] = 0 }, ct);

    /// <summary>
    /// Sets the named fields (no values: removed) through foobar2000's tag engine, the others left alone; returns what
    /// the file has afterwards.
    /// </summary>
    public Task<(double Seconds, Dictionary<string, string[]> Tags)> WriteTagsAsync(string path, IReadOnlyDictionary<string, string[]> fields, CancellationToken ct) =>
        TagsAsync(new() { ["op"] = "settags", ["v"] = ProtocolVersion, ["path"] = path, ["subsong"] = 0, ["meta"] = fields }, ct);   // "meta" last: see the protocol

    private async Task<(double, Dictionary<string, string[]>)> TagsAsync(Dictionary<string, object> request, CancellationToken ct)
    {
        await using var p = await ConnectAsync(TimeSpan.FromSeconds(5), ct);
        await SendAsync(p, request, ct);
        using var doc = JsonDocument.Parse(await ReadLineAsync(p, ct) ?? throw new IOException(L.T("foobar2000 closed the connection without an answer.")));
        var r = doc.RootElement;
        if (!r.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException(Str(r, "error") is "unknown request"
                ? L.T("The foo_kna in foobar2000 is an older one: update it in Settings → foobar2000.")
                : L.T("foobar2000 could not handle its tags: {0}", Str(r, "error") ?? "?"));
        var tags = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            foreach (var m in meta.EnumerateObject())
                tags[m.Name] = [.. m.Value.EnumerateArray().Select(v => v.GetString() ?? "")];
        return (r.TryGetProperty("length", out var len) && len.ValueKind == JsonValueKind.Number ? len.GetDouble() : 0, tags);
    }

    internal static FoobarDecodeInfo ParseHeader(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        if (!r.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException(L.T("foobar2000 could not decode it: {0}", Str(r, "error") ?? "?"));
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            foreach (var m in meta.EnumerateObject())
            {
                var values = m.Value.ValueKind == JsonValueKind.Array
                    ? m.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList()
                    : m.Value.ValueKind == JsonValueKind.String ? [m.Value.GetString()!] : [];
                if (values.Count > 0) tags[TagKey(m.Name)] = string.Join(";", values);
            }
        int rate = Int(r, "rate"), channels = Int(r, "channels");
        if (rate <= 0 || channels is <= 0 or > 32) throw new InvalidDataException("foo_kna: bad format " + rate + " Hz, " + channels + " ch");
        return new(rate, channels, (uint)Int(r, "mask"), Int(r, "bits"), r.TryGetProperty("float", out var f) && f.ValueKind == JsonValueKind.True,
            !r.TryGetProperty("lossless", out var l) || l.ValueKind != JsonValueKind.False,
            r.TryGetProperty("length", out var len) && len.ValueKind == JsonValueKind.Number ? len.GetDouble() : 0, Str(r, "codec"), tags, Str(r, "dsp"));
    }

    /// <summary>foobar2000's field names as ffprobe gives them (what the planner reads).</summary>
    private static string TagKey(string name) => name.ToLowerInvariant() switch
    {
        "tracknumber" => "track",
        "discnumber" => "disc",
        "album artist" => "album_artist",
        var k => k,
    };

    private async Task<NamedPipeClientStream> ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var p = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await p.ConnectAsync((int)timeout.TotalMilliseconds, ct); return p; }
        catch { await p.DisposeAsync(); throw; }
    }

    private static async Task SendAsync(Stream p, Dictionary<string, object> request, CancellationToken ct)
    {
        await p.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n"), ct);
        await p.FlushAsync(ct);
    }

    /// <summary>One UTF-8 line, read byte by byte so nothing after it (the samples) is swallowed.</summary>
    private static async Task<string?> ReadLineAsync(Stream p, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await p.ReadAsync(one, ct) == 0) return bytes.Count > 0 ? System.Text.Encoding.UTF8.GetString([.. bytes]) : null;
            if (one[0] == '\n') return System.Text.Encoding.UTF8.GetString([.. bytes]);
            if (bytes.Count > 4 << 20) throw new InvalidDataException("foo_kna: line too long");
            bytes.Add(one[0]);
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? (int)Math.Clamp(n, int.MinValue, uint.MaxValue) : 0;

    // ------------------------------------------------------------ finding it

    /// <summary>
    /// The companion ready to use, or why not. When foobar2000 has foo_kna but is not running, it is started hidden
    /// (<c>/hide</c>, hydrogenaudio "foobar2000: Commandline Guide"; on macOS with <c>open</c>) and waited for.
    /// </summary>
    public static async Task<(Foobar2000Companion? Companion, string? Why)> ConnectAsync(string? foobar2000Path, CancellationToken ct)
    {
        var link = new Foobar2000Companion(Settings.AppEnv.Get("FOOBAR2000_PIPE"));
        if (await link.HelloAsync(TimeSpan.FromMilliseconds(800), ct) is not null) return (link, null);
        var fb = Foobar2000.Find(foobar2000Path);
        if (fb is null) return (null, L.T("foobar2000 was not found (Settings → foobar2000)."));
        if (!fb.UserComponents.Contains("foo_kna", StringComparer.OrdinalIgnoreCase))
            return (null, L.T("foobar2000 {0} is there, but without KnA's foo_kna component.", fb.Version ?? ""));
        // it is closed now: the moment to bring an older foo_kna up to this KnA's (a failure leaves the old one working)
        if (Foobar2000.BundledCompanion() is { } package && Foobar2000.CompanionOutdated(fb, package))
            try { Foobar2000.InstallCompanion(fb, package); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException) { }
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return (null, L.T("foobar2000 is started by KnA only on Windows and macOS: start it yourself."));
        // macOS: open(1)'s -g (stays behind) and -j (launched hidden)
        var start = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open", ["-g", "-j", "-a", fb.Folder]) { UseShellExecute = false }
            : new ProcessStartInfo(fb.Executable, "/hide") { UseShellExecute = false, WorkingDirectory = fb.Folder };
        try { Process.Start(start)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (null, L.T("foobar2000 could not be started: {0}", e.Message)); }
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(500, ct);
            if (await link.HelloAsync(TimeSpan.FromMilliseconds(500), ct) is not null) return (link, null);
        }
        return (null, L.T("foobar2000 was started but foo_kna did not answer."));
    }
}

/// <summary>
/// A WAV writer for decoded samples: WAVE_FORMAT_EXTENSIBLE (channel mask kept), integer 16 / 24 bits or float 32,
/// turned into RF64 at the end when the data passes 4 GB (EBU Tech 3306: a JUNK chunk reserved for "ds64").
/// </summary>
public sealed class WavWriter : IAsyncDisposable
{
    private readonly FileStream _f;
    private readonly int _bits, _channels;
    private readonly bool _float;
    private long _data;
    private const int DataStart = 12 + 36 + 48 + 8;   // RIFF+WAVE, JUNK (8+28), fmt (8+40), data header

    public WavWriter(string path, int rate, int channels, uint mask, int bits, bool isFloat)
    {
        (_bits, _channels, _float) = (bits, channels, isFloat);
        _f = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.Asynchronous);
        var h = new byte[DataStart];
        var s = h.AsSpan();
        "RIFF"u8.CopyTo(s); "WAVE"u8.CopyTo(s[8..]);
        "JUNK"u8.CopyTo(s[12..]); BinaryPrimitives.WriteInt32LittleEndian(s[16..], 28);
        int fmt = 12 + 36;
        "fmt "u8.CopyTo(s[fmt..]); BinaryPrimitives.WriteInt32LittleEndian(s[(fmt + 4)..], 40);
        var f = s[(fmt + 8)..];
        BinaryPrimitives.WriteUInt16LittleEndian(f, 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(f[2..], (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(f[4..], rate);
        int block = channels * bits / 8;
        BinaryPrimitives.WriteInt32LittleEndian(f[8..], rate * block);
        BinaryPrimitives.WriteUInt16LittleEndian(f[12..], (ushort)block);
        BinaryPrimitives.WriteUInt16LittleEndian(f[14..], (ushort)bits);
        BinaryPrimitives.WriteUInt16LittleEndian(f[16..], 22);
        BinaryPrimitives.WriteUInt16LittleEndian(f[18..], (ushort)bits);
        BinaryPrimitives.WriteUInt32LittleEndian(f[20..], mask != 0 ? mask : DefaultMask(channels));
        // KSDATAFORMAT_SUBTYPE_PCM / _IEEE_FLOAT: {0000000x-0000-0010-8000-00aa00389b71}
        byte[] guid = [isFloat ? (byte)3 : (byte)1, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71];
        guid.CopyTo(f[24..]);
        "data"u8.CopyTo(s[(DataStart - 8)..]);
        _f.Write(h);
    }

    /// <summary>WAVE_FORMAT_EXTENSIBLE's usual masks (mono, stereo, … 5.1, 7.1).</summary>
    private static uint DefaultMask(int channels) => channels switch
    {
        1 => 0x4, 2 => 0x3, 3 => 0x7, 4 => 0x33, 5 => 0x37, 6 => 0x3F, 7 => 0x13F, 8 => 0x63F, _ => 0,
    };

    /// <summary>Little-endian float32 interleaved samples, converted to this file's format (rounded, clipped).</summary>
    public void WriteFloat(ReadOnlySpan<byte> samples)
    {
        if (_float) { _f.Write(samples); _data += samples.Length; return; }
        int bytes = _bits / 8, n = samples.Length / 4;
        var outBuf = new byte[n * bytes];
        double scale = _bits == 16 ? 32768.0 : 8388608.0;
        int max = _bits == 16 ? short.MaxValue : 8388607, min = _bits == 16 ? short.MinValue : -8388608;
        for (int i = 0; i < n; i++)
        {
            var v = BinaryPrimitives.ReadSingleLittleEndian(samples[(i * 4)..]);
            var q = (int)Math.Clamp(Math.Round(v * scale), min, max);
            outBuf[i * bytes] = (byte)q;
            outBuf[i * bytes + 1] = (byte)(q >> 8);
            if (bytes == 3) outBuf[i * bytes + 2] = (byte)(q >> 16);
        }
        _f.Write(outBuf);
        _data += outBuf.Length;
    }

    public async ValueTask DisposeAsync()
    {
        if (_data % 2 == 1) _f.WriteByte(0);
        var h = new byte[8];
        long riff = _f.Length - 8;
        if (riff <= uint.MaxValue)
        {
            _f.Position = 4; BinaryPrimitives.WriteUInt32LittleEndian(h, (uint)riff); await _f.WriteAsync(h.AsMemory(0, 4));
            _f.Position = DataStart - 4; BinaryPrimitives.WriteUInt32LittleEndian(h, (uint)_data); await _f.WriteAsync(h.AsMemory(0, 4));
        }
        else
        {
            // RF64: "RF64" with sizes -1, the JUNK chunk becomes ds64 (riff size, data size, sample count, no table)
            var ds = new byte[36];
            "ds64"u8.CopyTo(ds); BinaryPrimitives.WriteInt32LittleEndian(ds.AsSpan(4), 28);
            BinaryPrimitives.WriteInt64LittleEndian(ds.AsSpan(8), riff);
            BinaryPrimitives.WriteInt64LittleEndian(ds.AsSpan(16), _data);
            BinaryPrimitives.WriteInt64LittleEndian(ds.AsSpan(24), _data / (_channels * _bits / 8));
            _f.Position = 0; await _f.WriteAsync("RF64"u8.ToArray()); BinaryPrimitives.WriteUInt32LittleEndian(h, uint.MaxValue); await _f.WriteAsync(h.AsMemory(0, 4));
            _f.Position = 12; await _f.WriteAsync(ds);
            _f.Position = DataStart - 4; await _f.WriteAsync(h.AsMemory(0, 4));
        }
        await _f.DisposeAsync();
    }
}
