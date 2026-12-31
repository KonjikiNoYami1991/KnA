using System.Globalization;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Platform;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

/// <summary>
/// Whether the parts of the computer are well, and whether one of them slows conversions down or puts them at risk. Only what
/// the system tells without an administrator's rights; the heat is read during the speed tests, which run anyway: nothing here
/// stresses the computer. Anything to look at comes with what to do; what cannot be read is said, not judged.
/// </summary>
public sealed partial class HardwareCheck
{
    /// <summary>KnA's own measure: under it, a fast card waits for the disk (an Ultra HD Blu-ray alone is up to 16 MB for each second of film).</summary>
    private const double SlowDisk = 40e6;
    /// <summary>KnA's own measure: a 4K encode with a few filters can need this much.</summary>
    private const long LittleMemory = 2L << 30;

    private string? _nvidiaSmi;
    private (Version Runtime, Version Sdk)? _amf;

    private void Health(string name, CheckState state, string detail, string? advice = null, double seconds = 0) =>
        Add(new CheckResult(L.T("Health of the computer"), name, state, detail, seconds) { Topic = CheckTopic.Health, Advice = advice });

    private async Task HealthChecksAsync(FfmpegCapabilities caps, CancellationToken ct)
    {
        bool container = ComponentManager.IsContainer();
        if (container && caps.Encoders.All(e => !e.Usable || e.Backend == EncoderBackend.Software) && MachineFingerprint.Makers().Count > 0)
            Health(L.T("Graphics card"), CheckState.Warning, ContainerCard().Detail, ContainerCard().Advice);
        Memory(MachineLoadNow(), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        await DisksAsync(container, ct);
    }

    internal static (string Detail, string Advice) ContainerCard() => (L.T("The computer has one, but KnA runs in a container that cannot use it."),
        L.T("Give the card to the container, as KnA's Docker guide says (--device /dev/dri, or --gpus all for NVIDIA), then test again."));

    internal static string LittleRoom() => L.T("Free some space, or choose another disk in Settings: a film may not fit, and the conversion would stop.");

    /// <summary>Why the system did not tell the state of its disks.</summary>
    internal static string DrivesUnread(bool container) => container ? L.T("not visible from a container: look at it on the computer or NAS itself")
        : OperatingSystem.IsLinux() ? L.T("Linux tells it to administrators only: \"smartctl -H\", or the page of your NAS") : L.T("could not be read here");

    private static (long Used, long Total)? MachineLoadNow() => new MachineLoad().Read() is { MemoryUsed: { } used, MemoryTotal: { } total } ? (used, total) : null;

    private void Memory((long Used, long Total)? memory, long allowed)
    {
        if (MemoryHealth(memory, allowed) is var (state, detail, advice)) Health(L.T("Memory"), state, detail, advice);
    }

    /// <param name="allowed">What this process may use: less than the total in a container with a limit.</param>
    internal static (CheckState State, string Detail, string? Advice) MemoryHealth((long Used, long Total)? memory, long allowed)
    {
        if (memory is not var (used, total)) return (CheckState.Skipped, L.T("could not be read here"), null);
        long free = total - used;
        bool limited = allowed > 0 && allowed < total * 0.9;
        var text = L.T("{0} free of {1}", Gb(limited ? Math.Min(free, allowed) : free), Gb(total)) + (limited ? "; " + L.T("KnA may use {0}", Gb(allowed)) : "");
        if (limited && allowed < LittleMemory) return (CheckState.Warning, text, L.T("Give more memory to the container: a 4K conversion could be stopped halfway."));
        return free < LittleMemory ? (CheckState.Warning, text, L.T("Close other programs before a conversion, above all in 4K: with the memory full everything slows down, and a conversion could stop.")) : (CheckState.Ok, text, null);
    }

    internal static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString(bytes < 10L << 30 ? "0.0" : "0", CultureInfo.CurrentCulture) + " GB";

    private async Task DisksAsync(bool container, CancellationToken ct)
    {
        // Where the work goes and where the results go; next to the source when no folder is chosen, which is not known here.
        var folders = new List<string> { _dir };
        if (_outputFolder is { Length: > 0 } output && Directory.Exists(output)) folders.Add(output);
        foreach (var d in ServerOverview.Disks(folders))
        {
            var name = d.Folders.Contains(_dir) ? L.T("Disk KnA works on") : L.T("Disk of the results");
            Health(name + " · " + L.T("room"), d.Low ? CheckState.Warning : CheckState.Ok, L.T("{0} free of {1}", Gb(d.Free), Gb(d.Total)),
                d.Low ? LittleRoom() : null);
        }
        var name2 = L.T("Disk KnA works on") + " · " + L.T("speed");
        if (WorkFolders.FreeSpace(_dir) is >= 0 and < 2L << 30) Health(name2, CheckState.Skipped, L.T("not measured: there is too little room"));
        else
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var speed = await ComponentHealth.WriteSpeedAsync(_dir, ct);
                var text = L.T("writes {0} MB per second", (speed / 1e6).ToString("0", CultureInfo.InvariantCulture));
                Health(name2, speed < SlowDisk ? CheckState.Warning : CheckState.Ok, text,
                    speed < SlowDisk ? L.T("It can hold a fast graphics card back. If another disk is faster (an SSD inside the computer), choose it for the temporary files in Settings.") : null, sw.Elapsed.TotalSeconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Health(name2, CheckState.Skipped, L.T("could not be read here") + $" ({ex.Message})"); }

        var drives = container ? [] : await ComponentHealth.DrivesAsync(ct);
        if (drives.Count == 0)
            Health(L.T("Health of the disks"), CheckState.Skipped, DrivesUnread(container));
        foreach (var d in drives)
        {
            var (state, detail, advice) = DriveVerdict(d);
            Health((d.Ssd switch { true => "SSD", false => "HDD", _ => L.T("Disk") }) + (d.Name.Length > 0 ? " " + d.Name : ""), state, detail, advice);
        }
    }

    internal static (CheckState State, string Detail, string? Advice) DriveVerdict(DriveState d) => d.Health switch
    {
        DriveHealth.Healthy => (CheckState.Ok, L.T("the system finds nothing wrong with it"), null),
        DriveHealth.Unknown => (CheckState.Skipped, L.T("it does not tell its state"), null),
        _ => (CheckState.Warning, d.Health == DriveHealth.Failing ? L.T("the system says it is failing") : L.T("the system says something is wrong with it"),
            L.T("Copy what matters to another disk now, then have it checked or replaced.")),
    };

    // ---------------------------------------------------------------- under work

    /// <summary>The speed tests of an encoder, while its card (or the processor) is watched.</summary>
    private async Task WatchedAsync(EncoderBackend b, Func<Task> work, CancellationToken ct)
    {
        var part = ComponentName(b) ?? b.Display();
        if (b == EncoderBackend.Software)
        {
            var before = ComponentHealth.ProcessorThrottles();
            await work();
            var (state, detail, advice) = ProcessorHeat(before, ComponentHealth.ProcessorThrottles());
            Health(part + " · " + L.T("heat"), state, detail, advice);
            return;
        }
        if (b != EncoderBackend.Nvenc || _nvidiaSmi is null)
        {
            await work();
            Health(part + " · " + L.T("heat"), CheckState.Skipped, L.T("could not be read here"));
            return;
        }
        var seen = new List<IReadOnlyList<NvidiaState>>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(1500, stop.Token);
                    if (await ComponentNames.NvidiaSmiAsync(stop.Token) is { } text) seen.Add(ComponentHealth.ParseNvidia(text));
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        try { await work(); }
        finally { await stop.CancelAsync(); await watch; }
        foreach (var card in seen.SelectMany(s => s.Select((c, i) => (Index: i, Card: c))).GroupBy(x => x.Index))
        {
            var states = card.Select(x => x.Card).ToList();
            var (state, detail, advice) = NvidiaHealth(states);
            Health(states[0].Name + " · " + L.T("under work"), state, detail, advice);
        }
        if (seen.Count == 0) Health(part + " · " + L.T("heat"), CheckState.Skipped, L.T("could not be read here"));
    }

    internal static (CheckState State, string Detail, string? Advice) ProcessorHeat(long? before, long? after) =>
        before is not { } b || after is not { } a ? (CheckState.Skipped, L.T("the system does not tell it without an administrator's rights"), null)
        : a > b ? (CheckState.Warning, L.T("it slowed itself down because of the heat during the test"), L.T("Clean fans and vents of dust and give the computer room for air: long conversions take longer."))
        : (CheckState.Ok, L.T("it never slowed down because of the heat"), null);

    /// <summary>One card, looked at a few times while it encoded.</summary>
    internal static (CheckState State, string Detail, string? Advice) NvidiaHealth(IReadOnlyList<NvidiaState> seen)
    {
        var text = new List<string>();
        if (seen.Max(s => s.Temperature) is { } t) text.Add(L.T("at most {0} °C while encoding", t));
        // The link is narrowed when the card rests: the widest seen is the one it works with.
        int? width = seen.Max(s => s.Width), max = seen.Max(s => s.MaxWidth);
        if (width is { } w) text.Add($"PCIe x{w}");
        var wrong = new List<(string What, string Advice)>();
        if (seen.Any(s => s.TooHot)) wrong.Add((L.T("the driver slowed it down because of the heat"), L.T("Clean fans and vents of dust and give the computer room for air: long conversions take longer.")));
        if (seen.Any(s => s.PowerBrake)) wrong.Add((L.T("the power supply asked it to slow down"), L.T("Check the card's power cables, and that the power supply is strong enough for it.")));
        // Half or a quarter of the lanes is how many computers are made; one or two of sixteen is a card badly seated or in the wrong slot.
        if (width * 8 <= max) wrong.Add((L.T("it is connected with {0} lanes out of {1}", width!, max!), L.T("With the computer off, seat the card again, in the slot closest to the processor.")));
        if (wrong.Count == 0 && text.Count > 0) text.Add(L.T("never slowed down by heat or power"));
        return text.Count + wrong.Count == 0 ? (CheckState.Skipped, L.T("could not be read here"), null)
            : (wrong.Count > 0 ? CheckState.Warning : CheckState.Ok, string.Join("; ", wrong.Select(x => x.What).Concat(text)), wrong.Count > 0 ? string.Join(" ", wrong.Select(x => x.Advice)) : null);
    }

    /// <summary>AMD's driver against the one VCEEncC was made for, both as VCEEncC printed them in the tests.</summary>
    private void AmfDriver()
    {
        if (_amf is not var (runtime, sdk)) return;
        var (state, detail, advice) = AmfHealth(runtime, sdk);
        Health((ComponentName(EncoderBackend.Amf) ?? "AMD") + " · " + L.T("driver"), state, detail, advice);
    }

    internal static (CheckState State, string Detail, string? Advice) AmfHealth(Version runtime, Version sdk) => runtime < sdk
        ? (CheckState.Warning, L.T("it is older than the encoder KnA uses (AMF {0}, the encoder is made for {1})", runtime, sdk),
            L.T("It works, but newer features can be missing. Update the driver from AMD's site, then test again to see whether something changes."))
        : (CheckState.Ok, L.T("recent enough for the encoder KnA uses (AMF {0})", runtime), null);

    // ---------------------------------------------------------------- names

    private readonly Dictionary<EncoderBackend, string?> _names = [];

    private string? ComponentName(EncoderBackend b)
    {
        if (!_names.TryGetValue(b, out var name))
            _names[b] = name = ComponentNames.Of(b, _queue.Settings.VaapiDevice ?? _queue.Settings.Capabilities?.VaapiDevice, _nvidiaSmi);
        return name;
    }
}
