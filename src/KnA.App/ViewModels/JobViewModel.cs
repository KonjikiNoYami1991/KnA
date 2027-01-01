using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KnA.Core.Encoding;
using KnA.Core.Localization;
using KnA.Core.Queue;

namespace KnA.App.ViewModels;

public sealed partial class JobViewModel(QueueJob job, MainViewModel owner) : ObservableObject
{
    public QueueJob Job { get; } = job;
    public Guid Id => Job.Id;
    public string FileName => Job.FileName;
    public string Folder => Job.Folder;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _media = KnA.Core.Localization.L.T("Analysing…");
    [ObservableProperty] private string _stats = "";
    [ObservableProperty] private string? _message;
    /// <summary>Why it failed or what it lost, in plain words with the remedy; <see cref="Message"/> is then the original, below.</summary>
    [ObservableProperty] private IReadOnlyList<CauseRow> _causes = [];
    [ObservableProperty] private bool _isExplained;
    /// <summary>The log is offered next to the original message (an account that may not read about the server's machine has neither).</summary>
    [ObservableProperty] private bool _offersLog;
    [ObservableProperty] private IReadOnlyList<Chip> _chips = [];
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isWarning;
    [ObservableProperty] private bool _isReady;
    [ObservableProperty] private bool _showProgress;
    /// <summary>A step whose progress cannot be measured is running (the bar moves without a percentage).</summary>
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private bool _canEdit = true;
    /// <summary>"Pro" mode: the full editor and the command are offered (quick mode keeps them hidden).</summary>
    [ObservableProperty] private bool _isPro = owner.IsPro;
    /// <summary>A music job (an album): its tracks are listed with a bar each; the video tools are hidden.</summary>
    public bool IsMusic => Job.IsMusic;
    public bool IsVideo => !Job.IsMusic;
    /// <summary>The Pro tools of a video (editor, command): not for albums.</summary>
    public bool ProVideo => IsPro && !Job.IsMusic;
    partial void OnIsProChanged(bool value) => OnPropertyChanged(nameof(ProVideo));
    [ObservableProperty] private IReadOnlyList<TrackRow> _tracks = [];
    [ObservableProperty] private string _tracksHeader = "";
    [ObservableProperty] private bool _tracksOpen;
    /// <summary>An album: what its conversion loses, known before it starts.</summary>
    [ObservableProperty] private string? _advice;
    /// <summary>Copying the album is better than encoding it again: one click away.</summary>
    [ObservableProperty] private bool _offersCopy;

    partial void OnIsSelectedChanged(bool value) => owner.OnSelectionChanged();

