using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>The audio converter in the desktop app: albums in the queue with their tracks, the Music window.</summary>
public class MusicUiTests
{
    private static async Task Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var dir = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task A_dropped_album_is_one_job_with_its_tracks_and_the_music_window_edits_it()
    {
        var root = Directory.CreateTempSubdirectory("kna-music-ui-").FullName;
        var album = Path.Combine(root, "Artist - Album");
        foreach (var f in new[] { "CD1/01 Intro.flac", "CD1/02 Song.flac", "CD2/01 Outro.flac" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(album, f))!);
            File.WriteAllBytes(Path.Combine(album, f), [1, 2, 3]);
        }
        var queue = new QueueService(new SettingsStore(Path.Combine(root, "data")), restoreQueue: false);
        var vm = new MainViewModel(queue) { IsPro = true };
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        await Pump(300);

        await vm.DropAsync([album]);
        await Pump(500);
        var job = Assert.Single(vm.Jobs);
        Assert.True(job.IsMusic);
        Assert.False(job.ProVideo);                       // no video editor for an album
        Assert.Equal(3, job.Tracks.Count);
        Assert.Contains(job.Chips, c => c.Text.StartsWith("♪ FLAC"));
        job.TracksOpen = true;
        await Pump(300);
        var names = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("CD1" + Path.DirectorySeparatorChar + "01 Intro.flac", names);
        Shot(w, "app-11-music-queue.png");

