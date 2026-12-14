using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ZWallpaper.App.ViewModels;
using ZWallpaper.Core;

namespace ZWallpaper.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = AppInfo.Name;
    }

    // Preview* events so the text box doesn't swallow dropped files.
    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && DataContext is MainViewModel vm)
            vm.DropFiles(files);
        e.Handled = true;
    }

    /// <summary>"Add an open app": lists the apps open right now, in a menu under the button.</summary>
    private void OnAddOpenAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || FindResource("OpenAppsMenu") is not ContextMenu menu)
            return;
        vm.SleepApps.RefreshOpenApps();
        menu.DataContext = vm.SleepApps;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