    public void Refresh()
    {
        var j = Job;
        Status = StatusLabel(j.Status);
        IsRunning = j.Status == JobStatus.Running;
        IsPaused = j.Status == JobStatus.Paused;
        IsDone = j.Status is JobStatus.Done or JobStatus.Warning;
        IsWarning = j.Status == JobStatus.Warning;
        IsError = j.Status is JobStatus.Error or JobStatus.Stopped;
        IsReady = j.Status == JobStatus.Ready;
        CanEdit = !(IsRunning || IsPaused);
        Percent = j.Percent;
        ShowProgress = IsRunning || IsPaused || j.Percent > 0;
        IsIndeterminate = j.StageIndeterminate;
        var why = j.Explanation;
        IsExplained = why is not null;
        OffersLog = why?.Detail is { Length: > 0 };
        Causes = why is null ? [] : why.Causes.Count == 0 ? [new CauseRow(L.T(JobExplanation.UnknownTitle), L.T(JobExplanation.UnknownAdvice))]
            : [.. why.Causes.Select(c => new CauseRow(c.Machine && j.ExplainedByServer ? L.T("On the server: {0}", L.T(c.Title)) : L.T(c.Title), L.T(c.Advice)))];
        Message = why is null ? j.Message : why.Detail;
        Media = j.Media?.Summary ?? j.RemoteSummary ?? j.ProbeError ?? KnA.Core.Localization.L.T("Analysing…");
        Chips = BuildChips(j.Settings, j.Edit);
        if (j.Music is { } m)
        {
            Chips = MusicChips(m);
            var total = m.Tracks.Sum(t => t.DurationSeconds);
            var first = m.Tracks.FirstOrDefault(t => t.Summary is not null)?.Summary;
            var media = string.Join(" · ", new[] { first, total > 0 ? Fmt(TimeSpan.FromSeconds(total)) : null }.OfType<string>());
            Media = j.RemoteSummary is { } rs && j.Status == JobStatus.Ready && first is null ? rs : media.Length > 0 ? media : KnA.Core.Localization.L.T("Analysing…");
            Tracks = m.Tracks.Select(t => new TrackRow(t)).ToList();
            Advice = j.Issues.Count == 0 ? null : string.Join("\n", j.Issues.Select(i => "⚠ " + i.Message));
            OffersCopy = IsReady && Advice is not null && KnA.Core.Music.MusicAdvice.CopyIsBetter(m);
            TracksHeader = $"{KnA.Core.Localization.L.T("Tracks")} ({m.Finished}/{m.Tracks.Count})";
        }

        if (IsRunning || IsPaused)
        {
            var p = j.Progress;
            Stats = j.Music is { } mm && p is null
                ? (j.Stage ?? KnA.Core.Localization.L.T("{0} of {1} tracks", mm.Finished, mm.Tracks.Count)) + $"   {j.Percent:0} %"
                : p is null
                ? (j.Stage ?? "") + (j.StagePercent is { } sp ? $"   {sp:0} %" : "")
                : $"{j.Stage}   {Fmt(p.Position)} / {Fmt(p.Duration)}   {p.Fps:0} fps   {p.Speed:0.00}×   ETA {Fmt(p.Remaining)}   {Size(p.SizeBytes)}{(p.EstimatedFinalSize is { } e ? " → ~" + Size(e) : "")}";
        }
        else if (j.Elapsed is { } took)
        {
            Stats = $"{KnA.Core.Localization.L.T("took")} {Fmt(took)}" + (j.OutputPath is { } o ? "   → " + Path.GetFileName(o) : "");
        }
        else Stats = "";
    }

    /// <summary>Badge text with an icon, so finished jobs stand out at a glance.</summary>
    public static string StatusLabel(JobStatus s) => (s switch
    {
        JobStatus.Done => "✓ " + KnA.Core.Localization.L.T("Done"),
        JobStatus.Warning => "✓ " + KnA.Core.Localization.L.T("Done, with warnings"),
        JobStatus.Running => "▶ " + KnA.Core.Localization.L.T("Running"),
        JobStatus.Paused => "❚❚ " + KnA.Core.Localization.L.T("Paused"),
        JobStatus.Error => "✕ " + KnA.Core.Localization.L.T("Error"),
        JobStatus.Stopped => "■ " + KnA.Core.Localization.L.T("Stopped"),
        _ => KnA.Core.Localization.L.T("Ready"),
    }).ToUpperInvariant();

