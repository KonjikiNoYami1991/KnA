using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace KnA.Core.Tools;

/// <summary>Who made a graphics card: each has its own encoders (NVENC; Quick Sync; AMF; VA-API for the last two on Linux).</summary>
public enum GpuMaker { Nvidia, Intel, Amd }

/// <summary>
/// A cheap description of what the hardware test depends on: the GPUs with their driver versions and the encoder
/// programs (FFmpeg builds, NVEncC / QSVEncC / VCEEncC) with their size and date. Computed at every start in a few
/// milliseconds; when it differs from the one stored with the last test (a new graphics card, a driver update, an
/// updated FFmpeg), the test runs again by itself so the GPU encoders never stay "not detected" or wrong.
/// </summary>
public static partial class MachineFingerprint
{
    /// <summary>The makers of the graphics cards in this machine, integrated ones included.</summary>
    public static IReadOnlySet<GpuMaker> Makers() => Makers(Gpus());

    public static IReadOnlySet<GpuMaker> Makers(IEnumerable<string> gpus) =>
        gpus.Select(MakerOf).Where(m => m is not null).Select(m => m!.Value).ToHashSet();

    /// <summary>
    /// The maker in one line of <see cref="Gpus"/>: the PCI vendor (Linux "0x8086:…", Windows "…|PCI\VEN_10DE&amp;…"), else the
    /// card's name. A driver file's line is no card: Mesa's "radeonsi" is installed on every Linux system.
    /// </summary>
    public static GpuMaker? MakerOf(string line)
    {
        if (line.StartsWith('/') || line.Length == 0) return null;
        if (PciVendor().Match(line) is { Success: true } m)
            return m.Groups[1].Value.ToLowerInvariant() switch { "10de" => GpuMaker.Nvidia, "8086" => GpuMaker.Intel, "1002" => GpuMaker.Amd, _ => null };
        if (line.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return GpuMaker.Nvidia;
        if (IntelName().IsMatch(line)) return GpuMaker.Intel;
        if (AmdName().IsMatch(line)) return GpuMaker.Amd;
        return null;
    }

    /// <summary>
    /// The cards in the lines of <see cref="Gpus"/> with their driver ("" when the system does not say it): by name on Windows, by
    /// maker on Linux. Virtual screens and the drivers' files are no cards.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Cards(IEnumerable<string> gpus) => gpus
        .Select(line => (Line: line, Maker: MakerOf(line))).Where(x => x.Maker is not null && !x.Line.StartsWith("NVRM", StringComparison.Ordinal))
        .Select(x => x.Line.Split('|') is { Length: >= 2 } w ? (Name: ComponentNames.Tidy(w[0]), Driver: w[1].Trim())
            : x.Line.Split(':') is { Length: >= 4 } l ? (Name: MakerName(x.Maker!.Value), Driver: $"{l[2]} {l[3]}".Trim()) : (Name: "", Driver: ""))
        .Where(x => x.Name.Length > 0)
        .GroupBy(x => x.Name).ToDictionary(g => g.Key, g => string.Join(" / ", g.Select(x => x.Driver).Distinct()));

    /// <summary>
    /// The cards and the processor without their driver: what the measured speeds belong to. A driver or an encoder that was
    /// updated leaves them good enough for an estimate, another card does not.
    /// </summary>
    public static string Parts() => Parts(Gpus(), Cpu());

    internal static string Parts(IEnumerable<string> gpus, string cpu) => string.Join(" + ", gpus
        .Where(line => MakerOf(line) is not null && !line.StartsWith("NVRM", StringComparison.Ordinal))
        .Select(line => line.Split('|') is { Length: >= 2 } w ? w[0].Trim() : string.Join(':', line.Split(':').Take(2)))
        .Order(StringComparer.Ordinal).Append(cpu));

    internal static string MakerName(GpuMaker m) => m switch { GpuMaker.Nvidia => "NVIDIA", GpuMaker.Intel => "Intel", _ => "AMD" };

    [GeneratedRegex(@"(?:^0x|VEN_)([0-9a-f]{4})", RegexOptions.IgnoreCase)] private static partial Regex PciVendor();
    [GeneratedRegex(@"Intel.*(Graphics|Arc|Iris)", RegexOptions.IgnoreCase)] private static partial Regex IntelName();
    [GeneratedRegex(@"Radeon|\bAMD\b", RegexOptions.IgnoreCase)] private static partial Regex AmdName();

    public static string Compute(FfmpegTools? tools, IEnumerable<string>? customBuilds = null)
    {
        var parts = new List<string>(Gpus());
        if (tools is not null)
            foreach (var exe in new[] { tools.Ffmpeg, tools.NvencC, tools.QsvencC, tools.VceencC })
                parts.Add(FileStamp(exe));
        foreach (var b in customBuilds ?? []) parts.Add(FileStamp(b));
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', parts)));
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    /// <summary>Program file: path, size and date (an update changes them).</summary>
    internal static string FileStamp(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "-";
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return path; }
    }

    /// <summary>The processor's name, as the system says it.</summary>
    public static string Cpu()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "?";
            if (OperatingSystem.IsLinux())
                return File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? "?";
            if (OperatingSystem.IsMacOS()) return Sysctl("machdep.cpu.brand_string") ?? "?";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return "?";
    }

