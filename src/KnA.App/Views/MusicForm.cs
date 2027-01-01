using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Settings;

namespace KnA.App.Views;

/// <summary>Part of the music settings shown by one tab of the main window's side column (the web page has the same tabs).</summary>
public enum MusicTab
{
    /// <summary>Destinations and saved presets, adding music.</summary>
    Preset,
    /// <summary>Format, quality, sample rate, bit depth, channels.</summary>
    Format,
    /// <summary>Volume, SACD and DSD, foobar2000's DSP.</summary>
    Sound,
    /// <summary>Cover art, MusicBrainz.</summary>
    Tags,
    /// <summary>Names, output folder.</summary>
    Folders,
}

/// <summary>
/// The audio converter's settings, shared by the side column in Pro (one tab at a time, short lists as buttons) and the
/// Music window (everything). Mirrors renderMusicForm of wwwroot/music.js: same fields, only those the format uses.
/// </summary>
public sealed class MusicForm : StackPanel
{
    private static readonly string[] Templates =
    [
        "",
        "{albumartist}/{year} - {album}/{disc}{track} - {title}",
        "{albumartist}/{album}/{disc}{track} {title}",
        "{albumartist} - {album}/{disc}{track} - {title}",
        "{albumartist}/{album}/{disc}{track} - {title}",
        "{artist} - {title}",
    ];
    /// <summary>MP3's constant bitrates people use (MPEG-1 Layer III has no others between 128 and 320).</summary>
    private static readonly int[] Mp3Rates = [320, 256, 224, 192, 160, 128];

    private readonly MainViewModel _vm;
    private readonly bool _window;
    private MusicSettings _s;
    private MusicTab? _tab;
    /// <summary>The saved preset last chosen: its name is proposed when saving, also after a field changed.</summary>
    private MusicDestination? _preset;
    private ComboBox? _dest;
    private TextBlock? _destHelp;
    private bool _filling;

    /// <summary>A field was changed by hand.</summary>
    public event Action<MusicSettings>? Changed;
    /// <summary>A destination or a saved preset was picked (or just saved): its settings are in <see cref="Settings"/>.</summary>
    public event Action<MusicDestination>? Picked;
    /// <summary>Music was added to the queue with these settings.</summary>
    public event Action? Added;

    /// <param name="tab">The tab shown; null = everything, one under the other (the window).</param>
    public MusicForm(MainViewModel vm, MusicSettings settings, MusicTab? tab)
    {
        _vm = vm;
        _s = settings;
        _tab = tab;
        _window = tab is null;
        Spacing = 12;
        Rebuild();
    }

    public MusicSettings Settings => _s;

    public MusicTab? Tab
    {
        get => _tab;
        set { if (_tab != value) { _tab = value; Rebuild(); } }
    }

    private void Set(MusicSettings s, bool rebuild = false)
    {
        if (_filling || s == _s) return;   // a control filled again with the same value is not a change
        _s = s;
        ShowDestination();
        if (rebuild) Dispatcher.UIThread.Post(Rebuild);
        Changed?.Invoke(s);
    }

    private bool On(MusicTab tab) => _tab is null || _tab == tab;

    /// <summary>A short list: buttons in the side column, a menu in the window.</summary>
    private Control Pick<T>(string label, IEnumerable<(T, string)> items, T current, Action<T> picked, string? hint = null) =>
        Ui.Field(label, _window ? Ui.Combo(items, current, picked) : Ui.Choice(label, items, current, picked), hint);

    /// <summary>Two fields side by side in the window, one under the other in the column.</summary>
    private void Add(params Control?[] fields)
    {
        var shown = fields.OfType<Control>().ToArray();
        if (_window && fields.Length > 1 && shown.Length > 0) Children.Add(Ui.Columns(shown.Length == 1 ? [shown[0], new Control()] : shown));
        else foreach (var f in shown) Children.Add(f);
    }

    public void Rebuild()
    {
        _filling = true;
        try
        {
            Children.Clear();
            (_dest, _destHelp) = (null, null);
            if (On(MusicTab.Preset)) PresetBlock();
            if (On(MusicTab.Format)) FormatBlock();
            if (On(MusicTab.Sound)) SoundBlock();
            if (On(MusicTab.Tags)) TagsBlock();
            if (On(MusicTab.Folders)) FoldersBlock();
        }
        finally { _filling = false; }
    }

