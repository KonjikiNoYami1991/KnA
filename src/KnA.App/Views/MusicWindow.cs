using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Views;

/// <summary>
/// The audio converter's settings (same fields as the web dialog): of the selected albums, or of new music. Saves them
/// as the default, applies them to the selected albums, or adds music (an album, a folder, a whole discography).
/// </summary>
public sealed class MusicWindow : Window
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

    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<QueueJob> _targets;
    private MusicSettings _s;
    private ContentControl _quality = new();
    private TextBlock _formatHelp = Ui.Muted("");
    private ComboBox _rate = null!, _bits = null!, _channels = null!, _target = null!, _coverSize = null!, _dsd = null!;
    private Control? _targetField;
    /// <summary>The saved preset last chosen: its name is proposed when saving, also after a field changed.</summary>
    private MusicDestination? _preset;
    private Button _deletePreset = null!;
    private CheckBox _verify = null!;
    private TextBox _template = null!, _out = null!;

    public MusicWindow(MainViewModel vm, IReadOnlyList<QueueJob> targets)
    {
        _vm = vm;
        _targets = targets.Where(j => j.IsMusic).ToList();
        _s = _targets.FirstOrDefault()?.Music!.Settings ?? vm.Queue.Settings.Music;
        Title = L.T("Music");
        Width = 720; Height = 700; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Build();
    }

    private async Task SavePresetAsync()
    {
        if (await Ui.PromptAsync(this, L.T("Save as preset"), L.T("Preset name"), _preset?.Name ?? "") is not { Length: > 0 } name) return;
        try { _vm.SaveMusicPreset(name, _s); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { await TextWindow.ShowAsync(this, L.T("Error"), ex.Message); return; }
        Build();
    }

    private async Task DeletePresetAsync()
    {
        if (_preset is not { } p) return;
        if (MusicPresets.InUse(p.Id, _vm.Queue.Settings.SubsonicRules, _vm.Queue.Settings.Arr) is { } why) { await TextWindow.ShowAsync(this, L.T("Delete preset"), why); return; }
        if (!await Ui.ConfirmAsync(this, L.T("Delete preset"), L.T("Delete the preset \"{0}\"?", p.Name))) return;
        _vm.DeleteMusicPreset(p.Id);
        _preset = null;
        Build();
    }

    /// <summary>The window's fields, from the current settings (again when a destination fills them in).</summary>
    private void Build()
    {
        var vm = _vm;
        _quality = new ContentControl();
        _formatHelp = Ui.Muted("");

        var format = Ui.Combo(MusicFormats.All.Select(f => (f.Format, f.Format == MusicFormat.Copy ? L.T("Copy") : f.Name)), _s.Format,
            v => { _s = _s with { Format = v }; ShowFields(); });
        _rate = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (192000, "192 kHz"), (96000, "96 kHz"), (48000, "48 kHz"), (44100, L.T("44.1 kHz (CD)")) },
            _s.MaxSampleRate, v => _s = _s with { MaxSampleRate = v });
        _bits = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (24, "24-bit"), (16, L.T("16-bit (CD)")) }, _s.MaxBitDepth,
            v => _s = _s with { MaxBitDepth = v });
        _channels = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (2, L.T("Stereo")), (1, L.T("Mono")) }, _s.Channels,
            v => _s = _s with { Channels = v });
        var sacd = Ui.Combo(new (SacdArea, string)[] { (SacdArea.Stereo, L.T("Stereo area")), (SacdArea.Multichannel, L.T("Multichannel area (5.1)")) },
            _s.SacdArea, v => _s = _s with { SacdArea = v });
        _dsd = Ui.Combo(new (int, string)[] { (88200, L.T("88.2 kHz (recommended)")), (176400, L.T("176.4 kHz (the whole band up to 50 kHz)")) },
            _s.DsdRate, v => _s = _s with { DsdRate = v });
        _coverSize = Ui.Combo(new (int, string)[] { (0, L.T("As it is")), (1000, "1000 px"), (500, L.T("500 px (car stereos)")) },
            _s.CoverMaxSize, v => _s = _s with { CoverMaxSize = v });
        var cover = Ui.Combo(new (MusicCover, string)[]
        {
            (MusicCover.Auto, L.T("Embedded, or the folder's picture")), (MusicCover.Embedded, L.T("Only the embedded one")), (MusicCover.None, L.T("None")),
        }, _s.Cover, v => _s = _s with { Cover = v });
        var gain = Ui.Combo(new (MusicGain, string)[]
        {
            (MusicGain.Keep, L.T("Keep the source's tags")), (MusicGain.Compute, L.T("Compute ReplayGain (track and album)")),
            (MusicGain.Remove, L.T("Remove them")),
        }, _s.ReplayGain, v => _s = _s with { ReplayGain = v });
        var normalize = Ui.Combo(new (MusicNormalize, string)[]
        {
            (MusicNormalize.Off, L.T("No: the audio stays as it is")), (MusicNormalize.Track, L.T("Every track to the same loudness")),
            (MusicNormalize.Album, L.T("Every album to the same loudness (keeps the differences between its tracks)")),
        }, _s.Normalize, v => { _s = _s with { Normalize = v }; ShowFields(); });
        _target = Ui.Combo(new (double, string)[]
        {
            (-14, L.T("−14 LUFS (Spotify, YouTube)")), (-16, L.T("−16 LUFS (Apple Music)")), (-18, L.T("−18 LUFS (ReplayGain)")), (-23, L.T("−23 LUFS (EBU R128)")),
        }, _s.TargetLufs, v => _s = _s with { TargetLufs = v });
        _targetField = Ui.Field("Target loudness", _target);
        _template = Ui.Text(_s.NameTemplate, v => _s = _s with { NameTemplate = string.IsNullOrWhiteSpace(v) ? null : v.Trim() },
            L.T("Keep the source's folders and names"), mono: true);
        var pick = Ui.Combo(Templates.Select(t => (t, t.Length == 0 ? L.T("Keep the source's folders and names") : t)),
            Templates.Contains(_s.NameTemplate ?? "") ? _s.NameTemplate ?? "" : "", v => _template.Text = v);
        pick.Width = 220;
        _out = Ui.Text(_s.OutputFolder, v => _s = _s with { OutputFolder = string.IsNullOrWhiteSpace(v) ? null : v.Trim() },
            L.T("Next to the album, as “Album [FLAC]”"), mono: true);
        var change = Ui.Button(L.T("Change…"), async () =>
        {
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Output folder") });
            if (r.FirstOrDefault()?.TryGetLocalPath() is { } p) _out.Text = p;
        });
        _verify = Ui.Check(L.T("Check lossless outputs sample by sample"), _s.Verify, v => _s = _s with { Verify = v });
        var overwrite = Ui.Check(L.T("Replace files that are already there"), _s.Overwrite, v => _s = _s with { Overwrite = v });
        var autoTag = Ui.Check(L.T("Fix the tags from MusicBrainz when the match is sure"), _s.AutoTag, v => _s = _s with { AutoTag = v });

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Ui.Muted(L.T("Drop an album, a folder or a whole discography: each album becomes one job, its tracks converted side by side. Tags and covers are carried over; KnA resamples, adds dither or mixes down only when the format needs it.")));
        if (vm.Remote is not null)
            body.Children.Add(Ui.Note(L.T("Albums of this computer are uploaded to the server (or converted where they are, in a folder the server shares) and come back into the output folder.")));
        // A destination fills in every setting below (the output folder and "replace" stay); "my own settings" keeps them.
        var destinations = vm.MusicDestinations;
        var match = MusicPresets.Match(destinations, _s);
        var destHelp = Ui.Muted(match?.DisplayDescription ?? "");
        _preset = destinations.FirstOrDefault(d => d.Own && d.Id == (match ?? _preset)?.Id);
        _deletePreset = Ui.Button(L.T("Delete preset"), DeletePresetAsync);
        _deletePreset.IsVisible = _preset is not null;
        var dest = Ui.Combo(new List<(string, string)> { ("", L.T("My own settings (below)")) }
                .Concat(destinations.Select(m => (m.Id, m.DisplayName))),
            match?.Id ?? "", id =>
            {
                if (destinations.FirstOrDefault(m => m.Id == id) is not { } m) { destHelp.Text = ""; return; }
                _s = m.Apply(_s);
                _preset = m.Own ? m : null;
                destHelp.Text = m.DisplayDescription;
                Dispatcher.UIThread.Post(Build);
            });
        body.Children.Add(Ui.Field("Where is it going?", new StackPanel
        {
            Spacing = 4,
            Children = { dest, destHelp, Ui.Row(8, Ui.Button(L.T("Save as preset") + "…", SavePresetAsync), _deletePreset) },
        }));
        var formatField = new StackPanel { Spacing = 4, Children = { Ui.Label("Format"), format, _formatHelp } };
        body.Children.Add(Ui.Columns(formatField, _quality));
        body.Children.Add(Ui.Columns(Ui.Field("Highest sample rate", _rate), Ui.Field("Highest bit depth", _bits)));
        body.Children.Add(Ui.Columns(Ui.Field("Channels", _channels), Ui.Field("Cover art", cover)));
        body.Children.Add(Ui.Columns(Ui.Field("Largest cover size", _coverSize),
            Ui.Field("SACD discs", sacd, L.T("Which area is converted; a disc without it gives the other one."))));
        body.Children.Add(Ui.Columns(Ui.Field("DSD (SACD, DSF, DFF) as PCM", _dsd,
            L.T("24-bit, its level unchanged. With Copy DSD stays DSD (.dsf).")), new Control()));
        body.Children.Add(Ui.Columns(Ui.Field("Volume tags (ReplayGain)", gain), Ui.Field("Normalise the volume", normalize)));
        body.Children.Add(_targetField);
        var tplRow = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        pick.Margin = new Thickness(8, 0, 0, 0);
        tplRow.Children.Add(pick);
        tplRow.Children.Add(_template);
        body.Children.Add(Ui.Field("Names and folders", tplRow,
            L.T("Placeholders: {albumartist} · {artist} · {album} · {year} · {disc} (e.g. “2-”, only for albums with several discs) · {track} · {title} · {genre}. Names are made safe for FAT32 / exFAT sticks.")));
        var outRow = new DockPanel();
        DockPanel.SetDock(change, Dock.Right);
        change.Margin = new Thickness(8, 0, 0, 0);
        outRow.Children.Add(change);
        outRow.Children.Add(_out);
        body.Children.Add(Ui.Field("Output folder", outRow));
        body.Children.Add(_verify);
        body.Children.Add(overwrite);
        body.Children.Add(autoTag);
        // foobar2000's DSP (slice 7.F3b): shown when foo_kna answers, or when these settings already ask for it
        var dspBox = Ui.Text(_s.Foobar2000Dsp, v => _s = _s with { Foobar2000Dsp = string.IsNullOrWhiteSpace(v) ? null : v.Trim() }, L.T("None"));
        var dspHint = Ui.Muted(L.T("“playback” = the chain foobar2000 plays with; or the name of one of your DSP presets. Every track is then decoded by foobar2000."));
        var dspField = Ui.Field("foobar2000 DSP on the way", new StackPanel { Spacing = 4, Children = { dspBox, dspHint } });
        dspField.IsVisible = _s.Foobar2000Dsp is { Length: > 0 };
        body.Children.Add(dspField);
        _ = Task.Run(async () =>
        {
            var hello = await new Foobar2000Companion(AppEnv.Get("FOOBAR2000_PIPE")).HelloAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
            if (hello is null) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                dspField.IsVisible = true;
                dspHint.Text += " " + L.T("Presets: {0}", hello.DspPresets.Count > 0 ? string.Join(", ", hello.DspPresets) : L.T("none"));
            });
        });

        var target = Ui.Muted(_targets.Count > 0 ? L.T("{0} album(s) selected", _targets.Count) : L.T("for new music"));
        target.VerticalAlignment = VerticalAlignment.Center;
        var save = Ui.Button(L.T("Save as default"), () =>
        {
            _vm.Queue.Settings.Music = _s;
            _vm.Queue.SaveSettings();
            Close();
        });
        var apply = Ui.Button(_targets.Count > 0 ? L.T("Apply to {0} selected", _targets.Count) : L.T("Apply to selected"), () =>
        {
            _vm.UpdateMusic(_targets.Select(j => j.Id), _s);
            Close();
        });
        apply.IsEnabled = _targets.Count > 0;
        var addFolder = Ui.Button(L.T("Add music folder…"), async () =>
        {
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Add music folder…"), AllowMultiple = true });
            await AddAsync(r.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        }, primary: true);
        var addFiles = Ui.Button(L.T("Add music files…"), async () =>
        {
            var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Add music files…"), AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(L.T("Music")) { Patterns = [.. MusicFormats.InputExtensions.Select(e => "*" + e), "*.cue", "*.iso"] }],
            });
            await AddAsync(r.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        });
        // the Subsonic libraries of Settings, or those of the account on the KnA server (client mode): albums and
        // playlists converted with these settings
        var subsonic = Ui.Button(L.T("From a Subsonic library…"), async () =>
        {
            ISubsonicSource source;
            if (_vm.Remote is { } remote)
            {
                try { source = await ServerSubsonicSource.OpenAsync(remote, _vm.Queue.Settings.OutputDirectory); }
                catch (Exception ex) when (ISubsonicSource.Explain(ex) is { } why) { await TextWindow.ShowAsync(this, L.T("Subsonic library"), why); return; }
                if (source.Accounts.Count == 0)
                {
                    await TextWindow.ShowAsync(this, L.T("Subsonic library"), L.T("Your account on the KnA server has no Subsonic library yet: add it on the server's web page (it keeps the password), then convert from it here."));
                    return;
                }
            }
            else source = new LocalSubsonicSource(_vm.Queue);
            var browser = new SubsonicBrowserWindow(source, _s) { Icon = Icon };
            await browser.ShowDialog(this);
            if (browser.Queued) Close();
        });
        subsonic.IsVisible = vm.Remote is not null || vm.Queue.Settings.Subsonic.Count > 0;
        // the Autotagger: an album's tags looked up on MusicBrainz and fixed (files of this computer)
        var tagger = Ui.Button(L.T("Fix the tags…"), async () =>
        {
            if (_vm.Remote is not null)
            {
                await TextWindow.ShowAsync(this, L.T("Fix the tags"), L.T("Connected to a KnA server: open the server's web page to fix the tags of albums on the server; albums of this computer can be fixed when the app is not connected."));
                return;
            }
            await new TaggerWindow(vm.Queue) { Icon = Icon }.ShowDialog(this);
        });
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = Ui.Row(8, save, apply, tagger, subsonic, addFiles, addFolder);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(target);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = body });
        Content = root;
        ShowFields();
    }

    private async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        int albums = _vm.AddMusic(paths, _s);
        if (albums == 0) { await TextWindow.ShowAsync(this, L.T("Music"), L.T("No music files found")); return; }
        Close();
    }

    /// <summary>Only the fields the chosen format uses.</summary>
    private void ShowFields()
    {
        var f = _s.Format;
        _formatHelp.Text = MusicFormats.Describe(f);
        bool lossless = MusicFormats.Of(f).Lossless && f != MusicFormat.Copy;
        _bits.IsEnabled = lossless;
        _rate.IsEnabled = _channels.IsEnabled = _dsd.IsEnabled = f != MusicFormat.Copy;
        _verify.IsVisible = lossless;
        if (_targetField is not null) _targetField.IsVisible = _s.Normalize != MusicNormalize.Off && f != MusicFormat.Copy;
        Control? q = null;
        switch (f)
        {
            case MusicFormat.Flac:
                q = Ui.Field("FLAC compression level", Ui.Number(_s.FlacLevel, 0, 12, 1, v => _s = _s with { FlacLevel = (int)v }, "0"),
                    L.T("Higher = smaller files, slower; the sound is the same at every level."));
                break;
            case MusicFormat.Mp3:
                var mode = Ui.Combo(Enumerable.Range(0, 6).Select(v => ((int?)v, v == 0 ? L.T("VBR V0 (best)") : "VBR V" + v))
                    .Append(((int?)null, L.T("Constant bitrate (CBR)"))), _s.Mp3Vbr, v => { _s = _s with { Mp3Vbr = v }; ShowFields(); });
                var p = new StackPanel { Spacing = 10, Children = { Ui.Field("MP3 quality", mode) } };
                if (_s.Mp3Vbr is null) p.Children.Add(Kbps(320));
                q = p;
                break;
            case MusicFormat.Opus: q = Kbps(160); break;
            case MusicFormat.Aac: q = Kbps(256); break;
            case MusicFormat.Vorbis:
                q = Ui.Field("Vorbis quality (0–10)", Ui.Number(_s.VorbisQuality, 0, 10, 0.5, v => _s = _s with { VorbisQuality = v }));
                break;
        }
        _quality.Content = q;
    }

    private Control Kbps(int fallback)
    {
        var box = Ui.Text(_s.Kbps > 0 ? _s.Kbps.ToString() : "", v => _s = _s with { Kbps = int.TryParse(v, out var k) && k > 0 ? Math.Clamp(k, 32, 512) : 0 },
            fallback.ToString());
        return Ui.Field("Bitrate (kbps, stereo)", box, L.T("Empty = KnA's default ({0} kbps); more channels get more.", fallback));
    }
}
