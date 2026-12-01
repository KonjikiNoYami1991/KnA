using Avalonia.Controls;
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
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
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
}
