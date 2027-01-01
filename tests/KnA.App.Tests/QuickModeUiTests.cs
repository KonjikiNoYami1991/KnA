using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Encoding;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>Quick mode in the desktop app: the destinations instead of the full form, the "Pro" switch.</summary>
public class QuickModeUiTests
{
    private static async Task Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Button b) => new Avalonia.Automation.Peers.ButtonAutomationPeer(b).Invoke();
    private static void Press(ToggleButton b) => ((Avalonia.Automation.Provider.IToggleProvider)Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b)).Toggle();

    private static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var dir = Environment.GetEnvironmentVariable("KNA_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task A_new_install_starts_quick_and_the_switch_brings_the_full_form()
    {
        var data = Directory.CreateTempSubdirectory("kna-quick-ui-").FullName;
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        App.ApplyTheme("Dark");
        await Pump(600);

        Assert.False(vm.IsPro);
        var panel = w.FindControl<ContentControl>("QuickPanel")!;
        var buttons = panel.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Contains(buttons, b => b.Content is TextBlock { Text: "Discord" });
        Assert.Equal(ProfileKind.Streaming, vm.FormSettings.Profile);   // WhatsApp by default

        buttons.First(b => b.Content is TextBlock { Text: "Discord" }).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Pump(300);
        Assert.Equal("discord", queue.Settings.Quick.Destination);
        Assert.Equal(RateControl.TargetSize, vm.FormSettings.Encoder.RateControl);
        Assert.NotNull(vm.QuickPlan);
        Shot(w, "app-10-quick-mode.png");

        vm.IsPro = true;
        await Pump(300);
        Assert.DoesNotContain(w.FindControl<ContentControl>("QuickPanel")!.GetVisualDescendants().OfType<Button>(), b => b.Content is TextBlock { Text: "Discord" });
        Assert.Equal(queue.Settings.Defaults, vm.FormSettings);
        Assert.True(new SettingsStore(data).Load().IsPro);
        w.Close();
        queue.Dispose();
    }

    [AvaloniaFact]
    public async Task The_side_column_shows_one_group_at_a_time_and_only_the_tabs_the_profile_has()
    {
        var data = Directory.CreateTempSubdirectory("kna-side-").FullName;
        using var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        vm.Dialogs = w;
        w.Show();
        await Pump(400);
        var strip = w.FindControl<TabStrip>("SideTabs")!;
        string[] Tabs() => [.. strip.Items.OfType<TabStripItem>().Select(t => (string)t.Tag!)];
        string? Current() => (strip.SelectedItem as TabStripItem)?.Tag as string;
        void Pick(string tag) => strip.SelectedItem = strip.Items.OfType<TabStripItem>().First(t => (string?)t.Tag == tag);
        List<string?> Labels() => [.. w.FindControl<ContentControl>("QuickPanel")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("label")).Select(t => t.Text)];
        string Label(string text) => KnA.Core.Localization.L.T(text).ToUpper(System.Globalization.CultureInfo.CurrentCulture);

        Assert.Equal(["dest", "limit", "music"], Tabs());
        Pick("limit");
        await Pump(100);
        Assert.Contains(Label("Maximum size (MB, optional)"), Labels());

        vm.IsPro = true;
        await Pump(200);
        Assert.Equal(["preset", "Video", "Quality", "Tracks", "Other"], Tabs());
        Pick("Quality");
        await Pump(100);
        Assert.Contains(Label("Resolution"), Labels());
        Assert.DoesNotContain(Label("Profile"), Labels());

        // a preset keeps the tab; a profile without it goes back to the first one
        vm.ApplyPreset(vm.Presets.First(p => p.Settings.Profile == ProfileKind.UniversalMkv));
        await Pump(200);
        Assert.Equal("Quality", Current());
        vm.ApplyPreset(vm.Presets.First(p => p.Settings.Profile == ProfileKind.Demux));
        await Pump(200);
        Assert.Equal(["preset", "Video", "Other"], Tabs());
        Assert.Equal("preset", Current());

        vm.IsPro = false;
        await Pump(200);
        Assert.Equal("limit", Current());
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_gold_dot_marks_the_tabs_changed_from_the_preset_or_the_defaults()
    {
        var data = Directory.CreateTempSubdirectory("kna-dots-").FullName;
        var store = new SettingsStore(data);
        // Defaults of one's own, with a card that is not in this computer: still nothing was changed by the person.
        store.Save(new AppSettings { Pro = true, Defaults = new JobSettings { Codec = VideoCodec.H264, Resolution = 720, Backend = EncoderBackend.Nvenc } });
        using var queue = new QueueService(store, restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        vm.Dialogs = w;
        w.Show();
        App.ApplyTheme("Dark");
        await Pump(400);
        var strip = w.FindControl<TabStrip>("SideTabs")!;
        string[] Dots() => [.. strip.Items.OfType<TabStripItem>().Where(t => ((Panel)t.Content!).Children[1].IsVisible).Select(t => (string)t.Tag!)];
        string Foot() => string.Join("\n", w.FindControl<ContentControl>("SideSummary")!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        async Task Choose<T>(string tab, T value)
        {
            strip.SelectedItem = strip.Items.OfType<TabStripItem>().First(t => (string?)t.Tag == tab);
            await Pump(150);
            Press(w.FindControl<ContentControl>("QuickPanel")!.GetVisualDescendants().OfType<ToggleButton>().First(b => Equals(b.Tag, value)));
            await Pump(150);
        }

        Assert.Empty(Dots());
        Assert.Contains("MKV", Foot());

        await Choose("Quality", 1080);
        Assert.Equal(["Quality"], Dots());
        Assert.Contains(KnA.Core.Localization.L.T("Changed from your default settings: {0}.", KnA.Core.Localization.L.T("Resolution")), Foot());
        Shot(w, "app-12-changed.png");
        await Choose("Quality", 720);
        Assert.Empty(Dots());

        // a preset is the new starting point, also after a change took its name off the list
        var preset = vm.Presets.First(p => p.Settings.Profile == ProfileKind.Streaming);
        vm.ApplyPreset(preset);
        await Pump(200);
        Assert.Empty(Dots());
        await Choose("Quality", 480);
        Assert.Null(vm.FormSettings.PresetName);
        Assert.Equal(["Quality"], Dots());
        Assert.Contains("“" + preset.Name + "”", Foot());

        vm.SaveDefaultsCommand.Execute(null);
        await Pump(200);
        Assert.Empty(Dots());

        // quick mode: its usual limits, then a size of one's own
        vm.IsPro = false;
        await Pump(200);
        Assert.Empty(Dots());
        strip.SelectedItem = strip.Items.OfType<TabStripItem>().First(t => (string?)t.Tag == "limit");
        await Pump(150);
        w.FindControl<ContentControl>("QuickPanel")!.GetVisualDescendants().OfType<NumericUpDown>().First().Value = 10;
        await Pump(150);
        Assert.Equal(["limit"], Dots());
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_profiles_of_this_computer_are_cards_and_no_tab_scrolls()
    {
        var store = new SettingsStore(Directory.CreateTempSubdirectory("kna-cards-").FullName);
        store.Save(new AppSettings { Pro = true });   // the window opens at its first size, 1280x800: smaller than the 1320x840 of the design
        using var queue = new QueueService(store, restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        vm.Dialogs = w;
        w.Show();
        App.ApplyTheme("Dark");
        await Pump(400);
        var strip = w.FindControl<TabStrip>("SideTabs")!;
        var panel = w.FindControl<ContentControl>("QuickPanel")!;
        List<ToggleButton> Cards() => [.. panel.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("preset"))];
        string Text() => string.Join("\n", panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        async Task NothingScrolls(string when)
        {
            foreach (var tab in strip.Items.OfType<TabStripItem>().ToList())
            {
                strip.SelectedItem = tab;
                await Pump(120);
                var s = w.FindControl<ScrollViewer>("SideScroll")!;
                Shot(w, $"app-13-{when}-{tab.Tag}.png");
                Assert.True(s.Extent.Height <= s.Viewport.Height + 0.5, $"{when}, {tab.Tag}: {s.Extent.Height} in {s.Viewport.Height}");
            }
            strip.SelectedIndex = 0;
            await Pump(120);
        }

        Assert.Equal(3, Cards().Count);
        Assert.Contains(KnA.Core.Localization.L.T("time not measured"), Text());
        Assert.Contains(panel.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, KnA.Core.Localization.L.T("Measure the times: test this computer")));
        Assert.DoesNotContain(Cards(), c => c.IsChecked == true);
        await NothingScrolls("defaults");

        Press(Cards()[2]);
        await Pump(200);
        Assert.Equal(MachineProfiles.Name(MachineProfiles.Best), vm.FormSettings.PresetName);
        Assert.Equal([false, false, true], Cards().Select(c => c.IsChecked == true));
        await NothingScrolls("card");
        Press(Cards()[2]);   // pressed again it stays chosen
        await Pump(200);
        Assert.Equal([false, false, true], Cards().Select(c => c.IsChecked == true));

        // a change by hand is no longer that profile
        strip.SelectedItem = strip.Items.OfType<TabStripItem>().First(t => (string?)t.Tag == "Quality");
        await Pump(120);
        Press(panel.GetVisualDescendants().OfType<ToggleButton>().First(b => Equals(b.Tag, 720)));
        await Pump(120);
        Assert.Equal(720, vm.FormSettings.Resolution);
        strip.SelectedIndex = 0;
        await Pump(120);
        Assert.DoesNotContain(Cards(), c => c.IsChecked == true);

        vm.IsPro = false;
        await Pump(200);
        await NothingScrolls("quick");
        w.Close();
    }

    /// <summary>Every setting of the long form is on one tab, and on one only, whatever the profile; no tab is empty.</summary>
    [AvaloniaFact]
    public void The_tabs_together_hold_every_setting_of_the_form()
    {
        foreach (var profile in Profiles.All)
        {
            var form = new SettingsForm(new JobSettings { Profile = profile.Kind }, () => null, full: false);
            int all = form.Children.Count, sum = 0;
            foreach (var tab in Enum.GetValues<QuickTab>())
            {
                form.Tab = tab;
                Assert.Equal(SettingsForm.HasTab(profile, tab), form.Children.Count > 0);
                sum += form.Children.Count;
            }
            Assert.Equal(all, sum);
        }
    }

    [AvaloniaFact]
    public async Task Golden_darkness_is_a_theme_of_its_own_built_on_the_dark_one()
    {
        var data = Directory.CreateTempSubdirectory("kna-golden-").FullName;
        var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        vm.Dialogs = w;
        w.Show();
        App.ApplyTheme("GoldenDarkness");
        await Pump(500);
        var app = Avalonia.Application.Current!;
        Assert.Equal(App.GoldenDarkness, app.ActualThemeVariant);
        Assert.True(app.TryFindResource("CardBackground", app.ActualThemeVariant, out var card));
        Assert.Equal(Avalonia.Media.Color.Parse("#130D10"), ((Avalonia.Media.ISolidColorBrush)card!).Color);
        Shot(w, "app-11-golden-darkness.png");
        // The light/dark button counts it as dark: the next one is light.
        vm.ToggleThemeCommand.Execute(null);
        Assert.Equal("Light", queue.Settings.Theme);
        App.ApplyTheme("Dark");
        w.Close();
        queue.Dispose();
    }
}
