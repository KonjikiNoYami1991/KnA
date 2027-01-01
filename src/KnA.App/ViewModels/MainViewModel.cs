using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Localization;
using KnA.Core.Settings;
using KnA.Core.Tools;
using KnA.Core.Remote;

namespace KnA.App.ViewModels;

/// <summary>What the view provides to the view-model (file pickers, dialogs).</summary>
public interface IDialogService
{
    Task<IReadOnlyList<string>> PickFilesAsync();
    Task<string?> PickFolderAsync();
    Task ShowTextAsync(string title, string text);
    Task ShowSettingsAsync(MainViewModel vm, string tab = "general");
    Task ShowEditorAsync(MainViewModel vm, QueueJob job, string tab);
    Task ShowMusicAsync(MainViewModel vm, IReadOnlyList<QueueJob> jobs);
    Task<Preset?> ShowWizardAsync(MainViewModel vm);
    Task<bool> ConfirmAsync(string title, string message);
    void CloseApp();
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly Dictionary<Guid, JobViewModel> _byId = [];

    /// <summary>This computer's engine: settings, presets, hardware and the local queue.</summary>
    public QueueService Queue { get; }
    /// <summary>The automatic rules on the Subsonic libraries (Settings → Subsonic libraries).</summary>
    public KnA.Core.Music.SubsonicRuleService SubsonicRules { get; }
    /// <summary>Radarr, Sonarr and Lidarr followed by this computer.</summary>
    public KnA.Core.Arr.ArrService ArrService { get; }
    public KnA.Core.Arr.IArrHost Arr { get; }
    /// <summary>The KnA server the queue runs on (client mode); null = this computer.</summary>
    public RemoteQueue? Remote { get; private set; }
    /// <summary>The queue shown: the server's in client mode, this computer's otherwise.</summary>
    public IQueueEngine Engine => (IQueueEngine?)Remote ?? Queue;
    public bool IsRemote => Remote is not null;
    /// <summary>The test of this computer (also in client mode: a server is tested from its own page).</summary>
    public HardwareCheckHost HardwareCheck { get; }
    /// <summary>What KnA notices by itself about itself and this computer (also in client mode: the server tells its own).</summary>
    public SelfCheck SelfCheck { get; }
    /// <summary>The hardware detection of the start, when one was needed.</summary>
    public Task Detection { get; } = Task.CompletedTask;
    private readonly LocalEditorEngine _localEditor;
    /// <summary>What the editor, wizard, AI assistant and OCR editor work with: this computer or the server.</summary>
    public IEditorEngine Editor { get; private set; }
    private readonly Action<QueueJob> _onJob;
    private readonly Action<Guid> _onRemoved;
    private readonly Action _onQueue;
    /// <summary>Watch folders run in the desktop app too (same settings as the web edition).</summary>
    public WatchFolderService Watch { get; }
    public IDialogService? Dialogs { get; set; }
    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public ObservableCollection<HardwareRow> Hardware { get; } = [];

    /// <summary>Settings of the side panel form (used for new files and "apply to selected").</summary>
    public JobSettings FormSettings { get; set; }

    /// <summary>
    /// What the side panel's settings are compared with (the gold dots): the preset picked last, or the person's own defaults
    /// when none was picked since. Kept by value: a preset fitted again by the computer's test changes nothing here.
    /// </summary>
    public (JobSettings Settings, string? Preset) FormStart { get; private set; }

    private void StartFromDefaults() => FormStart = (Queue.Settings.Defaults, null);

