using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ZWallpaper.App.Services;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] VideoExtensions =
        [".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".m4v", ".gif", ".mpg", ".mpeg", ".ts", ".flv"];

    private readonly WallpaperEngine _engine;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;
    private readonly Updater _updater;
    private readonly Func<Task> _restartToUpdate;

    private MonitorViewModel? _selected;
    private double _layoutWidth, _layoutHeight;
    private bool _isPaused;
    private string? _message;
    private string? _updateText;
    private bool _checkingForUpdates;

    /// <param name="restartToUpdate">Shuts the app down so the downloaded update installs, then restarts it.</param>
    public MainViewModel(WallpaperEngine engine, SettingsStore store, AppSettings settings, Dispatcher dispatcher,
        Updater updater, Func<Task> restartToUpdate)
    {
        _engine = engine;
        _store = store;
        _settings = settings;
        _dispatcher = dispatcher;
        _updater = updater;
        _restartToUpdate = restartToUpdate;

        _engine.PauseWhenFullscreen = settings.PauseWhenFullscreen;
        _engine.PauseWhenMaximized = settings.PauseWhenMaximized;
        _engine.PauseOnBattery = settings.PauseOnBattery;
        _engine.PauseInEnergySaver = settings.PauseInEnergySaver;
        _updater.UpdateReady += _ => _dispatcher.BeginInvoke(RefreshUpdateState);
        RefreshUpdateState();

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };

        _engine.StatusChanged += (id, status, detail) =>
            _dispatcher.BeginInvoke(() =>
            {
                Monitors.FirstOrDefault(m => m.Id == id)?.SetStatus(status, detail);
                CommandManager.InvalidateRequerySuggested();
            });

        BrowseCommand = new RelayCommand(Browse, () => SelectedMonitor is not null);
        ApplyCommand = new RelayCommand(ApplyAsync, () => SelectedMonitor?.HasVideo == true);
        StopCommand = new RelayCommand(StopAsync, () => SelectedMonitor?.IsRunning == true || SelectedMonitor?.Status == WallpaperStatus.Error);
        ApplyToAllCommand = new RelayCommand(ApplyToAllAsync, () => SelectedMonitor?.HasVideo == true && Monitors.Count > 1);
        TogglePauseCommand = new RelayCommand(TogglePause);
        StopAllCommand = new RelayCommand(StopAllAsync);
        DismissMessageCommand = new RelayCommand(() => Message = null);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        CheckForUpdatesCommand = new RelayCommand(CheckForUpdatesAsync, () => !_checkingForUpdates);
        RestartToUpdateCommand = new RelayCommand(() => _restartToUpdate(), () => _updater.ReadyVersion is not null);

        RefreshMonitors();
    }

    // ---- Bindable state --------------------------------------------------------------------
    public ObservableCollection<MonitorViewModel> Monitors { get; } = [];

    public MonitorViewModel? SelectedMonitor
    {
        get => _selected;
        set
        {
            // The ListBox briefly sets null while the monitor list is rebuilt; ignore that.
            if (value is null && Monitors.Count > 0)
                return;
            if (SetProperty(ref _selected, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public IReadOnlyList<FitMode> FitModes { get; } = Enum.GetValues<FitMode>();

    public double LayoutWidth { get => _layoutWidth; private set => SetProperty(ref _layoutWidth, value); }
    public double LayoutHeight { get => _layoutHeight; private set => SetProperty(ref _layoutHeight, value); }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetProperty(ref _isPaused, value))
                OnPropertyChanged(nameof(PauseText));
        }
    }

    public string PauseText => _isPaused ? "Resume all" : "Pause all";

    /// <summary>A dismissible message shown at the top of the window (errors, hints).</summary>
    public string? Message { get => _message; set => SetProperty(ref _message, value); }

    public bool PauseWhenFullscreen
    {
        get => _settings.PauseWhenFullscreen;
        set
        {
            if (_settings.PauseWhenFullscreen == value)
                return;
            _settings.PauseWhenFullscreen = value;
            _engine.PauseWhenFullscreen = value;
            SaveNow();
            OnPropertyChanged();
        }
    }

    public bool PauseWhenMaximized
    {
        get => _settings.PauseWhenMaximized;
        set
        {
            if (_settings.PauseWhenMaximized == value)
                return;
            _settings.PauseWhenMaximized = value;
            _engine.PauseWhenMaximized = value;
            SaveNow();
            OnPropertyChanged();
        }
    }

    /// <summary>Pause everything while on battery: wallpapers freeze on their current frame.</summary>
    public bool PauseOnBattery
    {
        get => _settings.PauseOnBattery;
        set
        {
            if (_settings.PauseOnBattery == value)
                return;
            _settings.PauseOnBattery = value;
            _engine.PauseOnBattery = value;
            SaveNow();
            OnPropertyChanged();
        }
    }

    public bool PauseInEnergySaver
    {
        get => _settings.PauseInEnergySaver;
        set
        {
            if (_settings.PauseInEnergySaver == value)
                return;
            _settings.PauseInEnergySaver = value;
            _engine.PauseInEnergySaver = value;
            SaveNow();
            OnPropertyChanged();
        }
    }

    public bool CheckForUpdatesAutomatically
    {
        get => _settings.CheckForUpdates;
        set
        {
            if (_settings.CheckForUpdates == value)
                return;
            _settings.CheckForUpdates = value;
            SaveNow();
            OnPropertyChanged();
        }
    }

    public string VersionText => $"Version {AppInfo.Version}";

    /// <summary>Result of the last update check ("Up to date", "Version 0.2.0 is ready"…), or null.</summary>
    public string? UpdateText { get => _updateText; private set => SetProperty(ref _updateText, value); }

    public bool IsUpdateReady => _updater.ReadyVersion is not null;

    public bool StartWithWindows
    {
        get => StartupRegistration.IsEnabled;
        set
        {
            try { StartupRegistration.SetEnabled(value); }
            catch (Exception ex) { ShowError($"Couldn't change the startup setting: {ex.Message}"); }
            OnPropertyChanged();
        }
    }

    public RelayCommand BrowseCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand ApplyToAllCommand { get; }
    public RelayCommand TogglePauseCommand { get; }
    public RelayCommand StopAllCommand { get; }
    public RelayCommand DismissMessageCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand CheckForUpdatesCommand { get; }
    public RelayCommand RestartToUpdateCommand { get; }

    public void ShowError(string message) => _dispatcher.BeginInvoke(() => Message = message);

    // ---- Monitors ---------------------------------------------------------------------------
    /// <summary>Re-reads the monitor layout, keeping settings and status of monitors that are still there.</summary>
    public void RefreshMonitors()
    {
        var selectedId = _selected?.Id;
        var existing = Monitors.ToDictionary(m => m.Id);

        Monitors.Clear();
        foreach (var info in MonitorManager.GetMonitors())
        {
            if (existing.TryGetValue(info.Id, out var vm))
            {
                Monitors.Add(vm.Update(info));
                continue;
            }
            vm = new MonitorViewModel(info, _settings.For(info.Id));
            vm.SettingChanged += (_, _) => { ScheduleSave(); CommandManager.InvalidateRequerySuggested(); };
            vm.LiveSettingChanged += (s, _) => OnLiveSettingChanged((MonitorViewModel)s!);
            Monitors.Add(vm);
        }

        LayoutMonitors(MonitorManager.GetVirtualScreen());
        _selected = null;
        SelectedMonitor = Monitors.FirstOrDefault(m => m.Id == selectedId) ?? Monitors.FirstOrDefault();
    }

    /// <summary>Scales the real monitor arrangement down into the "Displays" map.</summary>
    private void LayoutMonitors(ScreenRect virtualScreen)
    {
        const double maxWidth = 640, maxHeight = 170, gap = 6;
        double scale = Math.Min(maxWidth / virtualScreen.Width, maxHeight / virtualScreen.Height);
        foreach (var m in Monitors)
        {
            var b = m.Info.Bounds;
            m.X = (b.Left - virtualScreen.Left) * scale + gap / 2;
            m.Y = (b.Top - virtualScreen.Top) * scale + gap / 2;
            m.W = Math.Max(0, b.Width * scale - gap);
            m.H = Math.Max(0, b.Height * scale - gap);
        }
        LayoutWidth = virtualScreen.Width * scale;
        LayoutHeight = virtualScreen.Height * scale;
    }

    public async Task OnDisplaysChangedAsync()
    {
        Log.Info("Display settings changed");
        RefreshMonitors();
        await _engine.ReconcileAsync();
    }

    // ---- Startup ------------------------------------------------------------------------------
    /// <summary>Starts the wallpapers that were running when the app last closed.</summary>
    public async Task RestoreAsync()
    {
        // Right after sign-in, explorer may still be building the desktop.
        for (int i = 0; i < 30 && !DesktopHost.IsShellReady(); i++)
            await Task.Delay(1000);

        foreach (var (id, saved) in _settings.Monitors)
        {
            if (!saved.Active || saved.VideoPath is null)
                continue;
            if (!File.Exists(saved.VideoPath))
            {
                Monitors.FirstOrDefault(m => m.Id == id)?.SetStatus(WallpaperStatus.Error, $"File not found: {saved.VideoPath}");
                continue;
            }
            // Monitors that aren't connected right now start automatically when they are.
            await _engine.SetAsync(id, new VideoSettings(saved.VideoPath, saved.Fit, saved.Audio, saved.Volume, saved.Speed));
        }
    }

    // ---- Commands -------------------------------------------------------------------------------
    private void Browse()
    {
        var m = SelectedMonitor;
        if (m is null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = $"Choose a video for display {m.Number}",
            Filter = "Videos|" + string.Join(";", VideoExtensions.Select(e => "*" + e)) + "|All files|*.*",
            InitialDirectory = m.VideoPath is not null ? Path.GetDirectoryName(m.VideoPath) : _settings.LastFolder,
        };
        if (dialog.ShowDialog() != true)
            return;

        SetVideo(m, dialog.FileName);
    }

    /// <summary>Called when a file is dropped on the window.</summary>
    public void SetVideoForSelected(string path)
    {
        if (SelectedMonitor is not { } m)
            return;
        if (!VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            Message = $"\"{Path.GetFileName(path)}\" doesn't look like a video. Supported: {string.Join(" ", VideoExtensions)}";
            return;
        }
        SetVideo(m, path);
    }

    private void SetVideo(MonitorViewModel m, string path)
    {
        m.VideoPath = path;
        _settings.LastFolder = Path.GetDirectoryName(path);
        Message = null;
        ScheduleSave();
    }

    private async Task ApplyAsync()
    {
        if (SelectedMonitor is { } m)
            await StartAsync([m]);
    }

    private async Task ApplyToAllAsync()
    {
        if (SelectedMonitor is not { } source)
            return;
        foreach (var m in Monitors.Where(m => m != source))
        {
            m.VideoPath = source.VideoPath;
            m.Fit = source.Fit;
            m.Speed = source.Speed;
            m.Audio = false; // one soundtrack is enough
        }
        await StartAsync(Monitors.ToList());
    }

    private async Task StartAsync(IReadOnlyList<MonitorViewModel> monitors)
    {
        if (IsPaused)
            TogglePause();

        foreach (var m in monitors)
        {
            var settings = m.ToVideoSettings();
            if (settings is null)
                continue;
            if (!File.Exists(settings.Path))
            {
                m.SetStatus(WallpaperStatus.Error, $"File not found: {settings.Path}");
                continue;
            }

            var saved = _settings.For(m.Id);
            m.SaveTo(saved);
            saved.Active = true;
            SaveNow();

            await _engine.SetAsync(m.Id, settings);
        }
    }

    private async Task StopAsync()
    {
        if (SelectedMonitor is not { } m)
            return;
        _settings.For(m.Id).Active = false;
        SaveNow();
        await _engine.SetAsync(m.Id, null);
        if (m.Status == WallpaperStatus.Error)
            m.SetStatus(WallpaperStatus.Stopped, null);
    }

    private async Task StopAllAsync()
    {
        foreach (var saved in _settings.Monitors.Values)
            saved.Active = false;
        SaveNow();
        await _engine.StopAllAsync();
        foreach (var m in Monitors.Where(m => m.Status == WallpaperStatus.Error))
            m.SetStatus(WallpaperStatus.Stopped, null);
    }

    /// <summary>The log folder in Explorer, so people can attach the log to a bug report.</summary>
    private void OpenLogFolder()
    {
        var folder = Log.FilePath is { } file ? Path.GetDirectoryName(file)! : SettingsStore.DataDirectory;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true })?.Dispose();
    }

    private async Task CheckForUpdatesAsync()
    {
        _checkingForUpdates = true;
        UpdateText = "Checking for updates…";
        try
        {
            var version = await _updater.CheckAndDownloadAsync();
            UpdateText = version is null ? "ZWallpaper is up to date." : null;
        }
        catch (Exception ex)
        {
            Log.Error("Update check failed", ex);
            UpdateText = $"Couldn't check for updates: {ex.Message}";
        }
        finally
        {
            _checkingForUpdates = false;
            RefreshUpdateState();
        }
    }

    private void RefreshUpdateState()
    {
        if (_updater.ReadyVersion is { } ready)
            UpdateText = $"Version {ready} is ready to install.";
        OnPropertyChanged(nameof(IsUpdateReady));
        CommandManager.InvalidateRequerySuggested();
    }

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        _engine.SetPaused(IsPaused);
    }

    // ---- Live changes & saving --------------------------------------------------------------------
    private void OnLiveSettingChanged(MonitorViewModel m)
    {
        if (m.ToVideoSettings() is not { } settings || !_engine.IsActive(m.Id))
            return;
        // Keep the path that's actually playing; a new path only takes effect on Apply.
        var playing = _settings.For(m.Id).VideoPath ?? settings.Path;
        _engine.UpdateLive(m.Id, settings with { Path = playing });
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        foreach (var m in Monitors)
        {
            var saved = _settings.For(m.Id);
            // While a wallpaper runs, the saved path is the one playing, not one typed but not yet applied.
            var playingPath = saved.Active ? saved.VideoPath : null;
            m.SaveTo(saved);
            if (playingPath is not null)
                saved.VideoPath = playingPath;
        }
        _store.Save(_settings);
    }
}
