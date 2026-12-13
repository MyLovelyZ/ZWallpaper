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
    private const string InstanceName = "ZWallpaper";

    private SingleInstance? _instance;
    private WallpaperEngine? _engine;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private DispatcherTimer? _displayChangeTimer;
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
        _engine = new WallpaperEngine();
        _vm = new MainViewModel(_engine, store, store.Load(), Dispatcher);
        RelayCommand.ErrorHandler = ex => _vm.ShowError(ex.Message);

        _window = new MainWindow { DataContext = _vm };
        _window.Closing += OnWindowClosing;

        _tray = new TrayIcon(
            open: ShowMainWindow,
            togglePause: _vm.TogglePause,
            stopAll: () => _vm.StopAllCommand.Execute(null),
            exit: () => _ = ExitAsync(),
            isPaused: () => _vm.IsPaused);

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
    }

    private void ShowMainWindow()
    {
        if (_window is null || _exiting)
            return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
            return;
        // Closing the window only hides it; the wallpapers keep running from the tray.
        e.Cancel = true;
        _vm?.SaveNow();
        _window?.Hide();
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

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        Log.Info("Exiting");

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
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