    /// <summary>
    /// A text value of the system, asked directly (man 3 sysctl). Not through the "sysctl" program: the window's own thread asks
    /// too, and waiting there for an asynchronous answer never ends (seen on a real Mac, at the end of the compatibility test).
    /// </summary>
    private static string? Sysctl(string name)
    {
        nint size = 0;
        if (sysctlbyname(name, null, ref size, 0, 0) != 0 || size <= 0) return null;
        var value = new byte[size];
        if (sysctlbyname(name, value, ref size, 0, 0) != 0) return null;
        return System.Text.Encoding.UTF8.GetString(value, 0, (int)size).TrimEnd('\0').Trim() is { Length: > 0 } text ? text : null;
    }

    [System.Runtime.InteropServices.DllImport("libSystem.dylib")]
    private static extern int sysctlbyname([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string name,
        byte[]? value, ref nint size, nint newValue, nint newSize);

    /// <summary>The GPUs and their drivers, as the system lists them (no external program is started).</summary>
    public static IEnumerable<string> Gpus()
    {
        var list = new List<string>();
        try
        {
            if (OperatingSystem.IsWindows()) list.AddRange(WindowsGpus());
            else if (OperatingSystem.IsLinux()) list.AddRange(LinuxGpus());
            else if (OperatingSystem.IsMacOS()) list.Add("macOS " + Environment.OSVersion.VersionString + " " + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static IEnumerable<string> LinuxGpus()
    {
        const string drm = "/sys/class/drm";
        if (Directory.Exists(drm))
            foreach (var card in Directory.GetDirectories(drm, "card*").Where(d => !Path.GetFileName(d).Contains('-')))
            {
                var dev = Path.Combine(card, "device");
                string Read(string f) { try { return File.ReadAllText(Path.Combine(dev, f)).Trim(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }
                var driver = "";
                try { if (Directory.Exists(Path.Combine(dev, "driver"))) driver = Path.GetFileName(new DirectoryInfo(Path.Combine(dev, "driver")).ResolveLinkTarget(true)?.FullName ?? ""); }
                catch (IOException) { }
                yield return $"{Read("vendor")}:{Read("device")}:{driver}:{ModuleVersion(driver)}";
            }
        foreach (var f in new[] { "/proc/driver/nvidia/version", "/sys/module/nvidia/version" })
            if (File.Exists(f)) yield return File.ReadLines(f).FirstOrDefault()?.Trim() ?? "";
        // VA-API / Vulkan / Level Zero user-space drivers come with the system: their packages' dates.
        foreach (var f in new[] { "/usr/lib/x86_64-linux-gnu/dri/iHD_drv_video.so", "/usr/lib/x86_64-linux-gnu/dri/radeonsi_drv_video.so",
                     "/usr/lib/x86_64-linux-gnu/libvpl.so.2", "/usr/lib/x86_64-linux-gnu/libamfrt64.so.1", "/usr/lib/x86_64-linux-gnu/libnvidia-encode.so.1" })
            if (File.Exists(f)) yield return FileStamp(f);
    }

    private static string ModuleVersion(string driver)
    {
        if (driver.Length == 0) return "";
        try { var f = $"/sys/module/{driver}/version"; return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IEnumerable<string> WindowsGpus()
    {
        // Display adapters class: one subkey per adapter with its name and driver version.
        using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (cls is null) yield break;
        foreach (var name in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
        {
            using var k = cls.OpenSubKey(name);
            if (k?.GetValue("DriverDesc") is string desc)
                yield return $"{desc}|{k.GetValue("DriverVersion")}|{k.GetValue("MatchingDeviceId")}";
        }
    }
}
