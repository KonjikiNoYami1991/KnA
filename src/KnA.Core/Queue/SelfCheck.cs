using System.Text.Json;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Settings;
using KnA.Core.Tools;

namespace KnA.Core.Queue;

public enum SelfArea { Programs, Folders, Room, Drives, Card }

/// <summary>Something KnA noticed by itself: what, why, what to do. State Ok: only good to know.</summary>
public sealed record SelfNotice(string Key, SelfArea Area, CheckState State, string Title, string? Detail, string? Advice);

/// <param name="Checked">When KnA last looked; null: not yet since it was started.</param>
/// <param name="Hidden">Notices the person asked not to see again and whose cause is still there.</param>
/// <param name="Unread">What the system does not tell: said, not judged.</param>
public sealed record SelfStatus(DateTimeOffset? Checked, bool Running, IReadOnlyList<SelfNotice> Notices, int Hidden, IReadOnlyList<string> Unread);

/// <summary>
/// KnA looks after itself: a little after the start and once a day it checks that its programs are there and start, that it can
/// write in its folders, the room and the health of the disks, and the graphics card and its driver. Light (no encode, unless the
/// card or its driver changed, which repeats the detection as at every start), never while the queue runs, no administrator's
/// rights, nothing sent. While something is wrong it looks again every hour, so a notice goes away with its cause.
/// </summary>
public sealed class SelfCheck(QueueService queue, Func<bool>? busy = null, Func<IEnumerable<string>>? folders = null) : IDisposable
{
    /// <summary>A finding is put in words when it is asked for: on the server each browser has its language.</summary>
    private sealed record Finding(string Key, SelfArea Area, CheckState State, Func<(string Title, string? Detail, string? Advice)> Say)
    {
        public SelfNotice Notice() => Say() is var (title, detail, advice) ? new SelfNotice(Key, Area, State, title, detail, advice) : null!;
    }

    private sealed record CardChange(string Card, string? Before, string? Now, DateTimeOffset At);

    /// <summary>What it remembers between two starts (self-check.json in the data folder).</summary>
    private sealed class Memory
    {
        /// <summary>Programs seen here: one that disappears is noticed also when not every package has it.</summary>
        public HashSet<string> Programs { get; set; } = [];
        public Dictionary<string, string>? Cards { get; set; }
        /// <summary>Makers whose card did encode here.</summary>
        public HashSet<GpuMaker> Encoded { get; set; } = [];
        public List<CardChange> Changes { get; set; } = [];
        public HashSet<string> Hidden { get; set; } = [];
    }

    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(15), Hour = TimeSpan.FromHours(1), Day = TimeSpan.FromDays(1);
    /// <summary>A changed driver is told for this long.</summary>
    private static readonly TimeSpan News = TimeSpan.FromDays(3);

    private readonly object _lock = new();
    private readonly SemaphoreSlim _one = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<SelfArea, IReadOnlyList<Finding>> _found = [];
    private IReadOnlyList<Func<string>> _unread = [];
    private Memory? _memory;
    private DateTimeOffset? _checked, _complete;
    private bool _running;

    /// <summary>The status changed (raised on a background thread).</summary>
    public event Action? Changed;
    /// <summary>Notices that were not there before, for a log.</summary>
    public event Action<IReadOnlyList<SelfNotice>>? Noticed;

    // What the tests replace.
    internal Func<FfmpegTools, IReadOnlyList<KnaProgram>> Programs { get; init; } = t =>
        [new("FFmpeg", t.Ffmpeg, "-version", true), new("FFprobe", t.Ffprobe, "-version", true), .. ProgramCheck.List(t, queue.Store.DataDirectory)];
    internal Func<IEnumerable<string>> Gpus { get; init; } = MachineFingerprint.Gpus;
    internal Func<CancellationToken, Task<IReadOnlyList<DriveState>>> Drives { get; init; } = ComponentHealth.DrivesAsync;
    internal Func<IEnumerable<string>, IReadOnlyList<DiskRoom>> Rooms { get; init; } = ServerOverview.Disks;
    internal Func<bool> Container { get; init; } = ComponentManager.IsContainer;
    internal Func<Task> Detect { get; init; } = () => queue.HardwareTestNeeded() is null ? Task.CompletedTask : queue.DetectHardwareAsync();

