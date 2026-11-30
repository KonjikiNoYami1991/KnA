using System.Diagnostics;
using System.Runtime.InteropServices;
using KnA.Core.Localization;

namespace KnA.Core.Platform;

/// <summary>
/// Keeps the computer awake while it serves a source to a KnA server (streaming mode): Windows SetThreadExecutionState
/// on a thread of its own, macOS caffeinate (part of the system) waiting on KnA's process, Linux logind's sleep / idle
/// inhibitor lock over D-Bus. Counted: the system may sleep again when the last holder lets go.
/// </summary>
public static class SleepInhibitor
{
    private static readonly object Lock = new();
    private static int _holders;
    private static IDisposable? _active;

    /// <summary>Null when this system has no way to keep itself awake that KnA can use (said once, plainly).</summary>
    public static string? Unavailable { get; private set; }

    public static IDisposable Acquire(string reason)
    {
        lock (Lock)
        {
            if (_holders++ == 0)
            {
                try { _active = Start(reason); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
                {
                    _active = null;
                    Unavailable = ex.Message;
                }
            }
        }
        return new Holder();
    }

    public static bool Active { get { lock (Lock) return _holders > 0 && _active is not null; } }

    private sealed class Holder : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (Lock)
            {
                if (--_holders > 0) return;
                try { _active?.Dispose(); } catch (Exception) { }
                _active = null;
            }
        }
    }

    private static IDisposable? Start(string reason)
    {
        if (OperatingSystem.IsWindows()) return new WindowsAwake();
        if (OperatingSystem.IsMacOS())
        {
            // caffeinate -i: no idle sleep; -w: until KnA's process ends (also if KnA is killed).
            var p = Process.Start(new ProcessStartInfo("/usr/bin/caffeinate", ["-i", "-w", Environment.ProcessId.ToString()])
                { UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException(L.T("caffeinate did not start."));
            return new Callback(() => { try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { } p.Dispose(); });
        }
        if (OperatingSystem.IsLinux())
        {
            var fd = Task.Run(() => LinuxDBus.InhibitSleepAsync("KnA", reason)).GetAwaiter().GetResult();
            return fd ?? throw new InvalidOperationException(L.T("No logind on this system: KnA can't keep it awake by itself — keep it from sleeping until the server has read the file."));
        }
        return null;
    }

    private sealed class Callback(Action a) : IDisposable { public void Dispose() => a(); }

    /// <summary>ES_CONTINUOUS | ES_SYSTEM_REQUIRED held by a thread that lives until released.</summary>
    private sealed class WindowsAwake : IDisposable
    {
        private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        private readonly ManualResetEventSlim _release = new();

        public WindowsAwake()
        {
            var started = new ManualResetEventSlim();
            new Thread(() =>
            {
                SetThreadExecutionState(Continuous | SystemRequired);
                started.Set();
                _release.Wait();
                SetThreadExecutionState(Continuous);
            }) { IsBackground = true, Name = "KnA keep awake" }.Start();
            started.Wait(5000);
        }

        public void Dispose() => _release.Set();
    }
}
