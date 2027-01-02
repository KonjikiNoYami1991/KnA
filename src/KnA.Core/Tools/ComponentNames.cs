using System.Text.RegularExpressions;
using KnA.Core.Encoding;
using KnA.Core.Processing;

namespace KnA.Core.Tools;

/// <summary>The names a person knows the parts of the computer by ("the card on the box"), read from the system each time.</summary>
public static partial class ComponentNames
{
    /// <summary>The card an encoder runs on, or the processor; null when the system does not name it.</summary>
    /// <param name="vaapiNode">The render node VA-API encodes on.</param>
    /// <param name="nvidiaSmi">The output of "nvidia-smi -q", the only one that knows which NVIDIA cards are really there.</param>
    public static string? Of(EncoderBackend b, string? vaapiNode, string? nvidiaSmi)
    {
        if (b is EncoderBackend.Software or EncoderBackend.VideoToolbox) return Chip(b, Tidy(MachineFingerprint.Cpu()));
        if (b == EncoderBackend.Nvenc && nvidiaSmi is not null && ComponentHealth.ParseNvidia(nvidiaSmi) is { Count: > 0 } cards) return Join(cards.Select(c => c.Name));
        if (b == EncoderBackend.Vaapi) return Linux(Path.GetFileName(vaapiNode ?? VideoEncoders.DefaultVaapiDevice));
        GpuMaker? maker = b switch { EncoderBackend.Nvenc => GpuMaker.Nvidia, EncoderBackend.Qsv => GpuMaker.Intel, EncoderBackend.Amf => GpuMaker.Amd, _ => null };
        if (maker is null) return null;
        if (OperatingSystem.IsWindows()) return Join(FromLines(MachineFingerprint.Gpus(), maker.Value));
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/sys/class/drm")) return null;
        return Join(Directory.GetDirectories("/sys/class/drm", "renderD*").Select(Path.GetFileName)
            .Where(n => MachineFingerprint.MakerOf(Read(n!, "vendor") + ":") == maker).Select(n => Linux(n!)).OfType<string>());
    }

    /// <summary>
    /// The processor, or the encoder that is part of it on a Mac with Apple's own: one name on the box for both, so each says
    /// which half it is ("yes with Apple M1; no with Apple M1" told nothing).
    /// </summary>
    internal static string? Chip(EncoderBackend b, string cpu)
    {
        bool apple = cpu.StartsWith("Apple", StringComparison.Ordinal);
        if (b == EncoderBackend.VideoToolbox) return apple ? $"{cpu} (VideoToolbox)" : null;
        return cpu.Length <= 1 ? null : apple ? $"{cpu} ({Localization.L.T("Processor").ToLowerInvariant()})" : cpu;
    }

    /// <summary>
    /// The graphics cards in the answer of macOS' "system_profiler SPDisplaysDataType -json", with the number of cores where it is
    /// told. The screens listed in there, with their names and serial numbers, are left out.
    /// </summary>
    internal static IReadOnlyList<string> MacCards(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("SPDisplaysDataType", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array) return [];
            string? Text(System.Text.Json.JsonElement card, string key) =>
                card.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s ? s : null;
            return [.. list.EnumerateArray().Select(c => (Name: Text(c, "sppci_model") ?? Text(c, "_name"), Cores: Text(c, "sppci_cores")))
                .Where(c => c.Name is not null).Select(c => c.Cores is null ? c.Name! : $"{c.Name} ({c.Cores} cores)")];
        }
        catch (System.Text.Json.JsonException) { return []; }
    }

    /// <summary>The names in Windows' list ("name|driver|PCI id") of one maker's cards.</summary>
    internal static IEnumerable<string> FromLines(IEnumerable<string> gpus, GpuMaker maker) =>
        gpus.Where(g => MachineFingerprint.MakerOf(g) == maker).Select(g => Tidy(g.Split('|')[0]));

    /// <summary>Two cards of one maker: KnA does not know which one the driver gave it.</summary>
    private static string? Join(IEnumerable<string> names) => string.Join(" / ", names.Where(n => n.Length > 0).Distinct()) is { Length: > 0 } s ? s : null;

    /// <summary>Without what only fills the line: "(TM)", "8-Core Processor", "CPU @ 3.60GHz".</summary>
    internal static string Tidy(string name) => Filler().Replace(name, " ") is var s ? Spaces().Replace(s, " ").Trim() : name;

    [GeneratedRegex(@"\((TM|R|C)\)|\b\d+-Core Processor\b|\bCPU\b|@ [\d.]+ ?GHz|\bwith Radeon.*$", RegexOptions.IgnoreCase)] private static partial Regex Filler();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private static string Read(string node, string file)
    {
        try { return File.ReadAllText($"/sys/class/drm/{node}/device/{file}").Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string? Linux(string node)
    {
        string vendor = Read(node, "vendor"), device = Read(node, "device");
        if (vendor.Length < 6 || device.Length < 6) return null;
        // The list every distribution carries (package "hwdata" or "pci.ids"); without it, the maker and the number.
        foreach (var f in new[] { "/usr/share/misc/pci.ids", "/usr/share/hwdata/pci.ids" })
            try { if (File.Exists(f) && FromPciIds(File.ReadLines(f), vendor[2..], device[2..]) is { } name) return name; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var maker = MachineFingerprint.MakerOf(vendor + ":") switch { GpuMaker.Nvidia => "NVIDIA", GpuMaker.Intel => "Intel", GpuMaker.Amd => "AMD", _ => "PCI" };
        return $"{maker} {device[2..]}";
    }

    /// <summary>pci.ids: a maker's line begins with its number, its devices follow with one tab (https://pci-ids.ucw.cz/).</summary>
    internal static string? FromPciIds(IEnumerable<string> lines, string vendor, string device)
    {
        bool inside = false;
        foreach (var l in lines)
        {
            if (l.Length == 0 || l[0] == '#') continue;
            if (l[0] != '\t') { if (inside) return null; inside = l.StartsWith(vendor + "  ", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inside || l.StartsWith("\t\t", StringComparison.Ordinal) || !l.StartsWith("\t" + device + "  ", StringComparison.OrdinalIgnoreCase)) continue;
            var name = l[(device.Length + 3)..].Trim();
            // "Chip [Name on the box]": the second is the one people know.
            if (name.IndexOf('[') is >= 0 and var i && name.EndsWith(']')) name = name[(i + 1)..^1];
            var maker = vendor.ToLowerInvariant() switch { "10de" => "NVIDIA ", "8086" => "Intel ", "1002" => "AMD ", _ => "" };
            return maker + name;
        }
        return null;
    }

    /// <summary>"nvidia-smi -q", or null: no NVIDIA driver, or it does not answer.</summary>
    public static async Task<string?> NvidiaSmiAsync(CancellationToken ct)
    {
        if (FfmpegLocator.LocateTool(["nvidia-smi"], Path.GetTempPath()) is not { } smi) return null;
        try
        {
            var r = await ProcessRunner.RunAsync(smi, ["-q"], timeout: TimeSpan.FromSeconds(20), ct: ct);
            return r.ExitCode == 0 ? r.StdOut : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return null; }
    }
}