    private bool Busy => queue.IsRunning || busy?.Invoke() == true;
    private string MemoryPath => Path.Combine(queue.Store.DataDirectory, "self-check.json");

    public SelfStatus Status
    {
        get
        {
            lock (_lock)
            {
                var hidden = Remembered().Hidden;
                var all = _found.OrderBy(f => f.Key).SelectMany(f => f.Value).ToList();
                return new SelfStatus(_checked, _running, [.. all.Where(f => !hidden.Contains(f.Key)).OrderByDescending(f => Weight(f.State)).Select(f => f.Notice())],
                    all.Count(f => hidden.Contains(f.Key)), [.. _unread.Select(u => u())]);
            }
        }
    }

    private static int Weight(CheckState s) => s switch { CheckState.Failed => 2, CheckState.Warning => 1, _ => 0 };

    /// <summary>From now on by itself, in the background. <paramref name="after"/>: the detection of the start, which it waits for.</summary>
    public void Start(Task? after = null) => _ = Task.Run(async () =>
    {
        try
        {
            if (after is not null) await after.WaitAsync(_stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // The program first: the window, the page and the saved queue have the disk for themselves.
            await Task.Delay(Settle, _stop.Token);
            while (true)
            {
                if (_complete is not { } last || DateTimeOffset.UtcNow - last >= Day || Status.Notices.Any(n => n.State != CheckState.Ok))
                    try { await RunAsync(_stop.Token); }
                    // A check that breaks must not take KnA with it, nor stop the next ones.
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { queue.Store.WriteCrashLog(ex, "self-check"); }
                await Task.Delay(Hour, _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    });

    /// <summary>Looks now. While the queue runs no program is started and what needs it keeps its last answer.</summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            lock (_lock) _running = true;
            Changed?.Invoke();
            var before = Status.Notices.Select(n => n.Key).ToHashSet();
            bool complete = true;
            async Task Look(SelfArea area, Func<Task<IReadOnlyList<Finding>?>> look)
            {
                if (await look() is not { } found) { complete = false; return; }
                lock (_lock)
                {
                    _found[area] = found;
                    // Hidden until its cause goes away: if it comes back it is told again.
                    Remembered().Hidden.RemoveWhere(k => k.StartsWith(area + ":", StringComparison.Ordinal) && found.All(f => f.Key != k));
                }
            }
            await Look(SelfArea.Folders, () => Task.FromResult<IReadOnlyList<Finding>?>(LookAtFolders()));
            await Look(SelfArea.Room, () => Task.FromResult<IReadOnlyList<Finding>?>(LookAtRoom()));
            await Look(SelfArea.Card, () => LookAtCardAsync());
            await Look(SelfArea.Programs, () => LookAtProgramsAsync(ct));
            await Look(SelfArea.Drives, () => LookAtDrivesAsync(ct));
            lock (_lock)
            {
                _checked = DateTimeOffset.UtcNow;
                if (complete) _complete = _checked;
                Save();
            }
            if (Status.Notices.Where(n => !before.Contains(n.Key)).ToList() is { Count: > 0 } news) Noticed?.Invoke(news);
        }
        finally
        {
            lock (_lock) _running = false;
            _one.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>"Do not tell me again": until the cause goes away and comes back.</summary>
    public void Hide(string key)
    {
        lock (_lock)
        {
            if (!_found.Values.Any(l => l.Any(f => f.Key == key))) return;
            Remembered().Hidden.Add(key);
            Save();
        }
        Changed?.Invoke();
    }

    public void ShowHidden()
    {
        lock (_lock) { Remembered().Hidden.Clear(); Save(); }
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- programs

    private async Task<IReadOnlyList<Finding>?> LookAtProgramsAsync(CancellationToken ct)
    {
        // Where they are now: one may have been installed, or taken away, since the start.
        bool idle = !Busy;
        var tools = idle ? queue.RefreshTools() : queue.Tools;
        if (tools is null)
            return [new Finding(SelfArea.Programs + ":ffmpeg", SelfArea.Programs, CheckState.Failed, () => (L.T("FFmpeg not found."), L.T("Without it KnA cannot convert anything."), MissingAdvice()))];
        var makers = MachineFingerprint.Makers(Gpus());
        var programs = Programs(tools).Where(p => p.For is not { } m || makers.Contains(m)).ToList();
        HashSet<string> seen;
        lock (_lock)
        {
            seen = Remembered().Programs;
            foreach (var p in programs.Where(p => File.Exists(p.Path))) seen.Add(p.Name);
        }
        var missing = programs.Where(p => !File.Exists(p.Path) && (p.Expected || seen.Contains(p.Name))).Select(p => p.Name).ToList();
        var found = new List<Finding>();
        if (missing.Count > 0)
        {
            var names = string.Join(", ", missing);
            found.Add(new Finding($"{SelfArea.Programs}:missing:{names}", SelfArea.Programs, missing.Any(n => n.StartsWith("FF", StringComparison.Ordinal)) ? CheckState.Failed : CheckState.Warning,
                () => (L.T("Programs KnA uses are missing: {0}", names), L.T("What needs them does not work, or comes out worse."), MissingAdvice())));
        }
        if (!idle)
        {
            // What was found not to start is still told: it cannot be tried now.
            lock (_lock) _found[SelfArea.Programs] = [.. found, .. (_found.GetValueOrDefault(SelfArea.Programs) ?? []).Where(f => f.Key.StartsWith(SelfArea.Programs + ":start:", StringComparison.Ordinal))];
            return null;
        }
        var broken = new List<(string Name, string Why)>();
        foreach (var p in programs.Where(p => File.Exists(p.Path)))
        {
            if (Busy) return null;
            var (ok, text) = await ProgramCheck.StartsAsync(p, ct);
            // Once more: the first start can be held by an antivirus that is reading it.
            if (!ok && !Busy) (ok, text) = await ProgramCheck.StartsAsync(p, ct);
            if (!ok) broken.Add((p.Name, text));
        }
        if (Busy && broken.Count > 0) return null;   // a queue that began meanwhile may be why
        if (broken.Count > 0)
        {
            var names = string.Join(", ", broken.Select(b => b.Name));
            var why = string.Join("; ", broken.Select(b => $"{b.Name}: {b.Why}"));
            found.Add(new Finding($"{SelfArea.Programs}:start:{names}", SelfArea.Programs, CheckState.Failed, () => (L.T("Programs KnA uses do not start: {0}", names), why, MissingAdvice())));
        }
        return found;
    }

    /// <summary>The same words as the compatibility test.</summary>
    private static string? MissingAdvice() => CheckCause.Known(L.T("not in this package"))?.Advice;

    // ---------------------------------------------------------------- folders and disks

    private List<Finding> LookAtFolders()
    {
        var found = new List<Finding>();
        foreach (var (folder, data) in new[] { (queue.Store.DataDirectory, true), (queue.Store.TempDirectory, false) })
            if (WriteError(folder) is { } why)
                found.Add(new Finding($"{SelfArea.Folders}:{folder}", SelfArea.Folders, CheckState.Failed, () => (L.T("KnA cannot write in its folder {0}", folder),
                    (data ? L.T("Settings, queue and logs are not saved.") : L.T("Conversions that need temporary files stop.")) + " " + why,
                    CheckCause.Known(why)?.Advice ?? (data ? L.T("Check that its disk is connected and that KnA may write there.")
                        : L.T("Check that its disk is connected and that KnA may write there, or choose another folder for the temporary files in Settings.")))));
        return found;
    }

    /// <summary>Null: a file could be written there (and was removed).</summary>
    internal static string? WriteError(string folder)
    {
        var probe = Path.Combine(folder, ".write-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(probe, new byte[4096]);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        finally { try { File.Delete(probe); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private List<Finding> LookAtRoom()
    {
        var all = new List<string> { queue.Store.DataDirectory, queue.Store.TempDirectory };
        if (queue.Settings.OutputDirectory is { Length: > 0 } output) all.Add(output);
        if (folders is not null) all.AddRange(folders());
        return [.. Rooms(all.Where(Directory.Exists)).Where(d => d.Low).Select(d =>
        {
            var name = OperatingSystem.IsWindows() && Path.GetPathRoot(d.Folders[0]) is { Length: > 0 } root ? root : d.Folders[0];
            return new Finding($"{SelfArea.Room}:{name}", SelfArea.Room, CheckState.Warning, () => (L.T("Almost full: {0} ({1} free)", name, HardwareCheck.Gb(d.Free)), null, HardwareCheck.LittleRoom()));
        })];
    }

    private async Task<IReadOnlyList<Finding>?> LookAtDrivesAsync(CancellationToken ct)
    {
        if (Busy) return null;
        bool container = Container();
        var drives = container ? [] : await Drives(ct);
        var silent = drives.Where(d => d.Health == DriveHealth.Unknown).Select(d => d.Name).ToList();
        lock (_lock)
            _unread = drives.Count == 0 ? [() => L.T("Health of the disks") + ": " + HardwareCheck.DrivesUnread(container)]
                : [.. silent.Select(n => (Func<string>)(() => $"{(n.Length > 0 ? n : L.T("Disk"))}: {L.T("it does not tell its state")}"))];
        // Two disks of one model are two notices.
        return [.. drives.Where(d => d.Health is DriveHealth.Warning or DriveHealth.Failing).GroupBy(d => (d.Name, d.Health)).SelectMany(g => g.Select((d, i) =>
            new Finding($"{SelfArea.Drives}:{d.Name}:{d.Health}:{i}", SelfArea.Drives, d.Health == DriveHealth.Failing ? CheckState.Failed : CheckState.Warning, () =>
            {
                var (_, detail, advice) = HardwareCheck.DriveVerdict(d);
                return ((d.Ssd switch { true => "SSD", false => "HDD", _ => L.T("Disk") }) + " " + d.Name + ": " + detail, null, advice);
            })))];
    }

    // ---------------------------------------------------------------- graphics card

    private async Task<IReadOnlyList<Finding>?> LookAtCardAsync()
    {
        if (Busy) return null;
        // The same detection as at the start, only when the card, its driver or the encoders are not those of the last one.
        await Detect();
        if (queue.Settings.Capabilities is not { } caps) return null;
        var gpus = Gpus().ToList();
        var makers = MachineFingerprint.Makers(gpus);
        var silent = makers.Select(m => (Maker: m, Broken: HardwareCheck.BrokenBackends([m], caps, OperatingSystem.IsLinux()))).Where(x => x.Broken.Count > 0)
            .ToDictionary(x => x.Maker, x => x.Broken[0]);
        bool any = caps.Encoders.Any(e => e.Usable && e.Backend != EncoderBackend.Software);
        HashSet<GpuMaker> encoded;
        List<CardChange> changes;
        lock (_lock)
        {
            var m = Remembered();
            encoded = [.. m.Encoded];
            m.Encoded.UnionWith(makers.Except(silent.Keys));
            var now = MachineFingerprint.Cards(gpus).ToDictionary();
            if (m.Cards is { } old)
                foreach (var name in old.Keys.Union(now.Keys))
                    if (old.GetValueOrDefault(name) is var was && now.GetValueOrDefault(name) is var driver && was != driver)
                    {
                        m.Changes.RemoveAll(c => c.Card == name);
                        m.Changes.Add(new CardChange(name, was, driver, DateTimeOffset.UtcNow));
                    }
            m.Cards = now;
            m.Changes.RemoveAll(c => DateTimeOffset.UtcNow - c.At > News);
            changes = [.. m.Changes];
        }

        var found = new List<Finding>();
        if (!any && silent.Count > 0 && Container())
            found.Add(new Finding($"{SelfArea.Card}:container", SelfArea.Card, CheckState.Warning, () => (L.T("The graphics card is not used"), HardwareCheck.ContainerCard().Detail, HardwareCheck.ContainerCard().Advice)));
        else
            foreach (var (maker, (backend, error)) in silent)
            {
                // Next to a card that works, one that never encoded here is no problem (an old or integrated one).
                bool worked = encoded.Contains(maker);
                if (any && !worked) continue;
                var name = ComponentNames.Of(backend, queue.Settings.VaapiDevice ?? caps.VaapiDevice, null) ?? MachineFingerprint.MakerName(maker);
                var change = changes.FirstOrDefault(c => c.Now is not null && c.Before is not null && MakerOfCard(c.Card) == maker);
                if (change is not null) changes.Remove(change);
                found.Add(new Finding($"{SelfArea.Card}:{maker}:{(worked ? "stopped" : "silent")}", SelfArea.Card, CheckState.Warning, () => (
                    worked ? L.T("{0} no longer encodes video", name) : L.T("{0} does not encode video", name),
                    string.Join(" ", new[]
                    {
                        change is null ? null : L.T("Its driver changed: {0}.", Drivers(change)),
                        any ? L.T("Its video encoder does not answer: KnA uses another one.") : L.T("Its video encoder does not answer: the processor does the work, which takes longer."),
                        error is { Length: > 0 } ? $"({error})" : null,
                    }.OfType<string>()),
                    (error is null ? null : CheckCause.Known(error)?.Advice) ?? (worked ? L.T("Restart the computer. If that is not enough, install the driver again from the maker's site.")
                        : L.T("Update its driver from the maker's site. A very old card may have no encoder KnA can use: then hide this notice.")))));
            }
        foreach (var c in changes)
        {
            bool works = MakerOfCard(c.Card) is { } m && makers.Contains(m) && !silent.ContainsKey(m);
            var tested = works ? L.T("KnA tested it again: it works.") : null;
            found.Add(c.Now is null
                ? new Finding($"{SelfArea.Card}:gone:{c.Card}", SelfArea.Card, CheckState.Warning, () => (L.T("{0} is no longer there", c.Card), L.T("The system does not list this graphics card any more."),
                    L.T("If you did not take it out, restart the computer and install its driver again.")))
                : new Finding($"{SelfArea.Card}:changed:{c.Card}:{c.Now}", SelfArea.Card, CheckState.Ok, () => c.Before is null ? (L.T("New graphics card: {0}", c.Card), tested, null)
                    : (L.T("The driver of {0} changed", c.Card), (Drivers(c) + ". " + tested).Trim(), null)));
        }
        return found;
    }

    private static string Drivers(CardChange c) => $"{(c.Before is { Length: > 0 } b ? b : "?")} → {(c.Now is { Length: > 0 } n ? n : "?")}";

    private static GpuMaker? MakerOfCard(string name) => name switch
    {
        "Intel" => GpuMaker.Intel,
        _ => MachineFingerprint.MakerOf(name),
    };

    // ---------------------------------------------------------------- memory

    /// <summary>Call with the lock held.</summary>
    private Memory Remembered()
    {
        if (_memory is not null) return _memory;
        try { if (File.Exists(MemoryPath)) _memory = JsonSerializer.Deserialize<Memory>(File.ReadAllText(MemoryPath), SettingsStore.Json); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException) { }
        return _memory ??= new Memory();
    }

    private void Save()
    {
        // The data folder may be the very thing that cannot be written: already told.
        try { File.WriteAllText(MemoryPath, JsonSerializer.Serialize(Remembered(), SettingsStore.Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _stop.Cancel();
}