    private static IReadOnlyList<Chip> BuildChips(JobSettings s, JobEdit e)
    {
        var p = s.ProfileDefinition;
        var chips = new List<Chip> { new(s.PresetName ?? p.Name) };
        if (p.AllowsCodecChoice) chips.Add(new(s.EffectiveCodec.Short()));
        if (p.EncodesVideo && s.EffectiveBackend != EncoderBackend.Software) chips.Add(new(s.EffectiveBackend.Display(), "hw"));
        if (s.EffectiveTenBit) chips.Add(new("10-bit", "bit"));
        if (p.UsesResolution) chips.Add(new(Resolutions.Display(s.Resolution)));
        if (p.UsesQuality) chips.Add(new(s.Quality.Display()));
        if (p.UsesSubtitleMode) chips.Add(new(s.Subtitles.Display()));
        if (p.EncodesVideo && s.Chunks.Enabled) chips.Add(new(KnA.Core.Localization.L.T("Chunked ×{0}", s.Chunks.Workers), "bit"));
        if (s.Frameserver.Kind != KnA.Core.Media.FrameserverKind.None) chips.Add(new(s.Frameserver.Kind.ToString(), "hw"));
        if (e.Tracks is not null || e.ExternalFiles.Count > 0 || e.Chapters is not null) chips.Add(new("✎ " + KnA.Core.Localization.L.T("edited")));
        if (e.IsMultiSegment) chips.Add(new("✂ " + KnA.Core.Localization.L.T("{0} segments", e.Segments!.Count)));
        else if (e.IsTrimmed) chips.Add(new($"✂ {(e.TrimStart ?? 0):0.#}s–{(e.TrimEnd is { } te ? te.ToString("0.#") + "s" : KnA.Core.Localization.L.T("end"))}"));
        if (!string.IsNullOrEmpty(e.PartLabel)) chips.Add(new(e.PartLabel));
        return chips;
    }

    private static IReadOnlyList<Chip> MusicChips(KnA.Core.Music.MusicJob m)
    {
        var chips = new List<Chip> { new("♪ " + m.Settings.Label, "hw"), new(KnA.Core.Localization.L.T("{0} tracks", m.Tracks.Count)) };
        if (!string.IsNullOrWhiteSpace(m.Settings.NameTemplate)) chips.Add(new(m.Settings.NameTemplate!));
        foreach (var cue in m.CueSheets) chips.Add(new("CUE: " + cue));
        return chips;
    }

    private static string Fmt(TimeSpan? t) => t is { } v ? v.ToString(v.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss") : "–";

    private static string Size(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }

    [RelayCommand] private Task Edit() => owner.OpenEditorAsync(this);
    /// <summary>Quick trim: only the cut (keep a part, drop openings/endings), without the advanced editor.</summary>
    [RelayCommand] private Task Trim() => owner.OpenEditorAsync(this, "trim-only");   // JobEditorTabs.TrimOnly
    [RelayCommand] private void Remove() => owner.Engine.Remove([Id]);
    [RelayCommand] private void Retry() => owner.Engine.Reset([Id]);
    [RelayCommand] private void MoveUp() => owner.Engine.Move(Id, -1);
    [RelayCommand] private void MoveDown() => owner.Engine.Move(Id, 1);
    [RelayCommand] private Task ShowLog() => owner.ShowLogAsync(this);
    [RelayCommand] private Task ShowCommand() => owner.ShowCommandAsync(this);
    [RelayCommand] private void CopyMusic() => owner.UpdateMusic([Id], Job.Music!.Settings with { Format = KnA.Core.Music.MusicFormat.Copy });
    [RelayCommand] private Task MusicSettings() => owner.OpenMusicAsync([Job]);
}

/// <summary>A cause of a job's trouble, and what to do.</summary>
public sealed record CauseRow(string Title, string Advice);

/// <summary>One track of a music job in the queue: its name, bar and note.</summary>
public sealed class TrackRow(KnA.Core.Music.MusicTrack t)
{
    public string Name { get; } = (t.Status switch
    {
        KnA.Core.Music.MusicTrackStatus.Running => "▶ ", KnA.Core.Music.MusicTrackStatus.Done => "✓ ", KnA.Core.Music.MusicTrackStatus.Warning => "⚠ ",
        KnA.Core.Music.MusicTrackStatus.Skipped => "↷ ", KnA.Core.Music.MusicTrackStatus.Error => "✕ ", _ => "",
    }) + t.Relative;
    public string Tip { get; } = t.Output ?? t.Source;
    public double Percent { get; } = t.IsFinished ? 100 : t.Percent;
    public string Duration { get; } = t.DurationSeconds > 0 ? TimeSpan.FromSeconds(t.DurationSeconds).ToString(t.DurationSeconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
    public string? Message { get; } = t.Message;
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public bool IsError { get; } = t.Status == KnA.Core.Music.MusicTrackStatus.Error;
}