        var mw = new MusicWindow(vm, [job.Job]);
        mw.Show();
        await Pump(300);
        Assert.Contains(mw.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == L("FLAC compression level"));
        Shot(mw, "app-12-music-window.png");
        vm.UpdateMusic([job.Id], job.Job.Music!.Settings with { Format = MusicFormat.Mp3 });
        await Pump(300);
        Assert.Equal(MusicFormat.Mp3, job.Job.Music!.Settings.Format);
        Assert.Contains(job.Chips, c => c.Text.StartsWith("♪ MP3 V0"));
        mw.Close();
        w.Close();
        queue.Dispose();
    }

    [AvaloniaFact]
    public async Task A_destination_fills_in_the_music_window_and_the_quick_panel_sets_new_music()
    {
        var root = Directory.CreateTempSubdirectory("kna-music-dest-").FullName;
        var queue = new QueueService(new SettingsStore(Path.Combine(root, "data")), restoreQueue: false);
        var vm = new MainViewModel(queue) { IsPro = false };
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        await Pump(300);
        // Quick mode's side panel, music tab: "Music goes to" → car stereo.
        w.FindControl<Avalonia.Controls.Primitives.TabStrip>("SideTabs")!.SelectedIndex = 2;
        await Pump(100);
        var label = KnA.Core.Localization.L.T("Car stereo / USB stick");
        var quick = w.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Items.OfType<object>().Any(i => i.ToString()?.Contains(label) == true || (i as ComboBoxItem)?.Content?.ToString() == label));
        quick.SelectedIndex = 2;
        await Pump(200);
        Assert.Equal(MusicFormat.Mp3, queue.Settings.Music.Format);
        Assert.Equal(500, queue.Settings.Music.CoverMaxSize);

        // The Music window: the archive destination fills every field in.
        var mw = new MusicWindow(vm, []);
        mw.Show();
        await Pump(300);
        var dest = mw.GetVisualDescendants().OfType<ComboBox>().First();
        Assert.Equal(2, dest.SelectedIndex);                 // car stereo recognised
        dest.SelectedIndex = 3;                              // archive
        await Pump(300);
        Assert.Contains(mw.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == L("FLAC compression level"));
        Assert.Equal(3, mw.GetVisualDescendants().OfType<ComboBox>().First().SelectedIndex);
        Shot(mw, "app-13-music-destination.png");
        mw.Close();
        w.Close();
        queue.Dispose();
    }

    private static string L(string text) => KnA.Core.Localization.L.T(text).ToUpper(System.Globalization.CultureInfo.CurrentCulture);

    [AvaloniaFact]
    public async Task In_Pro_the_side_column_holds_the_music_settings_too()
    {
        var root = Directory.CreateTempSubdirectory("kna-music-pro-").FullName;
        foreach (var f in new[] { "Album/01 Song.flac", "film.mkv", "Other/01 Tune.flac" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, f))!);
            File.WriteAllBytes(Path.Combine(root, f), [1, 2, 3]);
        }
        var store = new SettingsStore(Path.Combine(root, "data"));
        store.Save(new AppSettings { Pro = true });   // the window opens at its first size, 1280x800
        using var queue = new QueueService(store, restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        vm.Dialogs = w;
        w.Show();
        KnA.App.App.ApplyTheme("Dark");
        await Pump(400);
        var strip = w.FindControl<Avalonia.Controls.Primitives.TabStrip>("SideTabs")!;
        var panel = w.FindControl<ContentControl>("QuickPanel")!;
        string[] Tabs() => [.. strip.Items.OfType<Avalonia.Controls.Primitives.TabStripItem>().Select(t => (string)t.Tag!)];
        string[] Dots() => [.. strip.Items.OfType<Avalonia.Controls.Primitives.TabStripItem>().Where(t => ((Panel)t.Content!).Children[1].IsVisible).Select(t => (string)t.Tag!)];
        string Foot() => string.Join("\n", w.FindControl<ContentControl>("SideSummary")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        async Task Show(string tab) { strip.SelectedItem = strip.Items.OfType<Avalonia.Controls.Primitives.TabStripItem>().First(t => (string?)t.Tag == tab); await Pump(120); }
        async Task Choose(object value)
        {
            var b = panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(b => Equals(b.Tag, value));
            ((Avalonia.Automation.Provider.IToggleProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b)).Toggle();
            await Pump(150);
        }
        async Task NothingScrolls(string when)
        {
            foreach (var tab in Tabs())
            {
                await Show(tab);
                var s = w.FindControl<ScrollViewer>("SideScroll")!;
                Shot(w, $"app-14-music-{when}-{tab}.png");
                Assert.True(s.Extent.Height <= s.Viewport.Height + 0.5, $"{when}, {tab}: {s.Extent.Height} in {s.Viewport.Height}");
            }
        }

        await vm.OpenMusicCommand.ExecuteAsync(null);   // the "Music" button: no window in Pro
        await Pump(200);
        Assert.Equal(["Preset", "Format", "Sound", "Tags", "Folders"], Tabs());
        Assert.Empty(Dots());
        Assert.Contains("FLAC 8", Foot());
        await NothingScrolls("defaults");

        // by hand: the format, its constant bitrate, the limits it has
        await Show("Format");
        await Choose(MusicFormat.Mp3);
        vm.FormMusic = vm.FormMusic with { Mp3Vbr = null };
        vm.ReloadForm();
        await Pump(150);
        await Choose(192);
        Assert.Equal((MusicFormat.Mp3, (int?)null, 192), (vm.FormMusic.Format, vm.FormMusic.Mp3Vbr, vm.FormMusic.Kbps));
        var offered = panel.GetVisualDescendants().OfType<ComboBox>().SelectMany(c => c.Items.OfType<ComboBoxItem>()).Select(i => i.Content?.ToString()).ToList();
        Assert.Contains("48 kHz", offered);
        Assert.DoesNotContain("96 kHz", offered);   // MP3 has neither that nor a bit depth
        Assert.DoesNotContain("24-bit", offered);
        Assert.Equal(["Format"], Dots());
        Assert.Contains("MP3 192k", Foot());
        Assert.Equal(MusicFormat.Flac, queue.Settings.Music.Format);   // the defaults change only when asked
        await NothingScrolls("mp3");

        // new albums take the column's settings, the video's stay theirs
        await vm.DropAsync([Path.Combine(root, "Album"), Path.Combine(root, "film.mkv")]);
        await Pump(400);
        var (album, film) = (vm.Jobs.Single(j => j.IsMusic), vm.Jobs.Single(j => j.IsVideo));
        Assert.Equal(192, album.Job.Music!.Settings.Kbps);
        var filmSettings = film.Job.Settings;

        // the column follows a selection of one kind; with both, each column is for its own
        film.IsSelected = true;
        await Pump(150);
        Assert.False(vm.MusicColumn);
        Assert.Contains("Quality", Tabs());
        film.IsSelected = false;
        vm.SelectAllCommand.Execute(null);
        vm.MusicColumn = true;
        await Pump(150);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Contains(KnA.Core.Localization.L.T("the selected videos ({0}) stay as they are", 1), vm.SettingsTarget);
        await Show("Format");
        await Choose(MusicFormat.Opus);
        Shot(w, "app-15-music-mixed.png");
        vm.ApplyToSelectedCommand.Execute(null);
        await Pump(150);
        Assert.Equal(MusicFormat.Opus, album.Job.Music!.Settings.Format);
        Assert.Same(filmSettings, film.Job.Settings);

        // a saved preset is the new starting point
        vm.ApplyMusicPreset(vm.SaveMusicPreset("Gym", vm.FormMusic).ToDestination());
        vm.ReloadForm();
        await Pump(150);
        Assert.Empty(Dots());
        await Choose(1);   // mono
        Assert.Equal(["Format"], Dots());
        Assert.Contains("“Gym”", Foot());
        vm.SaveDefaultsCommand.Execute(null);
        await Pump(150);
        Assert.Empty(Dots());
        Assert.Equal((MusicFormat.Opus, 1), (queue.Settings.Music.Format, queue.Settings.Music.Channels));
        w.Close();
    }

    [AvaloniaFact]
    public async Task What_is_lost_is_said_before_Start_on_the_album_and_above_the_queue()
    {
        var root = Directory.CreateTempSubdirectory("kna-music-advice-").FullName;
        var store = new SettingsStore(Path.Combine(root, "data"));
        store.Save(new AppSettings { Pro = true });
        using var queue = new QueueService(store, restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        vm.Dialogs = w;
        w.Show();
        KnA.App.App.ApplyTheme("Dark");
        await Pump(300);
        vm.MusicColumn = true;
        SubsonicSong Song(string album, int n, string suffix, int kbps) =>
            new($"{album}{n}", $"Song {n}", album, album, "Artist", n, 1, 2001, 200, 100, suffix, null, kbps, suffix == "flac" ? 16 : 0, 44100, 2, $"Artist/{album}/0{n} Song.{suffix}", null, false);
        var account = new SubsonicAccount { Id = "acc", Name = "Home" };
        MusicJob Album(string name, MusicSettings s, params (string, int)[] songs) => SubsonicImport.Songs(SubsonicImport.StagingRoot(queue.Store.DataDirectory), account,
            [.. songs.Select((x, i) => Song(name, i + 1, x.Item1, x.Item2))], s).Single();
        var mp3 = new MusicSettings { Format = MusicFormat.Mp3 };
        queue.AddSubsonic([Album("Studio", mp3, ("flac", 900)), Album("Old tape", mp3, ("mp3", 320), ("mp3", 320)), Album("Mixtape", mp3, ("flac", 900), ("mp3", 320)),
            Album("Radio", new MusicSettings(), ("mp3", 128))]);
        await Pump(400);
        string Advice() => vm.MusicAdvice is { } a ? a.Title + "\n" + string.Join("\n", a.Lines.Select(l => l.Text)) : "";
        JobViewModel Job(string name) => vm.Jobs.Single(j => j.FileName.EndsWith(name));
        Assert.Contains("Old tape, Mixtape (1/2)", Advice());
        Assert.Contains("Radio", Advice());
        Assert.DoesNotContain("Studio", Advice());
        Assert.Null(Job("Studio").Advice);
        Assert.Contains(MusicAdvice.Text(MusicLoss.Again), Job("Old tape").Advice);
        Assert.True(Job("Old tape").OffersCopy);
        Assert.False(Job("Mixtape").OffersCopy);     // its FLAC is to be converted
        Assert.Contains(w.FindControl<Border>("QueueAdvice")!.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Old tape") == true);

        // with the usual settings the tabs still do not scroll, notes and all
        var strip = w.FindControl<Avalonia.Controls.Primitives.TabStrip>("SideTabs")!;
        foreach (var tab in strip.Items.OfType<Avalonia.Controls.Primitives.TabStripItem>().ToList())
        {
            strip.SelectedItem = tab;
            await Pump(120);
            Shot(w, $"app-16-music-advice-{tab.Tag}.png");
            var side = w.FindControl<ScrollViewer>("SideScroll")!;
            Assert.True(side.Extent.Height <= side.Viewport.Height + 0.5, $"{tab.Tag}: {side.Extent.Height} in {side.Viewport.Height}");
        }

        // a selection: what the column's settings would do to it, before they are applied
        Job("Studio").IsSelected = true;
        await Pump(100);
        Assert.Equal("", Advice());
        Job("Radio").IsSelected = true;
        vm.FormMusic = mp3;
        await Pump(100);
        Assert.Contains(KnA.Core.Localization.L.T("With these settings, on the selected albums"), Advice());
        Assert.DoesNotContain("Old tape", Advice());
        vm.FormMusic = mp3 with { Format = MusicFormat.Copy };
        Assert.Equal("", Advice());
        foreach (var j in vm.Jobs) j.IsSelected = false;

        Job("Old tape").CopyMusicCommand.Execute(null);
        await Pump(150);
        Assert.Equal(MusicFormat.Copy, Job("Old tape").Job.Music!.Settings.Format);
        Assert.Null(Job("Old tape").Advice);
        Assert.False(Job("Old tape").OffersCopy);
        Assert.DoesNotContain("Old tape", Advice());
        w.Close();
    }

    [AvaloniaFact]
    public async Task Songs_of_a_subsonic_library_queue_as_an_album_and_the_browser_says_what_is_missing()
    {
        var root = Directory.CreateTempSubdirectory("kna-subsonic-ui-").FullName;
        var queue = new QueueService(new SettingsStore(Path.Combine(root, "data")), restoreQueue: false);
        var account = new SubsonicAccount { Id = "acc", Name = "Home", Url = "127.0.0.1:9", User = "nobody-" + Guid.NewGuid().ToString("N") };
        queue.Settings.Subsonic.Add(account);
        var vm = new MainViewModel(queue) { IsPro = true };
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        await Pump(300);

        var songs = new[]
        {
            new SubsonicSong("s1", "Intro", "Album", "al", "Artist", 1, 1, 2001, 60, 100, "flac", null, 0, 24, 96000, 2, "Artist/Album/01 Intro.flac", null, false),
            new SubsonicSong("s2", "Song", "Album", "al", "Artist", 2, 1, 2001, 61, 100, "flac", null, 0, 24, 96000, 2, "Artist/Album/02 Song.flac", null, false),
        };
        var music = SubsonicImport.Album(SubsonicImport.StagingRoot(queue.Store.DataDirectory), account,
            new SubsonicAlbum("al", "Album", "Artist", null, 2001, 2, 121, null), songs, new MusicSettings());
        queue.AddSubsonic([music]);
        await Pump(400);
        var job = Assert.Single(vm.Jobs);
        Assert.True(job.IsMusic);
        Assert.Equal(2, job.Tracks.Count);

        // no password in the keychain for this made-up user: said plainly instead of a list
        var browser = new SubsonicBrowserWindow(new LocalSubsonicSource(queue), new MusicSettings());
        browser.Show();
        await Pump(600);
        var texts = browser.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(texts, t => t?.Contains(KnA.Core.Localization.L.T("No password is saved for this library: edit it and enter it again.")) == true);
        Shot(browser, "subsonic-browser.png");
        browser.Close();

        // Settings → Subsonic libraries: the automatic rules, a new rule off until turned on
        queue.Settings.SubsonicRules.Add(new SubsonicRule { Id = "r", Name = "Hi-res jazz", AccountId = "acc", Formats = ["flac"] });
        var settings = new SettingsWindow(queue, "subsonic", vm: vm);
        settings.Show();
        await Pump(400);
        var words = settings.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(KnA.Core.Localization.L.T("Automatic rules"), words);
        Assert.Contains("Hi-res jazz", words);
        Assert.Contains(KnA.Core.Localization.L.T("Not run yet."), words);
        settings.Close();
        w.Close();
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    [AvaloniaFact]
    public async Task The_tagger_window_lists_the_writes_that_can_be_undone()
    {
        var root = Directory.CreateTempSubdirectory("kna-tagger-ui-").FullName;
        new TagUndoStore(root).Add("Miles Davis - Kind of Blue", [new TagUndoFile(Path.Combine(root, "01.flac"), new() { ["TITLE"] = ["so what"] })]);
        using var queue = new QueueService(new SettingsStore(root), restoreQueue: false);
        var w = new TaggerWindow(queue);
        w.Show();
        await Pump(300);
        foreach (var x in w.GetVisualDescendants().OfType<Expander>()) x.IsExpanded = true;
        await Pump(300);
        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Miles Davis - Kind of Blue", texts);
        Assert.Equal(KnA.Core.Localization.L.T("Fix the tags"), w.Title);
        Shot(w, "tagger.png");
        w.Close();
        try { Directory.Delete(root, true); } catch (IOException) { }
    }
}
