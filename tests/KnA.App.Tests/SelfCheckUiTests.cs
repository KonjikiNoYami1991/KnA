using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KnA.App.ViewModels;
using KnA.App.Views;
using KnA.Core.Queue;
using KnA.Core.Settings;

namespace KnA.App.Tests;

/// <summary>What KnA noticed by itself, in the main window.</summary>
public class SelfCheckUiTests
{
    [AvaloniaFact]
    public void Notices_are_shown_with_what_to_do_and_leave_no_trace_when_all_is_well()
    {
        var data = Directory.CreateTempSubdirectory("kna-self-ui-").FullName;
        using var queue = new QueueService(new SettingsStore(data), restoreQueue: false);
        var vm = new MainViewModel(queue);
        var w = new MainWindow { DataContext = vm };
        w.Show();
        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("KNA_SCREENSHOTS") is not { Length: > 0 } dir) return;
            Directory.CreateDirectory(dir);
            w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
        }
        List<string?> Texts() => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Shot("app-61-self-check-before.png");
        var hide = KnA.Core.Localization.L.T("Do not tell me again");
        Assert.DoesNotContain(hide, Texts());
        // The words of a real check are tried in SelfCheckTests; here a full disk as it would say it.
        vm.Self = new SelfStatus(DateTimeOffset.Now, false,
        [
            new SelfNotice("Room:x", SelfArea.Room, CheckState.Warning, KnA.Core.Localization.L.T("Almost full: {0} ({1} free)", @"D:\", "6.2 GB"), null,
                KnA.Core.Localization.L.T("Free some space, or choose another disk in Settings: a film may not fit, and the conversion would stop.")),
            new SelfNotice("Card:x", SelfArea.Card, CheckState.Ok, KnA.Core.Localization.L.T("The driver of {0} changed", "Sample Card"), "1.0 → 2.0. " + KnA.Core.Localization.L.T("KnA tested it again: it works."), null),
        ], 1, []);
        Shot("app-61-self-check.png");
        Assert.Contains(Texts(), t => t?.Contains(@"D:\") == true);
        Assert.Contains(Texts(), t => t?.Contains("1.0 → 2.0") == true);
        var buttons = w.GetVisualDescendants().OfType<Button>().Where(b => b.Content as string == hide).ToList();
        Assert.Equal(2, buttons.Count);
        Assert.All(buttons, b => Assert.NotNull(b.Command));
        Assert.Equal("Room:x", buttons[0].CommandParameter);
        vm.Self = new SelfStatus(DateTimeOffset.Now, false, [], 0, []);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(hide, Texts());
        w.Close();
    }
}
