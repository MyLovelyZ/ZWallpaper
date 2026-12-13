using Velopack;
using ZWallpaper.App.Services;

namespace ZWallpaper.App;

/// <summary>
/// Entry point. Velopack (the installer/updater) must run first: when Setup.exe or the uninstaller
/// starts the app with one of its hook arguments, it handles that and exits right away.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            // Uninstalling: don't leave a "Start with Windows" entry pointing at a deleted exe.
            .OnBeforeUninstallFastCallback(_ => StartupRegistration.SetEnabled(false))
            // A downloaded update installs when the app starts, but only when it isn't already
            // running: opening it from the Start menu would otherwise kill the running copy
            // mid-playback. The running copy installs it on exit or "Restart to update".
            .SetAutoApplyOnStartup(!SingleInstance.IsRunning(App.InstanceName))
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
