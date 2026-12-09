using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;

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
        "{artist} - {title}",
    ];

    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<QueueJob> _targets;
    private MusicSettings _s;
    private readonly ContentControl _quality = new();
    private readonly TextBlock _formatHelp = Ui.Muted("");
    private readonly ComboBox _rate, _bits, _channels, _target;
    private readonly Control _targetField;
    private readonly CheckBox _verify;
    private readonly TextBox _template, _out;

    public MusicWindow(MainViewModel vm, IReadOnlyList<QueueJob> targets)
    {
        _vm = vm;
        _targets = targets.Where(j => j.IsMusic).ToList();
        _s = _targets.FirstOrDefault()?.Music!.Settings ?? vm.Queue.Settings.Music;
        Title = L.T("Music");
        Width = 720; Height = 700; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var format = Ui.Combo(MusicFormats.All.Select(f => (f.Format, f.Format == MusicFormat.Copy ? L.T("Copy") : f.Name)), _s.Format,
            v => { _s = _s with { Format = v }; ShowFields(); });
        _rate = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (192000, "192 kHz"), (96000, "96 kHz"), (48000, "48 kHz"), (44100, L.T("44.1 kHz (CD)")) },
            _s.MaxSampleRate, v => _s = _s with { MaxSampleRate = v });
        _bits = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (24, "24-bit"), (16, L.T("16-bit (CD)")) }, _s.MaxBitDepth,
            v => _s = _s with { MaxBitDepth = v });
        _channels = Ui.Combo(new (int, string)[] { (0, L.T("As the source")), (2, L.T("Stereo")), (1, L.T("Mono")) }, _s.Channels,
            v => _s = _s with { Channels = v });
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

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Ui.Muted(L.T("Drop an album, a folder or a whole discography: each album becomes one job, its tracks converted side by side. Tags and covers are carried over; KnA resamples, adds dither or mixes down only when the format needs it.")));
        if (vm.Remote is not null)
            body.Children.Add(Ui.Note(L.T("Albums of this computer are uploaded to the server (or converted where they are, in a folder the server shares) and come back into the output folder.")));
        var formatField = new StackPanel { Spacing = 4, Children = { Ui.Label("Format"), format, _formatHelp } };
        body.Children.Add(Ui.Columns(formatField, _quality));
        body.Children.Add(Ui.Columns(Ui.Field("Highest sample rate", _rate), Ui.Field("Highest bit depth", _bits)));
        body.Children.Add(Ui.Columns(Ui.Field("Channels", _channels), Ui.Field("Cover art", cover)));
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
                FileTypeFilter = [new FilePickerFileType(L.T("Music")) { Patterns = [.. MusicFormats.InputExtensions.Select(e => "*" + e), "*.cue"] }],
            });
            await AddAsync(r.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        });
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = Ui.Row(8, save, apply, addFiles, addFolder);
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
        _rate.IsEnabled = _channels.IsEnabled = f != MusicFormat.Copy;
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
