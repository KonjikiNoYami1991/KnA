using System.Globalization;
using System.Text.RegularExpressions;
using KnA.Core.Processing;

namespace KnA.Core.Tools;

/// <summary>An NVIDIA card as "nvidia-smi -q" tells it; null: the card does not say.</summary>
public sealed record NvidiaState(string Name, int? Temperature, int? Width, int? MaxWidth, bool TooHot, bool PowerBrake);

public enum DriveHealth { Healthy, Warning, Failing, Unknown }

/// <summary>A disk as the system judges it, without its serial number.</summary>
public sealed record DriveState(string Name, bool? Ssd, DriveHealth Health);

/// <summary>
/// The state of the computer's parts, only from what the system tells without an administrator's rights. What it does not
/// tell stays unknown: no figure is guessed.
/// </summary>
public static partial class ComponentHealth
{
    /// <summary>
    /// "nvidia-smi -q" (https://docs.nvidia.com/deploy/nvidia-smi/index.html): one block per card. The two thermal reasons are
    /// the driver slowing the card down because of the heat, the power brake is the power supply asking for it.
    /// </summary>
    public static IReadOnlyList<NvidiaState> ParseNvidia(string text)
    {
        var cards = new List<NvidiaState>();
        foreach (var block in Card().Split(text.Replace("\r", "")).Skip(1))
        {
            string? Value(string key) => Regex.Match(block, $@"^\s*{key}\s*:\s*(.+?)\s*$", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
            static int? Number(string? s) => s is not null && Digits().Match(s) is { Success: true } m ? int.Parse(m.Value, CultureInfo.InvariantCulture) : null;
            var link = Regex.Match(block, @"^\s*Link Width\s*\n\s*Max\s*:\s*(\S+).*\n\s*Current\s*:\s*(\S+)", RegexOptions.Multiline);
            bool Active(string key) => Value(key) == "Active";
            cards.Add(new NvidiaState(Value("Product Name") ?? "NVIDIA", Number(Value("GPU Current Temp")), link.Success ? Number(link.Groups[2].Value) : null,
                link.Success ? Number(link.Groups[1].Value) : null, Active("HW Thermal Slowdown") || Active("SW Thermal Slowdown"), Active("HW Power Brake Slowdown") || Active("HW Power Brake")));
        }
        return cards;
    }

    [GeneratedRegex(@"^GPU [0-9A-Fa-f]+:.*$", RegexOptions.Multiline)] private static partial Regex Card();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();

    /// <summary>
    /// The AMF versions VCEEncC prints: the driver's own ("Runtime") and the one it was made for ("SDK"). AMD ships each with a
    /// driver (https://github.com/GPUOpen-LibrariesAndSDKs/AMF, README): an older runtime is an older driver.
    /// </summary>
    public static (Version Runtime, Version Sdk)? ParseAmf(string? log) =>
        log is not null && Amf().Match(log) is { Success: true } m && Version.TryParse(m.Groups[1].Value, out var r) && Version.TryParse(m.Groups[2].Value, out var s) ? (r, s) : null;

    [GeneratedRegex(@"AMF:\s+Runtime (\d+(?:\.\d+)+) / SDK (\d+(?:\.\d+)+)")] private static partial Regex Amf();

    // ---------------------------------------------------------------- disks

    /// <summary>The disks the system watches; empty: it does not say (a container, Linux without root, a virtual machine).</summary>
    public static async Task<IReadOnlyList<DriveState>> DrivesAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // The raw numbers: as text they change with the PowerShell module that happens to be loaded.
                var r = await ProcessRunner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                    "[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-CimInstance -Namespace root/Microsoft/Windows/Storage -ClassName MSFT_PhysicalDisk | ForEach-Object { $p=$_.CimInstanceProperties; '{0}|{1}|{2}' -f $p['HealthStatus'].Value, $p['MediaType'].Value, $p['FriendlyName'].Value }"],
                    timeout: TimeSpan.FromSeconds(30), ct: ct);
                return ParseWindowsDrives(r.StdOut);
            }
            if (OperatingSystem.IsMacOS())
            {
                var r = await ProcessRunner.RunAsync("/usr/sbin/diskutil", ["info", "disk0"], timeout: TimeSpan.FromSeconds(30), ct: ct);
                return ParseDiskutil(r.StdOut);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
        return [];
    }

    /// <summary>MSFT_PhysicalDisk (https://learn.microsoft.com/windows-hardware/drivers/storage/msft-physicaldisk): health 0 / 1 / 2 / 5, kind 3 HDD, 4 SSD.</summary>
    internal static IReadOnlyList<DriveState> ParseWindowsDrives(string text) => text.Split('\n').Select(l => l.Trim().Split('|', 3)).Where(p => p.Length == 3)
        .Select(p => new DriveState(p[2].Trim(), p[1] switch { "3" => false, "4" => true, _ => null },
            p[0] switch { "0" => DriveHealth.Healthy, "1" => DriveHealth.Warning, "2" => DriveHealth.Failing, _ => DriveHealth.Unknown })).ToList();

    /// <summary>"diskutil info": "SMART Status: Verified", "Failing", "Not Supported" (external disks).</summary>
    internal static IReadOnlyList<DriveState> ParseDiskutil(string text)
    {
        string? Value(string key) => Regex.Match(text, $@"^\s*{key}:\s*(.+?)\s*$", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
        if (Value("SMART Status") is not { } smart) return [];
        return [new DriveState(Value("Device / Media Name") ?? "", Value("Solid State") switch { "Yes" => true, "No" => false, _ => null },
            smart switch { "Verified" => DriveHealth.Healthy, "Failing" => DriveHealth.Failing, _ => DriveHealth.Unknown })];
    }

    /// <summary>
    /// How many times Linux saw the processor slow itself down because of the heat, since it was started; null when it does
    /// not count them (AMD and ARM processors, virtual machines).
    /// </summary>
    public static long? ProcessorThrottles()
    {
        const string cpus = "/sys/devices/system/cpu";
        if (!OperatingSystem.IsLinux() || !Directory.Exists(cpus)) return null;
        long? sum = null;
        try
        {
            foreach (var cpu in Directory.GetDirectories(cpus, "cpu*"))
                if (Path.Combine(cpu, "thermal_throttle", "core_throttle_count") is var f && File.Exists(f) && long.TryParse(File.ReadAllText(f).Trim(), out var n)) sum = (sum ?? 0) + n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return sum;
    }

    /// <summary>
    /// Bytes per second really written to the disk under a folder: at most 256 MB, at most about eight seconds, deleted at once.
    /// Random data, because some disks compress; the system's cache is bypassed or emptied, or memory would be measured.
    /// </summary>
    public static async Task<double> WriteSpeedAsync(string folder, CancellationToken ct, int megabytes = 256)
    {
        var path = Path.Combine(folder, "write-" + Guid.NewGuid().ToString("N")[..8]);
        var block = new byte[4 << 20];
        Random.Shared.NextBytes(block);
        try
        {
            await using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous | FileOptions.WriteThrough);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long written = 0;
            while (written < (long)megabytes << 20 && sw.Elapsed.TotalSeconds < 8)
            {
                await f.WriteAsync(block, ct);
                written += block.Length;
            }
            f.Flush(flushToDisk: true);
            return written / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        }
        finally { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
}
