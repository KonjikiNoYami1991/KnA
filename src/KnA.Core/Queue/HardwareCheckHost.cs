using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KnA.Core.Localization;
using KnA.Core.Processing;
using KnA.Core.Settings;

namespace KnA.Core.Queue;

/// <summary>One line of "--check-hardware --json": how the check talks to the window or web page that started it.</summary>
public sealed record CheckEvent(string Event, string? Text = null, CheckResult? Result = null, CheckVerdict? Verdict = null)
{
    /// <summary>Event "stage": which part of the test starts, out of how many (0 = not known yet).</summary>
    public int Stage { get; init; }
    public int Stages { get; init; }
}

/// <summary>A quality profile as the answer shows it.</summary>
public sealed record CheckProfile(string Name, string Text);

/// <summary>What a window or web page shows of the check.</summary>
public sealed record CheckStatus(bool Running, bool Full, string? Step, IReadOnlyList<CheckResult> Results, CheckVerdict? Verdict, string? Message, bool HasReport)
{
    public static readonly CheckStatus Idle = new(false, false, null, [], null, null, false);

    [JsonIgnore] public DateTimeOffset? Started { get; init; }
    [JsonIgnore] public DateTimeOffset? Finished { get; init; }
    public int Stage { get; init; }
    public int Stages { get; init; }
    public string? StageName { get; init; }

    /// <summary>Seconds since the start (a duration, not a time: a browser's clock may differ from the server's).</summary>
    public double Elapsed => Started is { } s ? Math.Max(0, ((Finished ?? DateTimeOffset.UtcNow) - s).TotalSeconds) : 0;
    public IReadOnlyList<CheckTile> Tiles => CheckTile.From(Results);
    public IReadOnlyList<CheckGroup> Groups => CheckGroup.From(Results);
    public IReadOnlyList<CheckCause> Causes => CheckCause.From(Results);
    public CheckComparison? Comparison => CheckComparison.From(Results);
    /// <summary>The quality profiles as this test fits them, once it has ended and timed them.</summary>
    public IReadOnlyList<CheckProfile> Profiles => Verdict is not null && MachineProfiles.From(Results) is { Count: > 0 } speeds
        ? MachineProfiles.Build(Encoding.RigayaEncoders.HostCapabilities, speeds, MachineProfiles.QualityFrom(Results)).Select(p => new CheckProfile(p.Name, p.Description ?? "")).ToList() : [];
}

/// <summary>
/// The hardware check behind a button (desktop and web). It runs as a second KnA process: a driver that crashes takes down
/// the check and not the app, whose settings and queue are never touched. Nothing is sent anywhere: the report is a file
/// the person may share.
/// </summary>
public sealed class HardwareCheckHost(SettingsStore store, Func<bool> busy) : IDisposable
{
    private readonly object _lock = new();
    private Process? _process;
    private bool _stopped;

    public CheckStatus Status { get; private set; } = CheckStatus.Idle;
    public string? ReportPath { get; private set; }
    /// <summary>The status changed (raised on a background thread).</summary>
    public event Action? Changed;
    /// <summary>The test is over, also when it was stopped: what it found until then (background thread, before <see cref="Changed"/>).</summary>
    public event Action<IReadOnlyList<CheckResult>>? Ended;

    public static string Folder(SettingsStore store) => Path.Combine(store.DataDirectory, "hardware-check");

    /// <summary>The program to start: this one (or "dotnet kna-server.dll", as in the Docker image).</summary>
    internal (string Exe, IReadOnlyList<string> Args) Command { get; init; } = Self();

    private static (string, IReadOnlyList<string>) Self()
    {
        var exe = Environment.ProcessPath ?? "";
        bool dotnet = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return (exe, dotnet && System.Reflection.Assembly.GetEntryAssembly()?.Location is { Length: > 0 } dll ? [dll] : []);
    }

    /// <summary><paramref name="full"/>: also every single filter and command, for the report to the developers.</summary>
    public void Start(bool full)
    {
        lock (_lock)
        {
            if (Status.Running) throw new InvalidOperationException(L.T("The test is already running."));
            if (busy()) throw new InvalidOperationException(L.T("The queue is running: start the test when it has finished, or the times would be wrong."));
            var folder = Folder(store);
            Directory.CreateDirectory(folder);
            // The newest few are enough.
            foreach (var old in new DirectoryInfo(folder).GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).Skip(9))
                try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var psi = ProcessRunner.CreateStartInfo(Command.Exe, [.. Command.Args, "--check-hardware", "--json", "--report", folder, .. full ? Array.Empty<string>() : ["--quick"]]);
            psi.Environment["KNA_LANG"] = L.Language;
            psi.Environment["KNA_DATA_DIR"] = store.DataDirectory;
            var p = new Process { StartInfo = psi };
            try { p.Start(); }
            catch (System.ComponentModel.Win32Exception ex) { p.Dispose(); throw new InvalidOperationException(ex.Message, ex); }
            _process = p;
            _stopped = false;
            ReportPath = null;
            Status = CheckStatus.Idle with { Running = true, Full = full, Step = L.T("Starting…"), Started = DateTimeOffset.UtcNow };
            _ = Task.Run(() => FollowAsync(p));
        }
        Changed?.Invoke();
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_process is not { } p) return;
            _stopped = true;
            ProcessControl.KillTree(p);
        }
    }

    private async Task FollowAsync(Process p)
    {
        var errors = new StringBuilder();
        var stderr = Task.Run(async () => { while (await p.StandardError.ReadLineAsync() is { } l) if (errors.Length < 4000) errors.AppendLine(l); });
        while (await p.StandardOutput.ReadLineAsync() is { } line)
        {
            CheckEvent? e = null;
            try { if (line.StartsWith('{')) e = JsonSerializer.Deserialize<CheckEvent>(line, CommandLine.EventJson); }
            catch (JsonException) { }
            if (e is null) continue;
            lock (_lock)
            {
                if (e.Event == "report") ReportPath = e.Text;
                Status = e.Event switch
                {
                    "step" => Status with { Step = e.Text },
                    "stage" => Status with { Stage = e.Stage, Stages = e.Stages, StageName = e.Text },
                    "result" when e.Result is { } r => Status with { Results = [.. Status.Results, r], HasReport = ReportPath is not null },
                    "done" => Status with { Verdict = e.Verdict },
                    _ => Status,
                };
            }
            Changed?.Invoke();
        }
        await p.WaitForExitAsync();
        await stderr;
        lock (_lock)
        {
            // Ended without an answer: stopped by the person, or an encoder / a driver took the process down.
            var message = Status.Verdict is not null ? null : _stopped ? L.T("Test stopped.")
                : L.T("The test ended by itself (code {0}) during: {1}. The report holds what was done until then.", p.ExitCode, Status.Step) + (errors.Length > 0 ? "\n" + errors.ToString().Trim().Split('\n')[0] : "");
            Status = Status with { Running = false, Step = null, Finished = DateTimeOffset.UtcNow, Message = message };
            _process = null;
        }
        p.Dispose();
        Ended?.Invoke(Status.Results);
        // A killed check cannot remove its clips.
        try { foreach (var d in Directory.GetDirectories(store.TempDirectory, HardwareCheck.WorkPrefix + "*")) Directory.Delete(d, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }

    public void Dispose() => Stop();
}