    // ------------------------------------------------------------------ presets, adding music

    private void PresetBlock()
    {
        var destinations = _vm.MusicDestinations;
        var match = MusicPresets.Match(destinations, _s);
        _preset = destinations.FirstOrDefault(d => d.Own && d.Id == (match ?? _preset)?.Id);
        _destHelp = Ui.Muted(match?.DisplayDescription ?? "");
        _dest = Ui.Combo(new List<(string, string)> { ("", L.T(_window ? "My own settings (below)" : "My own settings")) }.Concat(destinations.Select(m => (m.Id, m.DisplayName))),
            match?.Id ?? "", id =>
            {
                if (_filling) return;
                if (destinations.FirstOrDefault(m => m.Id == id) is not { } m) { _destHelp!.Text = ""; return; }
                Choose(m);
            });
        var delete = Ui.Button(L.T("Delete preset"), DeletePresetAsync);
        delete.IsVisible = _preset is not null;
        Children.Add(Ui.Field("Where is it going?", new StackPanel
        {
            Spacing = 4, Children = { _dest, _destHelp, Ui.Row(8, Ui.Button(L.T("Save as preset") + "…", SavePresetAsync), delete) },
        }));
        if (_window) return;
        // The window has these in its footer.
        var add = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var b in AddButtons()) add.Children.Add(b);
        Children.Add(Ui.Field("Add music", add, L.T("Or drop albums, folders and whole discographies on the window: each album becomes one job.")));
    }

    private void Choose(MusicDestination d)
    {
        _s = d.Apply(_s);
        _preset = d.Own ? d : null;
        Dispatcher.UIThread.Post(Rebuild);
        Picked?.Invoke(d);
    }

    /// <summary>After a change by hand: the destination the settings still are, or "my own settings".</summary>
    private void ShowDestination()
    {
        if (_dest is null) return;
        var all = _vm.MusicDestinations;
        var match = MusicPresets.Match(all, _s);
        _filling = true;
        try { _dest.SelectedIndex = match is null ? 0 : all.ToList().FindIndex(d => d.Id == match.Id) + 1; }
        finally { _filling = false; }
        _destHelp!.Text = match?.DisplayDescription ?? "";
    }

    private async Task SavePresetAsync()
    {
        if (Owner is not { } owner || await Ui.PromptAsync(owner, L.T("Save as preset"), L.T("Preset name"), _preset?.Name ?? "") is not { Length: > 0 } name) return;
        try { Choose(_vm.SaveMusicPreset(name, _s).ToDestination()); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { await TextWindow.ShowAsync(owner, L.T("Error"), ex.Message); }
    }

    private async Task DeletePresetAsync()
    {
        if (_preset is not { } p || Owner is not { } owner) return;
        if (MusicPresets.InUse(p.Id, _vm.Queue.Settings.SubsonicRules, _vm.Queue.Settings.Arr) is { } why) { await TextWindow.ShowAsync(owner, L.T("Delete preset"), why); return; }
        if (!await Ui.ConfirmAsync(owner, L.T("Delete preset"), L.T("Delete the preset \"{0}\"?", p.Name))) return;
        _vm.DeleteMusicPreset(p.Id);
        _preset = null;
        Rebuild();
        Changed?.Invoke(_s);   // what the settings are compared with is another thing now
    }

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    /// <summary>Tags, Subsonic (when there is a library), files, folder.</summary>
    public IReadOnlyList<Button> AddButtons()
    {
        var folder = Ui.Button(L.T("Add music folder…"), async () =>
        {
            if (Owner is not { } o) return;
            var r = await o.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Add music folder…"), AllowMultiple = true });
            await AddAsync(o, r.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        }, primary: true);
        var files = Ui.Button(L.T("Add music files…"), async () =>
        {
            if (Owner is not { } o) return;
            var r = await o.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Add music files…"), AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(L.T("Music")) { Patterns = [.. MusicFormats.InputExtensions.Select(e => "*" + e), "*.cue", "*.iso"] }],
            });
            await AddAsync(o, r.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        });
        // the Subsonic libraries of Settings, or those of the account on the KnA server (client mode): albums and
        // playlists converted with these settings
        var subsonic = Ui.Button(L.T("From a Subsonic library…"), SubsonicAsync);
        subsonic.IsVisible = _vm.Remote is not null || _vm.Queue.Settings.Subsonic.Count > 0;
        // the Autotagger: an album's tags looked up on MusicBrainz and fixed (files of this computer)
        var tagger = Ui.Button(L.T("Fix the tags…"), async () =>
        {
            if (Owner is not { } o) return;
            if (_vm.Remote is not null)
            {
                await TextWindow.ShowAsync(o, L.T("Fix the tags"), L.T("Connected to a KnA server: open the server's web page to fix the tags of albums on the server; albums of this computer can be fixed when the app is not connected."));
                return;
            }
            await new TaggerWindow(_vm.Queue) { Icon = o.Icon }.ShowDialog(o);
        });
        return _window ? [tagger, subsonic, files, folder] : [folder, files, subsonic, tagger];
    }

    private async Task AddAsync(Window owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (_vm.AddMusic(paths, _s) == 0) { await TextWindow.ShowAsync(owner, L.T("Music"), L.T("No music files found")); return; }
        Added?.Invoke();
    }

    private async Task SubsonicAsync()
    {
        if (Owner is not { } owner) return;
        ISubsonicSource source;
        if (_vm.Remote is { } remote)
        {
            try { source = await ServerSubsonicSource.OpenAsync(remote, _vm.Queue.Settings.OutputDirectory); }
            catch (Exception ex) when (ISubsonicSource.Explain(ex) is { } why) { await TextWindow.ShowAsync(owner, L.T("Subsonic library"), why); return; }
            if (source.Accounts.Count == 0)
            {
                await TextWindow.ShowAsync(owner, L.T("Subsonic library"), L.T("Your account on the KnA server has no Subsonic library yet: add it on the server's web page (it keeps the password), then convert from it here."));
                return;
            }
        }
        else source = new LocalSubsonicSource(_vm.Queue);
        var browser = new SubsonicBrowserWindow(source, _s) { Icon = owner.Icon };
        await browser.ShowDialog(owner);
        if (browser.Queued) Added?.Invoke();
    }

    // ------------------------------------------------------------------ the settings

    private void FormatBlock()
    {
        // A new format starts from its own usual bitrate: 192 kbps are not the same thing for MP3 and Opus.
        var f = _s.Format;
        var now = _s.Effective;   // a limit another format left behind is not shown as if it counted
        bool copy = f == MusicFormat.Copy, lossless = MusicFormats.Of(f).Lossless && !copy;
        Add(Pick("Format", MusicFormats.All.Select(x => (x.Format, x.Format == MusicFormat.Copy ? L.T("Copy") : x.Name)), f, v => Set(_s with { Format = v, Kbps = 0 }, true), MusicFormats.Describe(f)),
            Quality());
        var rates = MusicFormats.RateLimits(f);
        var rate = rates.Count == 0 ? null : Ui.Field(_window ? "Highest sample rate" : "Sample rate up to", Ui.Combo(rates.Select(r => (r, r == 44100 ? L.T("44.1 kHz (CD)") : $"{r / 1000.0:0.#} kHz")).Prepend((0, L.T("As the source"))),
            now.MaxSampleRate, v => Set(_s with { MaxSampleRate = v })));
        var bits = !lossless ? null : Ui.Field(_window ? "Highest bit depth" : "Bit depth up to", Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (24, "24-bit"), (16, L.T("16-bit (CD)")) }, _s.MaxBitDepth,
            v => Set(_s with { MaxBitDepth = v })));
        if (rate is not null && bits is not null) Children.Add(Ui.Columns(rate, bits));   // menus side by side: as buttons the tab would scroll
        else Add(rate, bits);
        if (!copy) Add(Pick("Channels", new (int, string)[] { (0, L.T("As the source")), (2, L.T("Stereo")), (1, L.T("Mono")) }, _s.Channels, v => Set(_s with { Channels = v }, true)), null);
        if (lossless) Add(Ui.Check(L.T("Check lossless outputs sample by sample"), _s.Verify, v => Set(_s with { Verify = v })));
    }

    private Control? Quality()
    {
        switch (_s.Format)
        {
            case MusicFormat.Flac:
                return Ui.Field("FLAC compression level", Ui.Number(_s.FlacLevel, 0, 12, 1, v => Set(_s with { FlacLevel = (int)v }), "0"),
                    L.T("Higher = smaller files, slower; the sound is the same at every level."));
            case MusicFormat.Mp3:
                var mode = Ui.Combo(Enumerable.Range(0, 10).Select(v => ((int?)v, v == 0 ? L.T("VBR V0 (best)") : "VBR V" + v)).Append(((int?)null, L.T("Constant bitrate (CBR)"))),
                    _s.Mp3Vbr, v => Set(_s with { Mp3Vbr = v }, true));
                var p = new StackPanel { Spacing = 12, Children = { Ui.Field("MP3 quality", mode, _s.Mp3Vbr is null ? null : L.T("V0 is the best and the largest, V9 the smallest.")) } };
                if (_s.Mp3Vbr is null)
                {
                    int now = _s.Effective.Kbps;
                    var rates = Mp3Rates.Contains(now) ? Mp3Rates : [now, .. Mp3Rates];
                    p.Children.Add(Pick("Bitrate (kbps, stereo)", rates.Select(k => (k, k.ToString())), now, v => Set(_s with { Kbps = v }, true)));
                }
                return p;
            case MusicFormat.Opus: return Kbps(160);
            case MusicFormat.Aac: return Kbps(256);
            case MusicFormat.Vorbis:
                return Ui.Field("Vorbis quality (0–10)", Ui.Number(_s.VorbisQuality, 0, 10, 0.5, v => Set(_s with { VorbisQuality = v })));
            default: return null;
        }
    }

    private Control Kbps(int fallback)
    {
        var box = Ui.Text(_s.Kbps > 0 ? _s.Kbps.ToString() : "", v => Set(_s with { Kbps = int.TryParse(v, out var k) && k > 0 ? Math.Clamp(k, 32, 512) : 0 }),
            fallback.ToString());
        return Ui.Field("Bitrate (kbps, stereo)", box, L.T("Empty = KnA's default ({0} kbps); more channels get more.", fallback));
    }

    private void SoundBlock()
    {
        bool copy = _s.Format == MusicFormat.Copy;
        var normalize = copy ? null : Ui.Field("Normalise the volume", Ui.Combo(new (MusicNormalize, string)[]
        {
            (MusicNormalize.Off, L.T("No: the audio stays as it is")), (MusicNormalize.Track, L.T("Every track to the same loudness")),
            (MusicNormalize.Album, L.T("Every album to the same loudness (keeps the differences between its tracks)")),
        }, _s.Normalize, v => Set(_s with { Normalize = v }, true)));
        var target = copy || _s.Normalize == MusicNormalize.Off ? null : Ui.Field("Target loudness", Ui.Combo(new (double, string)[]
        {
            (-14, L.T("−14 LUFS (Spotify, YouTube)")), (-16, L.T("−16 LUFS (Apple Music)")), (-18, L.T("−18 LUFS (ReplayGain)")), (-23, L.T("−23 LUFS (EBU R128)")),
        }, _s.TargetLufs, v => Set(_s with { TargetLufs = v })));
        Add(normalize, target);
        Add(Ui.Field("Volume tags (ReplayGain)", Ui.Combo(new (MusicGain, string)[]
        {
            (MusicGain.Keep, L.T("Keep the source's tags")), (MusicGain.Compute, L.T("Compute ReplayGain (track and album)")), (MusicGain.Remove, L.T("Remove them")),
        }, _s.ReplayGain, v => Set(_s with { ReplayGain = v }))), null);
        Add(Pick("SACD discs", new (SacdArea, string)[] { (SacdArea.Stereo, L.T("Stereo area")), (SacdArea.Multichannel, L.T("Multichannel area (5.1)")) },
                _s.SacdArea, v => Set(_s with { SacdArea = v }, true), L.T("Which area is converted; a disc without it gives the other one.")),
            copy ? null : Ui.Field("DSD (SACD, DSF, DFF) as PCM", Ui.Combo(new (int, string)[] { (88200, L.T("88.2 kHz (recommended)")), (176400, L.T("176.4 kHz (the whole band up to 50 kHz)")) },
                _s.DsdRate, v => Set(_s with { DsdRate = v })), L.T("24-bit, its level unchanged. With Copy DSD stays DSD (.dsf).")));
        // foobar2000's DSP (slice 7.F3b): shown when foo_kna answers, or when these settings already ask for it
        var hint = Ui.Muted(L.T("“playback” = the chain foobar2000 plays with; or the name of one of your DSP presets. Every track is then decoded by foobar2000."));
        var dsp = Ui.Field("foobar2000 DSP on the way", new StackPanel
        {
            Spacing = 4, Children = { Ui.Text(_s.Foobar2000Dsp, v => Set(_s with { Foobar2000Dsp = string.IsNullOrWhiteSpace(v) ? null : v.Trim() }), L.T("None")), hint },
        });
        dsp.IsVisible = _s.Foobar2000Dsp is { Length: > 0 };
        Children.Add(dsp);
        _ = Task.Run(async () =>
        {
            var hello = await new Foobar2000Companion(AppEnv.Get("FOOBAR2000_PIPE")).HelloAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
            if (hello is null) return;
            Dispatcher.UIThread.Post(() =>
            {
                dsp.IsVisible = true;
                hint.Text += " " + L.T("Presets: {0}", hello.DspPresets.Count > 0 ? string.Join(", ", hello.DspPresets) : L.T("none"));
            });
        });
    }

    private void TagsBlock()
    {
        var cover = Ui.Field("Cover art", Ui.Combo(new (MusicCover, string)[]
        {
            (MusicCover.Auto, L.T("Embedded, or the folder's picture")), (MusicCover.Embedded, L.T("Only the embedded one")), (MusicCover.None, L.T("None")),
        }, _s.Cover, v => Set(_s with { Cover = v }, true)));
        var size = _s.Cover == MusicCover.None ? null : Pick("Largest cover size", new (int, string)[] { (0, L.T("As it is")), (1000, "1000 px"), (500, L.T("500 px (car stereos)")) },
            _s.CoverMaxSize, v => Set(_s with { CoverMaxSize = v }, true));
        Add(cover, size);
        if (!_window) Children.Add(Ui.Muted(L.T("The source's tags are always carried over.")));
        Children.Add(Ui.Check(L.T("Fix the tags from MusicBrainz when the match is sure"), _s.AutoTag, v => Set(_s with { AutoTag = v })));
    }

    private void FoldersBlock()
    {
        var template = Ui.Text(_s.NameTemplate, v => Set(_s with { NameTemplate = string.IsNullOrWhiteSpace(v) ? null : v.Trim() }), L.T("Keep the source's folders and names"), mono: true);
        var pick = Ui.Combo(Templates.Select(t => (t, t.Length == 0 ? L.T("Keep the source's folders and names") : t)),
            Templates.Contains(_s.NameTemplate ?? "") ? _s.NameTemplate ?? "" : "", v => template.Text = v);
        Control names = new StackPanel { Spacing = 6, Children = { pick, template } };
        if (_window)
        {
            ((StackPanel)names).Children.Clear();
            pick.Width = 220;
            names = Beside(template, pick);
        }
        Children.Add(Ui.Field("Names and folders", names,
            L.T("Placeholders: {albumartist} · {artist} · {album} · {year} · {disc} (e.g. “2-”, only for albums with several discs) · {track} · {title} · {genre}. Names are made safe for FAT32 / exFAT sticks.")));
        var output = Ui.Text(_s.OutputFolder, v => Set(_s with { OutputFolder = string.IsNullOrWhiteSpace(v) ? null : v.Trim() }),
            _vm.Queue.Settings.OutputDirectory is { Length: > 0 } common ? common : L.T("Next to the album, as “Album [FLAC]”"), mono: true);
        var change = Ui.Button(L.T("Change…"), async () =>
        {
            if (Owner is not { } o) return;
            var r = await o.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Output folder") });
            if (r.FirstOrDefault()?.TryGetLocalPath() is { } p) output.Text = p;
        });
        Children.Add(Ui.Field("Output folder", Beside(output, change)));
        Children.Add(Ui.Check(L.T("Replace files that are already there"), _s.Overwrite, v => Set(_s with { Overwrite = v })));

        static DockPanel Beside(Control wide, Control right)
        {
            DockPanel.SetDock(right, Dock.Right);
            right.Margin = new Thickness(8, 0, 0, 0);
            return new DockPanel { Children = { right, wide } };
        }
    }
}
