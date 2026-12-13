using System.Windows;
using Forms = System.Windows.Forms;

namespace ZWallpaper.App.Services;

/// <summary>The notification-area icon: the app keeps running here when the window is closed.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private bool _hintShown;

    public TrayIcon(Action open, Action togglePause, Action stopAll, Action exit, Func<bool> isPaused)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open ZWallpaper", null, (_, _) => open());
        _pauseItem = new Forms.ToolStripMenuItem("Pause all", null, (_, _) => togglePause());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Stop all", null, (_, _) => stopAll());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        menu.Opening += (_, _) => _pauseItem.Text = isPaused() ? "Resume all" : "Pause all";

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "ZWallpaper",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                open();
        };
    }

    /// <summary>The first time the window is closed, explain that the app is still running.</summary>
    public void ShowHintOnce()
    {
        if (_hintShown)
            return;
        _hintShown = true;
        _icon.ShowBalloonTip(4000, "ZWallpaper is still running",
            "Your wallpapers keep playing. Right-click the tray icon to exit.", Forms.ToolTipIcon.None);
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/zwallpaper.ico"));
        if (resource is null)
            return System.Drawing.SystemIcons.Application;
        using var stream = resource.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}
