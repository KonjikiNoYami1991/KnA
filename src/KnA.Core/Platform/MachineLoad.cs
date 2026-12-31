using System.Runtime.InteropServices;

namespace KnA.Core.Platform;

/// <summary>How busy the machine is: processor 0–100, memory in bytes (null: this system does not say), seconds since KnA started.</summary>
public sealed record MachineState(double? Processor, long? MemoryUsed, long? MemoryTotal, double Uptime);

/// <summary>
/// Load of the whole machine (not of KnA alone), read from the system itself: /proc on Linux, GetSystemTimes and
/// GlobalMemoryStatusEx on Windows, the Mach host statistics on macOS (xnu's osfmk/mach/host_info.h, vm_statistics.h).
/// The processor's figure is the average since the previous reading.
/// </summary>
public sealed class MachineLoad
{
    private readonly object _lock = new();
    private readonly long _started = Environment.TickCount64;
    private (ulong Busy, ulong Total)? _last;
    private long _readAt;
    private MachineState? _state;

    /// <summary>The first reading waits a moment to have two samples; readings closer than a second share one answer.</summary>
    public MachineState Read()
    {
        lock (_lock)
        {
            var now = Environment.TickCount64;
            if (_state is not null && now - _readAt < 1000) return _state;
            // The previous sample is too old to say anything about now.
            if (_last is null || now - _readAt > 60_000)
            {
                _last = Try(Ticks);
                Thread.Sleep(250);
            }
            var ticks = Try(Ticks);
            double? cpu = ticks is { } t && _last is { } l && t.Total > l.Total && t.Busy >= l.Busy
                ? Math.Clamp(100.0 * (t.Busy - l.Busy) / (t.Total - l.Total), 0, 100) : null;
            _last = ticks;
            _readAt = Environment.TickCount64;
            var memory = Try(Memory);
            return _state = new MachineState(cpu is { } c ? Math.Round(c, 1) : null, memory?.Used, memory?.Total, (_readAt - _started) / 1000.0);
        }
    }

    private static T? Try<T>(Func<T?> read) where T : struct
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static (ulong Busy, ulong Total)? Ticks()
    {
        if (OperatingSystem.IsLinux()) return ParseStat(File.ReadLines("/proc/stat").First());
        if (OperatingSystem.IsWindows())
            // The kernel's time includes the idle time.
            return GetSystemTimes(out var idle, out var kernel, out var user) ? ((ulong)(kernel + user - idle), (ulong)(kernel + user)) : null;
        if (OperatingSystem.IsMacOS())
        {
            var t = new uint[4];   // user, system, idle, nice
            uint count = 4;
            if (host_statistics(Host, 3, t, ref count) != 0) return null;
            ulong busy = (ulong)t[0] + t[1] + t[3];
            return (busy, busy + t[2]);
        }
        return null;
    }

    /// <summary>The "cpu" line of /proc/stat: user nice system idle iowait irq softirq steal (guest is already in user).</summary>
    internal static (ulong Busy, ulong Total)? ParseStat(string line)
    {
        var v = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(ulong.Parse).ToArray();
        if (v.Length < 4) return null;
        ulong total = 0;
        foreach (var x in v) total += x;
        return (total - v[3] - (v.Length > 4 ? v[4] : 0), total);
    }

    private static (long Used, long Total)? Memory()
    {
        if (OperatingSystem.IsLinux()) return ParseMeminfo(File.ReadLines("/proc/meminfo"));
        if (OperatingSystem.IsWindows())
        {
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref m) ? ((long)(m.TotalPhys - m.AvailPhys), (long)m.TotalPhys) : null;
        }
        if (OperatingSystem.IsMacOS())
        {
            var v = new uint[40];
            uint count = 38;   // up to total_uncompressed_pages_in_compressor, which every supported macOS has
            if (host_statistics64(Host, 4, v, ref count) != 0) return null;
            // As Activity Monitor counts it: programs' pages that cannot be thrown away, wired and compressed ones.
            long pages = (long)v[35] - v[22] + v[3] + v[32];
            return (pages * Environment.SystemPageSize, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        }
        return null;
    }

    internal static (long Used, long Total)? ParseMeminfo(IEnumerable<string> lines)
    {
        long? total = null, available = null;
        foreach (var l in lines)
        {
            if (l.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Kb(l);
            else if (l.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = Kb(l);
            if (total is { } t && available is { } a) return (t - a, t);
        }
        return null;
        static long Kb(string l) => long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    // One port for the process: each mach_host_self() call takes another reference to it.
    private static uint s_host;
    private static uint Host => s_host != 0 ? s_host : s_host = mach_host_self();

    [DllImport("libSystem.dylib")]
    private static extern uint mach_host_self();

    [DllImport("libSystem.dylib")]
    private static extern int host_statistics(uint host, int flavor, [In, Out] uint[] info, ref uint count);

    [DllImport("libSystem.dylib")]
    private static extern int host_statistics64(uint host, int flavor, [In, Out] uint[] info, ref uint count);
}