    /// <summary>Pro: the side column holds the music's settings instead of the video's.</summary>
    [ObservableProperty] private bool _musicColumn;
    /// <summary>The music's settings in the side column (Pro), for new albums and "apply to selected".</summary>
    public KnA.Core.Music.MusicSettings FormMusic { get => _formMusic; [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_formMusic))] set { _formMusic = value; UpdateMusicAdvice(); } }
    private KnA.Core.Music.MusicSettings _formMusic;
    /// <summary>What the albums lose, said before Start: those waiting, or the selected ones with the column's settings (not applied yet).</summary>
    [ObservableProperty] private KnA.Core.Music.MusicQueueAdvice? _musicAdvice;
    internal void UpdateMusicAdvice()
    {
        var chosen = Targets.Where(j => j.IsMusic).Select(j => j.Job).ToList();
        var advice = KnA.Core.Music.MusicAdvice.ForQueue(chosen.Count > 0 ? chosen : Jobs.Select(j => j.Job), chosen.Count > 0 ? CurrentMusic : null);
        // progress events come many times a second: the lines are drawn again only when they say something else
        if (advice is null || MusicAdvice is not { } shown || advice.Title != shown.Title || !advice.Lines.SequenceEqual(shown.Lines)) MusicAdvice = advice;
    }
    /// <summary>What they are compared with: the destination or preset picked last, or the person's own defaults.</summary>
    public (KnA.Core.Music.MusicSettings Settings, string? Preset) FormMusicStart { get; private set; }
    /// <summary>The settings of music added now: the column's in Pro, the saved ones in quick mode (its "Music goes to").</summary>
    public KnA.Core.Music.MusicSettings CurrentMusic => IsPro ? FormMusic : Queue.Settings.Music;

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(FormMusic))]
    private void StartMusicFromDefaults() { FormMusic = Queue.Settings.Music; FormMusicStart = (FormMusic, null); }

    /// <summary>A destination or a saved preset in the music column: the output folder and "replace" stay as they are.</summary>
    public void ApplyMusicPreset(MusicDestination d)
    {
        FormMusic = d.Apply(FormMusic);
        FormMusicStart = (d.Apply(Queue.Settings.Music), d.DisplayName);
    }

    /// <summary>The side column is filled again from the settings (saved or changed elsewhere).</summary>
    public void ReloadForm() => FormReloaded?.Invoke();

    public void SaveMusicDefaults(KnA.Core.Music.MusicSettings settings)
    {
        Queue.Settings.Music = settings;
        Queue.SaveSettings();
        StartMusicFromDefaults();
    }

    partial void OnMusicColumnChanged(bool value)
    {
        OnSelectionChanged();
        FormReloaded?.Invoke();
    }

    /// <summary>The presets of the side panel: this computer's, or the server's (shared and the account's own).</summary>
    public IReadOnlyList<Preset> Presets => Editor.Presets;

    [ObservableProperty] private string? _updateBanner;
    [ObservableProperty] private SelfStatus _self = new(null, false, [], 0, []);
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private string _queueStatus = L.T("Idle");
    [ObservableProperty] private string _hardwareInfo = L.T("Not detected yet.");
    [ObservableProperty] private bool _isDetecting;
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private string _windowTitle = "KnA - Konjiki no Autoencoder";
    /// <summary>Where the work happens: "This computer" or the server's name (top bar, opens Settings → KnA server).</summary>
    [ObservableProperty] private string _engineLabel = L.T("This computer");
    /// <summary>What the server connection has to say (lost connection, results back home…); click to dismiss.</summary>
    [ObservableProperty] private string? _remoteNotice;

    public string Version => "v" + AppInfo.Version;
    public bool IsEmpty => Jobs.Count == 0;
    public string StartLabel => IsRunning ? L.T("Stop") : L.T("Start");
    public string PauseLabel => IsPaused ? L.T("Resume") : L.T("Pause");
    /// <summary>The selected jobs the side column's settings are for: in Pro, only the videos or only the albums.</summary>
    private List<JobViewModel> Targets => Jobs.Where(j => j.IsSelected && (!IsPro || j.IsMusic == MusicColumn)).ToList();
    public string SettingsTarget
    {
        get
        {
            bool music = IsPro && MusicColumn;
            int others = Jobs.Count(j => j.IsSelected) - SelectedCount;
            var target = SelectedCount == 0 ? L.T(music ? "for new music" : "for new files") : music ? L.T("{0} album(s) selected", SelectedCount) : L.T("{0} selected", SelectedCount);
            return others == 0 ? target : target + " · " + L.T(music ? "the selected videos ({0}) stay as they are" : "the selected albums ({0}) stay as they are", others);
        }
    }
    public string ApplyLabel => SelectedCount > 0 ? L.T("Apply to {0} selected", SelectedCount) : L.T("Apply to selected");

    /// <summary>Raised when the side panel must reload <see cref="FormSettings"/> (preset picked, wizard).</summary>
    public event Action? FormReloaded;

    // ------------------------------------------------------------------ quick mode / Pro switch

    /// <summary>"Pro": the full editor, parameter pages and filter catalogue. Off: quick mode (destination, size, Start).</summary>
    public bool IsPro
    {
        get => Queue.Settings.IsPro;
        set { if (value != IsPro) SetPro(value); }
    }

    /// <summary>What quick mode will do with the current choice (shown under the destinations).</summary>
    public QuickPlan? QuickPlan { get; private set; }

    public void SetPro(bool pro)
    {
        Queue.Settings.Pro = pro;
        Queue.SaveSettings();
        foreach (var j in Jobs) j.IsPro = pro;
        if (pro) { FormSettings = Queue.Settings.Defaults; StartFromDefaults(); StartMusicFromDefaults(); }
        else RefreshQuick();
        OnSelectionChanged();
        OnPropertyChanged(nameof(IsPro));
        FormReloaded?.Invoke();
    }

    /// <summary>Quick mode's choice changed: the settings for new files follow it (on the GPU of the machine that encodes).</summary>
    public void SetQuick(QuickChoice choice)
    {
        Queue.Settings.Quick = choice;
        Queue.SaveSettings();
        RefreshQuick();
    }

    /// <summary>Builds quick mode's settings for the machine that encodes (this computer, or the server in client mode).</summary>
    public void RefreshQuick()
    {
        if (IsPro) return;
        QuickPlan = KnA.Core.Settings.QuickMode.Build(Queue.Settings.Quick, Editor.Capabilities, Queue.Settings.Defaults);
        FormSettings = QuickPlan.Settings;
    }

    public MainViewModel(QueueService queue)
    {
        Queue = queue;
        Editor = _localEditor = new LocalEditorEngine(queue);
        _onJob = j => Dispatcher.UIThread.Post(() => OnJobChanged(j));
        _onRemoved = id => Dispatcher.UIThread.Post(() => OnJobRemoved(id));
        _onQueue = () => Dispatcher.UIThread.Post(OnQueueChanged);
        Attach(queue);
        // songs of a Subsonic library are downloaded when their job runs, with the password from the keychain
        queue.SubsonicClients ??= (_, id) => queue.Settings.Subsonic.FirstOrDefault(a => a.Id == id) is { } a
            ? KnA.App.Views.SubsonicKeychain.Client(a, download: true) : null;
        queue.SubsonicFolders ??= (_, id) => queue.Settings.Subsonic.FirstOrDefault(a => a.Id == id) is { } a ? KnA.App.Views.SubsonicKeychain.Folder(a) : null;
        // AcoustID for the automatic tags of music jobs: the key of the settings / the release, the person's link from the keychain
        queue.Fingerprints ??= _ => KnA.Core.Music.AcoustIdClient.ClientKey(queue.Settings.AcoustIdClientKey) is { } aid
            ? new KnA.Core.Music.FingerprintSource(new KnA.Core.Music.AcoustIdClient(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, aid, KnA.App.Views.SubsonicKeychain.Read("acoustid-user")),
                KnA.Core.Tools.FfmpegLocator.LocateFpcalc(queue.Store.DataDirectory), queue.Tools?.Ffmpeg) : null;
        // automatic rules on the libraries: they queue here (not in client mode, where this queue does not encode)
        SubsonicRules = new KnA.Core.Music.SubsonicRuleService(queue, new KnA.Core.Music.SubsonicRuleStore(queue.Store.DataDirectory),
            () => IsRemote ? [] : queue.Settings.SubsonicRules.Select(r => new KnA.Core.Music.SubsonicRuleService.Entry(null, r,
                queue.Settings.Subsonic.FirstOrDefault(a => a.Id == r.AccountId), queue.Settings.Music, MusicDestinations)).ToList(),
            (_, a) => KnA.App.Views.SubsonicKeychain.Client(a));
        HardwareCheck = new HardwareCheckHost(queue.Store, () => queue.IsRunning);
        // The quality profiles follow what the test measured; the settings in the form stay as the person left them.
        HardwareCheck.Ended += results => Dispatcher.UIThread.Post(() => { if (queue.KeepProfileSpeeds(results) && !IsRemote) { ReloadPresets(); FormReloaded?.Invoke(); } });
        SelfCheck = new SelfCheck(queue, () => HardwareCheck.Status.Running);
        SelfCheck.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            Self = SelfCheck.Status;
            OnPropertyChanged(nameof(SelfLine));
            OnPropertyChanged(nameof(SelfTip));
            OnPropertyChanged(nameof(SelfWell));
            OnPropertyChanged(nameof(SelfToLookAt));
            OnPropertyChanged(nameof(HiddenLabel));
            // It may have repeated the detection.
            if (!Self.Running && !IsDetecting && !IsRemote) RefreshHardware();
        });
        (ArrService, Arr) = KnA.App.Views.LocalArr.Create(queue, () => IsRemote);
        queue.QueueCompleted += action => Dispatcher.UIThread.Post(() =>
            PowerActions.Run(action, () => Dialogs?.CloseApp()));
        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));

        FormSettings = queue.Settings.Defaults;
        StartFromDefaults();
        StartMusicFromDefaults();
        KnA.Core.Settings.QuickMode.LoadCached(queue.Store.DataDirectory);
        RefreshQuick();
        Watch = new WatchFolderService(queue);
        RefreshHardware();
        // The test follows the machine: first start, a new GPU or driver, updated encoder programs.
        if (queue.HardwareTestNeeded() is not null)
            Detection = DetectHardwareAsync();
    }

    // ------------------------------------------------------------------ form & presets

    /// <summary>Presets changed elsewhere (preset manager).</summary>
    public void ReloadPresets() => OnPropertyChanged(nameof(Presets));

    public void ApplyPreset(Preset p)
    {
        FormSettings = p.Settings with { PresetName = p.Name };
        FormStart = (p.Settings, p.Name);
        FormReloaded?.Invoke();
    }

    public async Task RunWizardAsync()
    {
        if (Dialogs is null) return;
        if (await Dialogs.ShowWizardAsync(this) is { } p) { OnPropertyChanged(nameof(Presets)); ApplyPreset(p); }
    }

    public async Task DeletePresetAsync(Preset p)
    {
        if (p.BuiltIn || Dialogs is null) return;
        if (!await Dialogs.ConfirmAsync(L.T("Delete preset"), L.T("Delete the preset \"{0}\"?", p.Name))) return;
        try { await Editor.DeletePresetAsync(p.Name); }
        catch (RemoteException ex) { await Dialogs.ShowTextAsync(L.T("Error"), ex.Message); return; }
        FormSettings = FormSettings with { PresetName = null };
        if (FormStart.Preset == p.Name) StartFromDefaults();
        OnPropertyChanged(nameof(Presets));
        FormReloaded?.Invoke();
    }

    public async Task SaveAsPresetAsync(string name)
    {
        var p = await Editor.SavePresetAsync(new Preset(name.Trim(), null, FormSettings with { PresetName = name.Trim() }));
        OnPropertyChanged(nameof(Presets));
        ApplyPreset(p);
    }

    /// <summary>Where music can go: KnA's destinations, then the music presets saved on this computer.</summary>
    public IReadOnlyList<MusicDestination> MusicDestinations => KnA.Core.Music.MusicPresets.Destinations(Queue.Settings.MusicPresets);

    /// <summary>Saves the audio converter's settings as a preset (one with that name is updated).</summary>
    public KnA.Core.Music.MusicPreset SaveMusicPreset(string name, KnA.Core.Music.MusicSettings settings)
    {
        var (list, saved) = KnA.Core.Music.MusicPresets.Save(Queue.Settings.MusicPresets, name, settings);
        SetMusicPresets(list);
        return saved;
    }

    public void DeleteMusicPreset(string id)
    {
        if (Queue.Settings.MusicPresets.Any(p => p.Id == id && p.Name == FormMusicStart.Preset)) FormMusicStart = (Queue.Settings.Music, null);
        SetMusicPresets(Queue.Settings.MusicPresets.Where(p => p.Id != id).ToList());
    }

    public void SetMusicPresets(List<KnA.Core.Music.MusicPreset> list)
    {
        Queue.Settings.MusicPresets = list;
        Queue.SaveSettings();
        // foobar2000's "Send to KnA for" menu lists them too (from its next start)
        var configured = Queue.Settings.Foobar2000Path;
        _ = Task.Run(() => { if (KnA.Core.Tools.Foobar2000.Find(configured) is { } fb) KnA.Core.Tools.Foobar2000.UpdateMenu(fb, list); });
    }

    public JobSettings CurrentSettings() => FormSettings;

    [RelayCommand]
    private void SaveDefaults()
    {
        if (IsPro && MusicColumn) { SaveMusicDefaults(FormMusic); FormReloaded?.Invoke(); return; }
        Queue.Settings.Defaults = CurrentSettings();
        Queue.SaveSettings();
        StartFromDefaults();
        FormReloaded?.Invoke();
    }

    public bool HasSelection => SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyToSelected()
    {
        // In quick mode one choice holds both: each job takes the settings of its own kind.
        var s = CurrentSettings();
        var (albums, videos) = (Targets.Where(j => j.IsMusic).Select(j => j.Id).ToList(), Targets.Where(j => !j.IsMusic).Select(j => j.Id).ToList());
        if (videos.Count > 0) Engine.UpdateSettings(videos, _ => s);
        if (albums.Count > 0) UpdateMusic(albums, CurrentMusic);
    }

    // ------------------------------------------------------------------ queue

    public void AddPaths(IEnumerable<string> paths, string? preset = null)
    {
        var settings = preset is not null && Editor.GetPreset(preset) is { } p ? p.Settings with { PresetName = p.Name } : CurrentSettings();
        // On a server: the files are uploaded by themselves and their results come back into the output folder.
        if (Remote is { } remote) remote.AddLocalPaths(paths, settings, Queue.Settings.FolderExtensions, Queue.Settings.OutputDirectory);
        else Queue.AddPaths(paths, settings, Queue.Settings.FolderExtensions);
    }

    /// <summary>
    /// Files given on the command line (Send To, "open with", foobar2000's "Send to KnA"): music is converted album by
    /// album, with the destination foobar2000 asked for, the rest is queued as video. What cannot be queued is said.
    /// </summary>
    public async Task AddLaunchedAsync(Platform.LaunchArgs a)
    {
        bool IsMusic(string p) => a.Music is not null ? KnA.Core.Music.MusicLibrary.IsSource(p) || Directory.Exists(p)
            : Remote is { } remote ? IsRemoteMusic(remote, p, a.Paths, null)
            : DropClassifier.Classify([p], Queue).Items is [{ Kind: DropKind.Music }];
        var music = a.Paths.Where(IsMusic).ToList();
        var others = a.Paths.Except(music).ToList();
        var said = new List<string>();
        if (music.Count > 0)
        {
            var settings = CurrentMusic;
            if (MusicDestinations.FirstOrDefault(d => d.Id == a.Music) is { } destination) settings = destination.Apply(settings);
            else if (a.Music is { Length: > 0 }) said.Add(L.T("KnA no longer has the destination asked for ({0}): your music settings are used. Restart foobar2000 to refresh its menu.", a.Music));
            if (AddMusic(music, settings, a.Picked) == 0) said.Add(L.T("These tracks are already waiting in the queue with the same settings."));
        }
        var unknown = a.Music is null ? [] : others.Where(p => !MediaExtensions.IsVideo(p)).ToList();
        if (others.Except(unknown).ToList() is { Count: > 0 } videos) AddPaths(videos, a.Preset);
        if (unknown.Count > 0) said.Add(L.T("KnA does not convert these files:") + "\n" + string.Join("\n", unknown.Take(20).Select(p => "• " + Path.GetFileName(p))) + (unknown.Count > 20 ? "\n…" : ""));
        if (said.Count > 0 && Dialogs is not null) await Dialogs.ShowTextAsync("KnA", string.Join("\n\n", said));
    }

    /// <summary>
    /// Smart drop: videos, discs and folders are queued, subtitles/audio/fonts join the job they were dropped on
    /// (or the video with the same name), presets are imported. Rejects, duplicates and big folders are confirmed first.
    /// </summary>
    public async Task DropAsync(IReadOnlyList<string> paths, Guid? targetJob = null)
    {
        if (Remote is { } remote)
        {
            // On a server: videos and folders are uploaded and queued; subtitles, audio and fonts are uploaded and join
            // the job they were dropped on (or the server's video with the same name).
            // Music (folders with audio and no video, audio files that belong to no video) is converted album by album.
            var music = paths.Where(p => IsRemoteMusic(remote, p, paths, targetJob)).ToList();
            if (music.Count > 0) AddMusic(music, CurrentMusic);
            var externals = paths.Except(music).Where(DropClassifier.IsExternal).ToList();
            AddPaths(paths.Except(music).Where(p => Directory.Exists(p) || MediaExtensions.IsVideo(p)));
            if (externals.Count == 0) return;
            try
            {
                var onServer = await Editor.ExternalFilesAsync(externals);
                var dropped = await remote.Client.DropAsync(onServer, targetJob, CurrentSettings());
                if (dropped.Messages.Count > 0 && Dialogs is not null) await Dialogs.ShowTextAsync("KnA", string.Join("\n", dropped.Messages));
            }
            catch (RemoteException ex) { if (Dialogs is not null) await Dialogs.ShowTextAsync(L.T("Error"), ex.Message); }
            return;
        }
        var plan = DropClassifier.Classify(paths, Queue, targetJob);
        if (Dialogs is not null && (plan.NeedsConfirmation || !plan.HasWork))
        {
            string Describe(DropItem i) => i.Kind switch
            {
                DropKind.Video => L.T("queued"),
                DropKind.Disc => L.T("disc: every title is queued"),
                DropKind.Folder => L.T("folder: {0} video(s), {1} disc(s)", i.Videos, i.Discs),
                DropKind.External => L.T("attached to its video"),
                DropKind.Preset => L.T("preset imported"),
                DropKind.Music => L.T("music: {0} track(s)", i.Tracks),
                _ => i.Reason ?? i.Kind.ToString(),
            };
            var lines = string.Join("\n", plan.Items.Take(30).Select(i => $"• {Path.GetFileName(i.Path.TrimEnd('/', '\\'))} — {Describe(i)}"));
            if (plan.Items.Count > 30) lines += "\n…";
            if (!plan.HasWork) { await Dialogs.ShowTextAsync(L.T("Nothing to do."), lines); return; }
            if (!await Dialogs.ConfirmAsync("KnA", L.T("KnA will do this:") + "\n\n" + lines + "\n\n" + L.T("Continue?"))) return;
        }
        var r = await DropClassifier.ApplyAsync(plan, Queue, CurrentSettings(), music: CurrentMusic);
        if (r.Presets > 0) { OnPropertyChanged(nameof(Presets)); FormReloaded?.Invoke(); }
        if (r.Messages.Count > 0 && Dialogs is not null) await Dialogs.ShowTextAsync("KnA", string.Join("\n", r.Messages));
    }

    /// <summary>The audio converter's panel: the settings of these albums (none: of new music, and adding music).</summary>
    public async Task OpenMusicAsync(IReadOnlyList<QueueJob> jobs)
    {
        if (Dialogs is not null) await Dialogs.ShowMusicAsync(this, jobs);
    }

    [RelayCommand]
    private Task OpenMusic()
    {
        // Pro: the music's settings are in the side column, like the video's (an album's own open from its card).
        if (!IsPro) return OpenMusicAsync(Jobs.Where(j => j.IsSelected && j.Job.IsMusic).Select(j => j.Job).ToList());
        if (MusicColumn) FormReloaded?.Invoke(); else MusicColumn = true;
        return Task.CompletedTask;
    }

    /// <summary>Music (albums, folders, discographies) queued with <paramref name="settings"/>: one job per album.</summary>
    public int AddMusic(IReadOnlyList<string> paths, KnA.Core.Music.MusicSettings settings, IReadOnlyDictionary<string, List<int>>? picked = null) =>
        Remote is { } remote ? remote.AddLocalMusic(paths, settings, settings.OutputFolder ?? Queue.Settings.OutputDirectory, picked)
            : Queue.AddMusic(paths, settings, picked: picked).Count;

    public void UpdateMusic(IEnumerable<Guid> ids, KnA.Core.Music.MusicSettings settings)
    {
        if (Remote is { } remote) remote.UpdateMusic(ids, settings);
        else Queue.UpdateMusic(ids, settings);
    }

    /// <summary>Client mode: a dropped folder or audio file that is music (not an external track of a video here or on the server).</summary>
    private bool IsRemoteMusic(RemoteQueue remote, string p, IReadOnlyList<string> dropped, Guid? targetJob)
    {
        if (Directory.Exists(p)) return DropClassifier.Classify([p], Queue).Items is [{ Kind: DropKind.Music }];
        if (KnA.Core.Music.CueSheet.IsCueFile(p)) return targetJob is null;
        if (targetJob is not null || MediaExtensions.IsVideo(p) || !KnA.Core.Music.MusicFormats.IsAudioFile(p)) return false;
        var name = Path.GetFileName(p);
        bool Belongs(string video) => name.StartsWith(Path.GetFileNameWithoutExtension(video), StringComparison.OrdinalIgnoreCase);
        return !dropped.Any(v => MediaExtensions.IsVideo(v) && Belongs(v)) && !remote.Jobs.Any(j => !j.IsMusic && Belongs(j.FileName));
    }

    public async Task OpenEditorAsync(JobViewModel j, string tab = "tracks")
    {
        if (Dialogs is null) return;
        if (j.Job.IsMusic) { await OpenMusicAsync([j.Job]); return; }
        // On a server the same editor works through its API (analysis, previews, OCR, AI run there).
        if (Remote is { } remote && !remote.OnServer(j.Job))
        {
            await Dialogs.ShowTextAsync(L.T("Editor"), L.T("This file is still on this computer: it can be edited once it is uploaded to the server."));
            return;
        }
        await Dialogs.ShowEditorAsync(this, j.Job, tab);
    }

    public static void OpenInBrowser(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    [RelayCommand]
    private async Task AddFiles()
    {
        if (Dialogs is null) return;
        AddPaths(await Dialogs.PickFilesAsync());
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        if (Dialogs is null) return;
        if (await Dialogs.PickFolderAsync() is { } folder) AddPaths([folder]);
    }

    [RelayCommand]
    private async Task StartStop()
    {
        if (Remote is { } remote)
        {
            if (remote.IsRunning) remote.Stop(); else remote.Start();
            return;
        }
        if (Queue.IsRunning)
        {
            await Queue.StopAsync();
            return;
        }
        if (Queue.RefreshTools() is null)
        {
                if (Dialogs is not null) await Dialogs.ShowSettingsAsync(this, "updates");
            if (Queue.RefreshTools() is null) return;
            return;
        }
        Queue.Start();
    }

    [RelayCommand]
    private void PauseResume()
    {
        if (Remote is { } remote) { if (remote.IsPaused) remote.Resume(); else remote.Pause(); return; }
        if (Queue.IsPaused) Queue.Resume(); else Queue.Pause();
    }

    [RelayCommand] private void RemoveSelected() => Engine.Remove(Jobs.Where(j => j.IsSelected).Select(j => j.Id));
    [RelayCommand] private void RetrySelected() => Engine.Reset(Jobs.Where(j => j.IsSelected).Select(j => j.Id));
    [RelayCommand] private void ClearFinished() => Engine.RemoveByStatus(JobStatus.Done, JobStatus.Warning);

    [RelayCommand]
    private void SelectAll()
    {
        bool all = Jobs.Count > 0 && Jobs.All(j => j.IsSelected);
        _selecting = true;
        try { foreach (var j in Jobs) j.IsSelected = !all; }
        finally { _selecting = false; }
        OnSelectionChanged();
    }

    public async Task ShowLogAsync(JobViewModel j)
    {
        if (Dialogs is null) return;
        string log;
        try { log = Remote is { } remote ? await remote.LogAsync(j.Job) : j.Job.Log; }
        catch (RemoteException ex) { log = ex.Message; }
        await Dialogs.ShowTextAsync(L.T("Log") + " — " + j.FileName, string.IsNullOrWhiteSpace(log) ? L.T("(empty — the log fills while the file is processed)") : log);
    }

    public async Task ShowCommandAsync(JobViewModel j)
    {
        if (Dialogs is null) return;
        string cmd;
        try { cmd = Remote is { } remote ? await remote.CommandAsync(j.Job) : j.Job.CommandLine ?? await Queue.PreviewCommandAsync(j.Job); }
        catch (Exception ex) { cmd = L.T("Cannot build the command: {0}", ex.Message); }
        await Dialogs.ShowTextAsync(L.T("FFmpeg command"), cmd);
    }

    private bool _selecting;
    /// <summary>How many were selected when the column last followed: switching it by hand with the same selection is the person's choice.</summary>
    private int _followed;

    internal void OnSelectionChanged()
    {
        if (_selecting) return;
        // Only albums selected, or only videos: the column shows the settings that are for them.
        var picked = Jobs.Where(j => j.IsSelected).ToList();
        if (IsPro && _followed != picked.Count && picked.Count > 0 && picked.All(j => j.IsMusic != MusicColumn))
        {
            _followed = picked.Count;
            MusicColumn = !MusicColumn;
            return;
        }
        _followed = picked.Count;
        SelectedCount = Targets.Count;
        OnPropertyChanged(nameof(SettingsTarget));
        UpdateMusicAdvice();
        OnPropertyChanged(nameof(ApplyLabel));
        ApplyToSelectedCommand.NotifyCanExecuteChanged();
    }

    private void OnJobChanged(QueueJob job)
    {
        if (!_byId.TryGetValue(job.Id, out var vm))
        {
            vm = new JobViewModel(job, this);
            _byId[job.Id] = vm;
            Jobs.Add(vm);
        }
        vm.Refresh();
        if (job.IsMusic) UpdateMusicAdvice();
        UpdateQueueStatus();
    }

    private void OnJobRemoved(Guid id)
    {
        if (_byId.Remove(id, out var vm)) Jobs.Remove(vm);
        OnSelectionChanged();
        UpdateQueueStatus();
    }

    internal void OnQueueChanged()
    {
        // Mirror the service order (moves). The engine may be ahead of this list: a job added on another thread whose
        // own event has not arrived here yet is skipped, and takes no place.
        int place = 0;
        foreach (var id in Engine.Jobs.Select(j => j.Id))
        {
            if (!_byId.TryGetValue(id, out var vm)) continue;
            int cur = Jobs.IndexOf(vm);
            if (cur < 0) continue;
            if (cur != place) Jobs.Move(cur, place);
            place++;
        }
        IsRunning = Engine.IsRunning;
        IsPaused = Engine.IsPaused;
        UpdateEngineLabel();
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(PauseLabel));
        UpdateQueueStatus();
    }

    private void UpdateQueueStatus()
    {
        var all = Engine.Jobs;
        int done = all.Count(j => j.Status is JobStatus.Done or JobStatus.Warning);
        int ready = all.Count(j => j.Status == JobStatus.Ready);
        int failed = all.Count(j => j.Status is JobStatus.Error or JobStatus.Stopped);
        var cur = Engine.CurrentJob;
        QueueStatus = Remote is { Connected: false } ? L.T("KnA server not reachable: retrying…")
            : Remote is { BusyWithOthers: true, IsPaused: false } ? L.T("The server is encoding another account's file") + (ready > 0 ? " · " + L.T("{0} ready · {1} done", ready, done) : "")
            : Engine.IsPaused ? L.T("Paused")
            : Remote is { StartsWhenSent: true, ServerRunning: false } ? L.T("Sending to the server: the encode starts by itself")
            : Engine.IsRunning ? $"{L.T("Encoding")} {done + 1}/{all.Count}{(cur is null ? "" : $" · {cur.Percent:0}%")}"
            : all.Count > 0 ? L.T("{0} ready · {1} done", ready, done) + (failed > 0 ? " · " + L.T("{0} failed", failed) : "") : L.T("Idle");
        WindowTitle = Engine.IsRunning && cur is not null ? $"{cur.Percent:0}% · KnA" : "KnA - Konjiki no Autoencoder";
    }

    // ------------------------------------------------------------------ this computer or a KnA server

    private void Attach(IQueueEngine e)
    {
        e.JobChanged += _onJob;
        e.JobRemoved += _onRemoved;
        e.QueueChanged += _onQueue;
    }

    private void Detach(IQueueEngine e)
    {
        e.JobChanged -= _onJob;
        e.JobRemoved -= _onRemoved;
        e.QueueChanged -= _onQueue;
    }

    /// <summary>The list shows <see cref="Engine"/>'s jobs again (after switching where the work happens).</summary>
    private void ReloadJobs()
    {
        _byId.Clear();
        Jobs.Clear();
        foreach (var j in Engine.Jobs) OnJobChanged(j);
        OnSelectionChanged();
        OnQueueChanged();
        RefreshHardware();
        OnPropertyChanged(nameof(IsRemote));
    }

    private void UpdateEngineLabel() =>
        EngineLabel = Remote is { } r
            ? (r.Connected ? "🌐 " : "⚠ ") + (r.Server?.Name ?? r.Client.BaseUri.Host) + " · " + r.Client.User
              + (r.Streaming > 0 ? " · ⇅ " + L.T("{0} file(s) read from here: keep this computer on", r.Streaming) : "")
            : "🖥 " + L.T("This computer");

    /// <summary>
    /// Encodes on a KnA server from now on: checks it (version, account), mirrors its queue. Throws
    /// <see cref="RemoteException"/> with a plain reason when it can't; this computer's queue stays as it was.
    /// </summary>
    public async Task ConnectAsync(RemoteServerSettings server, string password, CancellationToken ct = default)
    {
        var client = new KnaClient(server.Url ?? "", server.User ?? "", password, server.PinnedCertificate);
        var paths = new ServerPaths(client, Queue.Store.DataDirectory);
        var remote = new RemoteQueue(client, Queue.Store.DataDirectory, paths) { Transfer = Queue.Settings.Remote.Transfer };
        // A server without room even for the result: this computer makes the file from the video that comes back.
        if (Queue.Tools is not null || Queue.RefreshTools() is not null) remote.Finish = Queue.FinishReceivedAsync;
        var editor = new RemoteEditorEngine(client, Path.Combine(Queue.Store.DataDirectory, "remote-cache"), paths);
        // Before connecting: the first sync already reports results deleted unclaimed and brings finished ones home.
        remote.Notice += (text, _) => Dispatcher.UIThread.Post(() => { RemoteNotice = text; UpdateQueueStatus(); UpdateEngineLabel(); RefreshHardware(); });
        remote.Notify += (title, text, _) => { if (Queue.Settings.Remote.Notifications) Platform.DesktopNotifications.Show(title, text); };
        try { await remote.ConnectAsync(ct); await editor.RefreshAsync(ct); }
        catch { await remote.DisposeAsync(); throw; }
        await DisconnectAsync(keepSetting: true);
        Detach(Queue);
        Remote = remote;
        Editor = editor;
        Attach(remote);
        ReloadJobs();
        OnPropertyChanged(nameof(Presets));
        FormReloaded?.Invoke();
    }

    /// <summary>Back to this computer (one click): the server keeps its jobs; results come back at the next connection.</summary>
    public async Task DisconnectAsync(bool keepSetting = false)
    {
        if (Remote is not { } remote) return;
        Detach(remote);
        Remote = null;
        (Editor as RemoteEditorEngine)?.ClearCache();
        Editor = _localEditor;
        Attach(Queue);
        await remote.DisposeAsync();
        ReloadJobs();
        OnPropertyChanged(nameof(Presets));
        FormReloaded?.Invoke();
        if (!keepSetting)
        {
            Queue.Settings.Remote = Queue.Settings.Remote with { Enabled = false };
            Queue.SaveSettings();
        }
    }

    /// <summary>At start: the server chosen last time, with the password from the system's keychain.</summary>
    public async Task ConnectSavedServerAsync()
    {
        var rs = Queue.Settings.Remote;
        if (!rs.Enabled || string.IsNullOrWhiteSpace(rs.Url) || string.IsNullOrWhiteSpace(rs.User)) return;
        string? password = null;
        try { password = SecretStores.ForThisSystem().Read(SecretStores.Key(rs.Url, rs.User)); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception) { }
        if (password is null)
        {
            RemoteNotice = L.T("Encoding on this computer: the password of the KnA server {0} is not in the system's keychain. Type it in Settings → KnA server.", rs.Url);
            return;
        }
        EngineLabel = "⏳ " + rs.Url;
        try { await ConnectAsync(rs, password); }
        catch (RemoteException ex)
        {
            RemoteNotice = L.T("Encoding on this computer meanwhile: {0}", ex.Message);
            UpdateEngineLabel();
        }
    }

    [RelayCommand] private void DismissNotice() => RemoteNotice = null;

    // ------------------------------------------------------------------ KnA checks itself

    public string SelfLine => L.T("KnA checked itself") + ": " + (Self.Running ? L.T("Checking…") : Self.Checked is not { } at ? L.T("in a moment")
        : (Self.Notices.Count(n => n.State != CheckState.Ok) is > 0 and var n ? L.T("{0} to look at", n) : L.T("all well")) + " · " + at.ToLocalTime().ToString(at.ToLocalTime().Date == DateTime.Today ? "t" : "d"));
    /// <summary>The dot beside this computer's name: green when the last check found nothing, yellow when something is to look at.</summary>
    public bool SelfWell => Self.Checked is not null && !SelfToLookAt;
    public bool SelfToLookAt => Self.Notices.Any(n => n.State != CheckState.Ok);
    public string SelfTip => string.Join("\n", Self.Unread.Prepend(L.T("At the start and once a day KnA checks its programs, its folders, the disks and the graphics card. Nothing is sent.")));
    public string? HiddenLabel => Self.Hidden > 0 ? L.T("Show the hidden ones ({0})", Self.Hidden) : null;

    [RelayCommand] private Task CheckSelf() => Task.Run(() => SelfCheck.RunAsync());
    [RelayCommand] private void HideSelfNotice(string key) => SelfCheck.Hide(key);
    [RelayCommand] private void ShowHiddenNotices() => SelfCheck.ShowHidden();

    [RelayCommand]
    private async Task OpenServerSettings()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowSettingsAsync(this, "server");
        Queue.RefreshTools();
        RefreshHardware();
        OnPropertyChanged(nameof(Presets));
    }

    // ------------------------------------------------------------------ hardware / settings

    [RelayCommand]
    private async Task DetectHardwareAsync()
    {
        if (Remote is not null) { RefreshHardware(); return; }   // the server tests its own hardware
        IsDetecting = true;
        HardwareInfo = L.T("Testing…");
        try
        {
            var progress = new Progress<string>(l => HardwareInfo = l.Trim());
            await Task.Run(() => Queue.DetectHardwareAsync(progress));
        }
        catch (Exception ex)
        {
            HardwareInfo = ex.Message;
        }
        finally
        {
            IsDetecting = false;
            RefreshHardware();
            FormReloaded?.Invoke();
        }
    }

    private void RefreshHardware()
    {
        Hardware.Clear();
        // Client mode: the hardware that encodes is the server's.
        var caps = Remote is { } remote ? remote.Capabilities : Queue.Settings.Capabilities;
        if (Remote is { Server: { } info })
        {
            if (caps is not null) FillHardwareTable(caps, localOs: false);
            HardwareInfo = L.T("KnA server \"{0}\" · KnA {1} · {2}", info.Name, info.Version, info.Platform)
                           + (caps is null ? "\n" + L.T("Its hardware has not been tested yet (its web page: Settings → Hardware).")
                               : "\n" + caps.Version.Replace("ffmpeg version ", "FFmpeg ").Split(" Copyright")[0]);
            return;
        }
        if (caps is null)
        {
            HardwareInfo = Queue.Tools is null ? L.T("FFmpeg not found — open Settings.") : L.T("Not detected yet.");
            return;
        }
        FillHardwareTable(caps);
        LocalHardwareInfo(caps);
    }

    private void FillHardwareTable(FfmpegCapabilities caps, bool localOs = true)
    {
        HardwareCell Cell(VideoCodec c, EncoderBackend b)
        {
            var e = caps.Find(c, b);
            if (e is null) return new HardwareCell { Text = "—", Ok = false };
            return new HardwareCell
            {
                Text = caps.IsUsable(c, b, true) ? "10-bit" : e.Works8Bit ? "8-bit" : "✕",
                Ok = e.Usable,
                Tooltip = e.Encoder + (e.Error is null ? "" : ": " + e.Error)
                    + (caps.RigayaOnly(c, b) is null ? "" : "\n10-bit: " + L.T("only with {0}", RigayaEncoders.DisplayName(b))),
            };
        }
        foreach (var b in VideoEncoders.AllBackends)
        {
            if (b == EncoderBackend.Vulkan && !caps.Encoders.Any(e => e.Backend == b && e.Compiled)) continue;
            // A server's table: the backends its own detection found (its system may differ from this one).
            if (!localOs && !caps.Encoders.Any(e => e.Backend == b && e.Compiled)) continue;
            if (localOs && b == EncoderBackend.VideoToolbox && !OperatingSystem.IsMacOS()) continue;
            if (localOs && b == EncoderBackend.Vaapi && !OperatingSystem.IsLinux()) continue;
            if (localOs && b == EncoderBackend.Amf && OperatingSystem.IsMacOS()) continue;
            Hardware.Add(new HardwareRow { Name = b.Short(), H264 = Cell(VideoCodec.H264, b), Hevc = Cell(VideoCodec.HEVC, b), Av1 = Cell(VideoCodec.AV1, b) });
        }
    }

    private void LocalHardwareInfo(FfmpegCapabilities caps)
    {
        // The table shows H.264/HEVC/AV1; the other codecs that work are listed with their backends.
        var others = caps.Encoders.Where(e => e.Usable && e.Codec is not (VideoCodec.H264 or VideoCodec.HEVC or VideoCodec.AV1))
            .GroupBy(e => e.Codec).Select(g => $"{g.Key.Short()} ({string.Join("/", g.Select(e => e.Backend.Short()).Distinct())})");
        var main = caps.Main;
        string aac = Queue.Tools?.Qaac is not null ? "qaac" : caps.Builds.Any(b => b.Has("libfdk_aac")) ? "libfdk_aac" : caps.Builds.Any(b => b.Has("aac_at")) ? "AudioToolbox" : Queue.Tools?.Fdkaac is not null ? "fdkaac" : "FFmpeg";
        HardwareInfo = $"{caps.Version.Replace("ffmpeg version ", "FFmpeg ").Split(" Copyright")[0]}"
                       + (caps.Builds.Count > 1 ? " + " + L.T("{0} custom build(s)", caps.Builds.Count - 1) : "")
                       + $" · libass {(caps.HasLibass ? "✓" : "✕")} · libplacebo {(caps.HasLibplacebo ? "✓" : "✕")}"
                       + $" · Blu-ray {(main?.HasBluray == true ? "✓" : "✕")} · DVD {(main?.HasDvdVideo == true ? "✓" : "✕")} · AAC {aac}"
                       + $" · CPU {KnA.Core.Tools.CpuFeatures.Description}"
                       + (KnA.Core.Queue.JobRunner.RigayaFor(Queue.Tools) is { Count: > 0 } rig
                           ? " · rigaya: " + string.Join(", ", rig.Keys.Select(KnA.Core.Encoding.RigayaEncoders.DisplayName)) : "")
                       + "\n" + L.T("Also: {0}", string.Join(", ", others));
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowSettingsAsync(this);
        Queue.RefreshTools();
        RefreshHardware();
        OnPropertyChanged(nameof(Presets));
    }

    /// <summary>
    /// Once a day at most (at start and while KnA stays open): a newer KnA is installed by itself when the program
    /// folder may be written, otherwise the banner only tells about it.
    /// </summary>
    public async Task CheckUpdatesOnStartAsync()
    {
        var s = Queue.Settings;
        // Quick mode's destinations: corrected limits come from the repository's copy (at most once a week).
        // Then foobar2000's "Send to KnA for" menu lists the ones in use.
        _ = Task.Run(async () =>
        {
            if (s.CheckUpdatesOnStart) await KnA.Core.Settings.QuickMode.RefreshAsync(Queue.Store.DataDirectory);
            if (KnA.Core.Tools.Foobar2000.Find(s.Foobar2000Path) is { } fb) KnA.Core.Tools.Foobar2000.UpdateMenu(fb, s.MusicPresets);
        });
        if (!s.CheckUpdatesOnStart || s.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(20)) return;
        try
        {
            var r = await Task.Run(() => AppUpdater.AutoUpdateAsync("desktop", Queue.Store.DataDirectory, s.AutoInstallUpdates));
            s.LastUpdateCheck = DateTimeOffset.Now;
            Queue.SaveSettings();
            if (r.State != AutoUpdateState.UpToDate) UpdateBanner = r.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException) { }
    }

    [RelayCommand]
    private async Task OpenUpdates()
    {
        UpdateBanner = null;
        if (Dialogs is not null) await Dialogs.ShowSettingsAsync(this, "updates");
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var actual = Avalonia.Application.Current?.ActualThemeVariant;
        var next = actual == Avalonia.Styling.ThemeVariant.Dark || actual == App.GoldenDarkness ? "Light" : "Dark";
        Queue.Settings.Theme = next;
        Queue.SaveSettings();
        App.ApplyTheme(next);
    }
}
