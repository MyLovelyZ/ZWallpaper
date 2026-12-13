using System.Windows;
using ZWallpaper.App.ViewModels;

namespace ZWallpaper.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    // Preview* events so the text box doesn't swallow dropped files.
    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && DataContext is MainViewModel vm)
            vm.SetVideoForSelected(files[0]);
        e.Handled = true;
    }
}
