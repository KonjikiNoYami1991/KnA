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
