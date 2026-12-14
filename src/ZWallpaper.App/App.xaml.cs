using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ZWallpaper.App.Services;
using ZWallpaper.App.ViewModels;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.App;

public partial class App : Application
{
    internal static readonly string InstanceName = AppInfo.IsDevBuild ? "ZWallpaper.Dev" : "ZWallpaper";

    private SingleInstance? _instance;
    private WallpaperEngine? _engine;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private DispatcherTimer? _displayChangeTimer;
    private DispatcherTimer? _trimTimer;
    private PowerWatcher? _power;
    private AppWatcher? _appWatcher;
    private DispatcherTimer? _settleTimer;
    private bool _efficient;
    private Updater? _updater;
    private DispatcherTimer? _updateTimer;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ProcessHardening.Apply();

        _instance = SingleInstance.TryAcquire(InstanceName);
        if (_instance is null)
        {
            // Already running: bring that one to the front instead.
            SingleInstance.SignalExisting(InstanceName);
            Shutdown();
            return;
        }

        Log.Init(SettingsStore.DataDirectory);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        // Crashes on background threads can't be stopped, but at least leave a trace in the log.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Fatal unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            await StartAsync(e);
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            MessageBox.Show($"ZWallpaper couldn't start:\n\n{ex.Message}\n\nDetails are in {Log.FilePath}",
                "ZWallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
            _instance?.Dispose();
            Shutdown(1);
        }
    }

    private async Task StartAsync(StartupEventArgs e)
    {
        // Draw this settings UI on the CPU. On some GPU/driver setups (seen on an Intel + NVIDIA
        // laptop) WPF's GPU path leaves every window blank white. A settings window gains nothing
        // from the GPU, and the wallpapers themselves are rendered by mpv on the GPU regardless.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        // WPF's built-in Windows 11 (Fluent) look, following the system light/dark setting.
        ThemeMode = ThemeMode.System;

        var store = new SettingsStore();
        var settings = store.Load();
        _engine = new WallpaperEngine();
        _updater = new Updater();
        _vm = new MainViewModel(_engine, store, settings, Dispatcher, _updater, () => RestartToUpdateAsync());
        RelayCommand.ErrorHandler = ex => _vm.ShowError(ex.Message);

        // Screen off, on battery, Energy Saver: the engine pauses according to the user's options.
        try
        {
            _power = new PowerWatcher();
            ApplyPowerState();
            _power.Changed += ApplyPowerState;
        }
        catch (Exception ex)
        {
            Log.Error("Can't watch the power state (screen off, battery)", ex);
        }

        // Give memory back once things are quiet: after startup, and after the window closes.
        _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            if (_window is null && !_exiting)
                ProcessMemory.Trim();
        };

        // Apps that should have the whole PC (Settings tab): sleep while one of them is open.
        _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _settleTimer.Tick += (_, _) => { _settleTimer.Stop(); SettleIntoSleep(); };
        try
        {
            _appWatcher = new AppWatcher();
            _appWatcher.Diagnostics += Log.Info;
            _appWatcher.Changed += program => Dispatcher.BeginInvoke(() => OnSleepAppChanged(program));
            _appWatcher.Watch(_vm.SleepApps.Programs);
            _vm.SleepApps.Changed += () => _appWatcher.Watch(_vm.SleepApps.Programs);
        }
        catch (Exception ex)
        {
            Log.Error("Can't watch for the apps to sleep for", ex);
        }

        _tray = new TrayIcon(open: ShowMainWindow, menu: BuildTrayMenu);
        _updater.UpdateReady += version => Dispatcher.BeginInvoke(() =>
            _tray?.ShowBalloon($"ZWallpaper {version} is ready",
                "Click here to restart and update now, or it installs the next time ZWallpaper starts.",
                onClick: () => _ = RestartToUpdateAsync()));

        // Updates: a first look shortly after startup, then twice a day (if the user allows it).
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(12);
            if (settings.CheckForUpdates && _updater.IsInstalled && _updater.ReadyVersion is null)
            {
                try { await _updater.CheckAndDownloadAsync(); }
                catch (Exception ex) { Log.Error("Automatic update check failed", ex); }
            }
        };
        _updateTimer.Start();

        _instance!.ShowRequested += () => Dispatcher.BeginInvoke(ShowMainWindow);

        // Monitor plugged/unplugged, resolution or scale changed: re-layout (debounced, these come in bursts).
        _displayChangeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _displayChangeTimer.Tick += async (_, _) =>
        {
            _displayChangeTimer.Stop();
            await _vm.OnDisplaysChangedAsync();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
            ShowMainWindow();

        try
        {
            await _vm.RestoreAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Restoring wallpapers failed", ex);
            _vm.ShowError($"Couldn't restore your wallpapers: {ex.Message}");
        }

        // Started in the tray: drop the pages only startup needed, once the videos are running.
        if (_window is null)
            ScheduleTrim(TimeSpan.FromSeconds(10));
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new("Open ZWallpaper", ShowMainWindow),
            new(_vm?.IsPaused == true ? "Resume all" : "Pause all", () => _vm?.TogglePause()),
            new("Stop all", () => _vm?.StopAllCommand.Execute(null)),
            TrayMenuItem.Separator,
        };
        if (_updater?.ReadyVersion is { } ready)
            items.Add(new($"Restart to update to {ready}", () => _ = RestartToUpdateAsync()));
        else if (_updater?.IsInstalled == true)
            items.Add(new("Check for updates", () => { ShowMainWindow(); _vm?.CheckForUpdatesCommand.Execute(null); }));
        items.Add(TrayMenuItem.Separator);
        items.Add(new("Exit", () => _ = ExitAsync()));
        return items;
    }

    private void ApplyPowerState()
    {
        if (_power is not { } power || _engine is not { } engine)
            return;
        if (engine.DisplayOff != power.DisplayOff)
            Log.Info(power.DisplayOff ? "Screen turned off" : "Screen turned on");
        if (engine.OnBattery != power.OnBattery)
            Log.Info(power.OnBattery ? "Running on battery" : "Plugged in");
        if (engine.EnergySaver != power.EnergySaver)
            Log.Info(power.EnergySaver ? "Energy Saver turned on" : "Energy Saver turned off");
        engine.DisplayOff = power.DisplayOff;
        engine.OnBattery = power.OnBattery;
        engine.EnergySaver = power.EnergySaver;
    }

    /// <summary>One of the apps to sleep for opened (<paramref name="program"/>), or the last one closed (null).</summary>
    private void OnSleepAppChanged(string? program)
    {
        if (_engine is not { } engine || _vm is null || _exiting)
            return;
        var name = program is null ? null : _vm.SleepApps.NameOf(program);
        if (name == engine.SleepingFor)
            return;
        if (name is null)
        {
            Log.Info($"{engine.SleepingFor} was closed: waking up");
            SetEfficiencyMode(false); // full speed again before the videos load
        }
        else
        {
            Log.Info($"{name} is open: sleeping");
        }
        engine.SleepingFor = name;
        _vm.SleepApps.SetSleeping(name);
        _settleTimer?.Stop();
        if (name is not null)
            _settleTimer?.Start(); // once the videos are unloaded
    }

    /// <summary>
    /// Asleep, and the videos are unloaded by now: give the memory back and switch to Efficiency mode. Not while
    /// the window is open: a window at the lowest priority would hardly respond while the app works the PC hard.
    /// </summary>
    private void SettleIntoSleep()
    {
        if (_engine?.SleepingFor is null || _window is not null || _exiting)
            return;
        SetEfficiencyMode(true);
        ProcessMemory.Trim();
    }

    private void SetEfficiencyMode(bool on)
    {
        if (_efficient == on)
            return;
        _efficient = on;
        bool done = EfficiencyMode.Set(on);
        Log.Info((on ? "Efficiency mode on" : "Efficiency mode off") + (done ? "" : " (Windows refused part of it)"));
    }

    /// <summary>Stops everything cleanly, lets Velopack install the downloaded version, and starts it again.</summary>
    private async Task RestartToUpdateAsync()
    {
        if (_updater is null || !_updater.InstallOnExit(restart: true))
            return;
        await ExitAsync(installUpdate: false);
    }

    private void ScheduleTrim(TimeSpan delay)
    {
        if (_trimTimer is null)
            return;
        _trimTimer.Stop();
        _trimTimer.Interval = delay;
        _trimTimer.Start();
    }

    /// <summary>
    /// The window is built when opened and thrown away when closed: a WPF window with its theme and
    /// visual tree costs tens of MB, and the app spends almost all its time in the tray.
    /// </summary>
    private void ShowMainWindow()
    {
        if (_exiting || _vm is null)
            return;
        if (_window is null)
        {
            _window = new MainWindow { DataContext = _vm };
            _window.Closing += OnWindowClosing;
            _window.Closed += (_, _) =>
            {
                _window = null;
                _vm.PreviewsShown = false; // let the thumbnails go before the trim
                if (_engine?.SleepingFor is not null)
                    _settleTimer?.Start(); // trims too
                else
                    ScheduleTrim(TimeSpan.FromSeconds(3));
            };
            _vm.PreviewsShown = true;
            SetEfficiencyMode(false); // the window answers at full speed
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
            return;
        // The wallpapers keep running from the tray.
        _vm?.SaveNow();
        _tray?.ShowHintOnce();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            _displayChangeTimer?.Stop();
            _displayChangeTimer?.Start();
        });

    /// <summary>Locked (Win+L, lid closed, screen timeout lock): nobody sees the desktop, so save the GPU.</summary>
    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (_engine is null)
            return;
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect)
            _engine.SessionLocked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect)
            _engine.SessionLocked = false;
    }

    /// <param name="installUpdate">Install a downloaded update once the app has exited (no restart).</param>
    private async Task ExitAsync(bool installUpdate = true)
    {
        if (_exiting)
            return;
        _exiting = true;
        Log.Info("Exiting");

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _power?.Dispose();
        _appWatcher?.Dispose();
        _settleTimer?.Stop();
        SetEfficiencyMode(false); // shut down quickly
        _trimTimer?.Stop();
        _updateTimer?.Stop();
        if (installUpdate)
        {
            try { _updater?.InstallOnExit(restart: false); }
            catch (Exception ex) { Log.Error("Couldn't schedule the update", ex); }
        }
        _vm?.SaveNow();
        _tray?.Dispose();
        _window?.Close();

        if (_engine is not null)
        {
            try { await _engine.DisposeAsync(); }
            catch (Exception ex) { Log.Error("Engine shutdown failed", ex); }
        }

        _instance?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Signing out / shutting down: just make sure settings are on disk.
        _vm?.SaveNow();
        base.OnSessionEnding(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled exception", e.Exception);
        _vm?.ShowError($"Unexpected error: {e.Exception.Message}");
        e.Handled = true;
    }
}
