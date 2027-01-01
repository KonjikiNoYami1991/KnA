using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;

namespace KnA.App.Views;

/// <summary>
/// The audio converter's settings in a window of their own (same fields as the web dialog): of the selected albums, or of
/// new music in quick mode — in Pro those are in the side column. Saves them as the default, applies them to the selected
/// albums, or adds music (an album, a folder, a whole discography).
/// </summary>
public sealed class MusicWindow : Window
{
    public MusicWindow(MainViewModel vm, IReadOnlyList<QueueJob> jobs)
    {
        var targets = jobs.Where(j => j.IsMusic).ToList();
        Title = L.T("Music");
        Width = 720; Height = 700; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var form = new MusicForm(vm, targets.FirstOrDefault()?.Music!.Settings ?? vm.CurrentMusic, null);
        form.Added += Close;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Ui.Muted(L.T("Drop an album, a folder or a whole discography: each album becomes one job, its tracks converted side by side. Tags and covers are carried over; KnA resamples, adds dither or mixes down only when the format needs it.")));
        if (vm.Remote is not null)
            body.Children.Add(Ui.Note(L.T("Albums of this computer are uploaded to the server (or converted where they are, in a folder the server shares) and come back into the output folder.")));
        body.Children.Add(form);

        var target = Ui.Muted(targets.Count > 0 ? L.T("{0} album(s) selected", targets.Count) : L.T("for new music"));
        target.VerticalAlignment = VerticalAlignment.Center;
        var save = Ui.Button(L.T("Save as default"), () =>
        {
            vm.SaveMusicDefaults(form.Settings);
            vm.ReloadForm();
            Close();
        });
        var apply = Ui.Button(targets.Count > 0 ? L.T("Apply to {0} selected", targets.Count) : L.T("Apply to selected"), () =>
        {
            vm.UpdateMusic(targets.Select(j => j.Id), form.Settings);
            Close();
        });
        apply.IsEnabled = targets.Count > 0;
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = Ui.Row(8, [save, apply, .. form.AddButtons()]);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(target);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = body });
        Content = root;
    }
}
