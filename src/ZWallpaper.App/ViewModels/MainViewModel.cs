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
    private readonly WallpaperEngine _engine;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _showTimer;
    private readonly Dictionary<WallpaperViewModel, bool> _toShow = []; // edited wallpaper → files were added
    private readonly Updater _updater;
    private readonly Func<Task> _restartToUpdate;
    private readonly IFileDialogs _dialogs;
    private readonly Previews _previews = new();

    private MonitorViewModel? _selected;
    private ScreenRect _virtualScreen;
    private bool _previewsShown;
    private double _layoutWidth, _layoutHeight;
    private bool _isPaused;
    private string? _message;
    private string? _updateText;
    private bool _checkingForUpdates;
    private int _selectedTab;

    /// <param name="restartToUpdate">Shuts the app down so the downloaded update installs, then restarts it.</param>
    /// <param name="dialogs">File and folder pickers; null: Windows' own.</param>
    public MainViewModel(WallpaperEngine engine, SettingsStore store, AppSettings settings, Dispatcher dispatcher,
        Updater updater, Func<Task> restartToUpdate, IFileDialogs? dialogs = null)
    {
        _dialogs = dialogs ?? new FileDialogs(settings);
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
        // Picked files go on the desktop a moment later, so removing or moving several in a row
        // restarts the wallpaper once.
        _showTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
        _showTimer.Tick += async (_, _) =>
        {
            _showTimer.Stop();
            try { await ShowEditedAsync(); }
            catch (Exception ex) { Log.Error("Showing the picked files failed", ex); ShowError($"Couldn't show the files: {ex.Message}"); }
        };

        AllDisplays = new AllDisplaysViewModel(settings.AllDisplays, _dialogs) { Layout = settings.Layout };
        AllDisplays.SettingChanged += (_, _) => { ScheduleSave(); CommandManager.InvalidateRequerySuggested(); RefreshPreviews(); };
        AllDisplays.FilesEdited += (_, change) => ShowSoon(AllDisplays, change);
        AllDisplays.LiveSettingChanged += (_, _) => OnSharedLiveSettingChanged();
        AllDisplays.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WallpaperViewModel.TileStatus))
                foreach (var m in Monitors)
                    m.RefreshTile();
        };

        _engine.StatusChanged += (id, status, detail) =>
            _dispatcher.BeginInvoke(() =>
            {
                if (id == WallpaperEngine.SpanId)
                {
                    if (Layout == WallpaperLayout.Span)
                        AllDisplays.SetStatus(status, detail);
                }
                else
                {
                    Monitors.FirstOrDefault(m => m.Id == id)?.SetStatus(status, detail);
                }
                RefreshSharedStatus();
                RefreshPreviews();
                CommandManager.InvalidateRequerySuggested();
            });

        _engine.PlaylistMoved += (id, position) =>
            _dispatcher.BeginInvoke(() =>
            {
                // Remember where it is, so it carries on from there after a restart.
                var saved = id == WallpaperEngine.SharedId ? _settings.AllDisplays : _settings.Monitors.GetValueOrDefault(id);
                if (saved is not null)
                {
                    saved.NowShowing = position.File;
                    saved.ShownSince = position.ShownSinceUtc;
                    ScheduleSave();
                }
                WallpaperViewModel? vm = id == WallpaperEngine.SharedId ? AllDisplays : Monitors.FirstOrDefault(m => m.Id == id);
                vm?.SetNowShowing(position);
                if (vm is AllDisplaysViewModel)
                    foreach (var m in Monitors)
                        m.RefreshTile();
                RefreshSharedStatus();
                RefreshPreviews();
            });

        Music = new MusicViewModel(engine, settings.Music, _dialogs, ScheduleSave);
        _engine.MusicChanged += state => _dispatcher.BeginInvoke(() => Music.SetState(state));
        SleepApps = new SleepAppsViewModel(settings.SleepApps, _dialogs, SaveNow);

        NextCommand = new RelayCommand(NextInPlaylist, () => Current is { IsRunningPlaylist: true });
        StartCommand = new RelayCommand(StartAsync, () => Current is { CanStart: true });
        StopCommand = new RelayCommand(StopAsync, () => Current?.IsRunning == true || Current?.Status == WallpaperStatus.Error);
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

    /// <summary>The wallpaper of the "same on all" and "one across all" layouts.</summary>
    public AllDisplaysViewModel AllDisplays { get; }

    /// <summary>Background music.</summary>
    public MusicViewModel Music { get; }

    /// <summary>Apps ZWallpaper sleeps for while they're open (Settings tab).</summary>
    public SleepAppsViewModel SleepApps { get; }

    public MonitorViewModel? SelectedMonitor
    {
        get => _selected;
        set
        {
            // The ListBox briefly sets null while the monitor list is rebuilt; ignore that.
            if (value is null && Monitors.Count > 0)
                return;
            if (!SetProperty(ref _selected, value))
                return;
            OnPropertyChanged(nameof(Current));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>What the settings panel shows and the buttons act on: the selected display, or all of them.</summary>
    public WallpaperViewModel? Current => Layout == WallpaperLayout.PerDisplay ? SelectedMonitor : AllDisplays;

    public double LayoutWidth { get => _layoutWidth; private set => SetProperty(ref _layoutWidth, value); }
    public double LayoutHeight { get => _layoutHeight; private set => SetProperty(ref _layoutHeight, value); }

    // ---- Layout: different on each display, the same on all, or one across all ------------------
    public WallpaperLayout Layout => _settings.Layout;

    public bool IsPerDisplay { get => Layout == WallpaperLayout.PerDisplay; set { if (value) _ = SwitchLayoutAsync(WallpaperLayout.PerDisplay); } }
    public bool IsDuplicate { get => Layout == WallpaperLayout.Duplicate; set { if (value) _ = SwitchLayoutAsync(WallpaperLayout.Duplicate); } }
    public bool IsSpan { get => Layout == WallpaperLayout.Span; set { if (value) _ = SwitchLayoutAsync(WallpaperLayout.Span); } }

    /// <summary>Only worth showing with several displays (or to get back from a shared layout).</summary>
    public bool ShowLayoutChoice => Monitors.Count > 1 || Layout != WallpaperLayout.PerDisplay;

    public string LayoutHint => Layout switch
    {
        WallpaperLayout.Duplicate => "Every display shows the wallpaper below",
        WallpaperLayout.Span => "The wallpaper below stretches across all displays",
        _ => "Click a display to set it up",
    };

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

    /// <summary>Wallpaper, Music or Settings: the window opens again on the last one.</summary>
    public int SelectedTab { get => _selectedTab; set => SetProperty(ref _selectedTab, value); }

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

    public string VersionText => AppInfo.IsDevBuild ? $"Version {AppInfo.Version} · dev build" : $"Version {AppInfo.Version}";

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

    public RelayCommand NextCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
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
        var monitors = MonitorManager.GetMonitors();
        var details = MonitorManager.GetDetails(monitors);

        Monitors.Clear();
        foreach (var info in monitors)
        {
            if (existing.TryGetValue(info.Id, out var vm))
            {
                Monitors.Add(vm.Update(info, details.GetValueOrDefault(info.Id)));
                continue;
            }
            vm = new MonitorViewModel(info, details.GetValueOrDefault(info.Id), _settings.For(info.Id), _dialogs);
            vm.SettingChanged += (_, _) => { ScheduleSave(); CommandManager.InvalidateRequerySuggested(); RefreshPreviews(); };
            vm.LiveSettingChanged += (s, _) => OnLiveSettingChanged((MonitorViewModel)s!);
            vm.FilesEdited += (s, change) => ShowSoon((MonitorViewModel)s!, change);
            vm.ShowShared(Layout == WallpaperLayout.PerDisplay ? null : AllDisplays, Layout == WallpaperLayout.Span);
            Monitors.Add(vm);
        }

        _virtualScreen = MonitorManager.GetVirtualScreen();
        AllDisplays.SetArea(_virtualScreen);
        LayoutMonitors(_virtualScreen);
        _selected = null;
        SelectedMonitor = Monitors.FirstOrDefault(m => m.Id == selectedId) ?? Monitors.FirstOrDefault();
        OnPropertyChanged(nameof(ShowLayoutChoice));
        RefreshPreviews();
    }

    /// <summary>Scales the real monitor arrangement down into the "Displays" map.</summary>
    private void LayoutMonitors(ScreenRect virtualScreen)
    {
        const double maxWidth = 640, maxHeight = 200, gap = 6;
        double scale = Math.Min(maxWidth / virtualScreen.Width, maxHeight / virtualScreen.Height);
        foreach (var m in Monitors)
        {
            var b = m.Info.Bounds;
            m.Place((b.Left - virtualScreen.Left) * scale + gap / 2, (b.Top - virtualScreen.Top) * scale + gap / 2,
                Math.Max(0, b.Width * scale - gap), Math.Max(0, b.Height * scale - gap), scale, virtualScreen);
        }
        LayoutWidth = virtualScreen.Width * scale;
        LayoutHeight = virtualScreen.Height * scale;
    }

    public async Task OnDisplaysChangedAsync()
    {
        Log.Info("Display settings changed");
        RefreshMonitors();
        await _engine.ReconcileAsync(); // spanned and duplicated wallpapers follow the new monitors
    }

    // ---- Previews in the displays map -------------------------------------------------------------
    /// <summary>
    /// The window is open: the tiles show what each display shows. Only then, since a video's preview
    /// costs a frame decode, and a playlist can move on every few seconds.
    /// </summary>
    public bool PreviewsShown
    {
        get => _previewsShown;
        set
        {
            if (_previewsShown == value)
                return;
            _previewsShown = value;
            if (value)
                RefreshPreviews();
            else
            {
                foreach (var m in Monitors)
                    m.ClearPreview();
                _previews.Clear();
            }
        }
    }

    private void RefreshPreviews()
    {
        if (!_previewsShown)
            return;
        foreach (var m in Monitors)
        {
            WallpaperViewModel shown = Layout == WallpaperLayout.PerDisplay ? m : AllDisplays;
            var area = Layout == WallpaperLayout.Span ? _virtualScreen : m.Info.Bounds;
            bool running = Layout == WallpaperLayout.Span ? AllDisplays.IsRunning : m.IsRunning;
            _ = m.ShowPreviewAsync(_previews, shown.PreviewPath, shown.Fit, area, dim: !running);
        }
    }

    // ---- Startup ------------------------------------------------------------------------------
    /// <summary>Starts the wallpapers that were running when the app last closed.</summary>
    public async Task RestoreAsync()
    {
        // Right after sign-in, explorer may still be building the desktop.
        for (int i = 0; i < 30 && !DesktopHost.IsShellReady(); i++)
            await Task.Delay(1000);

        // Playlists carry on with the file they were showing.
        foreach (var (id, saved) in _settings.Monitors.Append(new(WallpaperEngine.SharedId, _settings.AllDisplays)))
            if (saved.Items is { Count: > 0 } && saved.NowShowing is { } file && saved.ShownSince is { } since)
                _engine.ResumePlaylist(id, file, since);

        // The layout first, so per-display wallpapers don't start only to be replaced.
        var shared = _settings.AllDisplays;
        await _engine.SetLayoutAsync(Layout, shared.Active ? Startable(AllDisplays, shared.ToWallpaperSettings()) : null);

        foreach (var (id, saved) in _settings.Monitors)
        {
            if (!saved.Active || saved.ToWallpaperSettings() is not { } settings)
                continue;
            var vm = Monitors.FirstOrDefault(m => m.Id == id);
            if (Startable(Layout == WallpaperLayout.PerDisplay ? vm : null, settings) is null)
                continue;
            // Monitors that aren't connected right now start automatically when they are.
            await _engine.SetAsync(id, settings);
        }

        await Music.RestoreAsync();
    }

    /// <summary>
    /// The settings if the file (or for a playlist, any of its files and folders) is still there;
    /// otherwise null, and <paramref name="vm"/> says so.
    /// </summary>
    private static WallpaperSettings? Startable(WallpaperViewModel? vm, WallpaperSettings? settings)
    {
        if (settings is null)
            return null;
        if (settings.Playlist is { } playlist)
        {
            if (playlist.Items.Any(p => File.Exists(p) || Directory.Exists(p)))
                return settings;
            vm?.SetStatus(WallpaperStatus.Error, "None of the playlist's files and folders exist anymore");
            return null;
        }
        if (File.Exists(settings.Path))
            return settings;
        vm?.SetStatus(WallpaperStatus.Error, $"File not found: {settings.Path}");
        return null;
    }

    // ---- Commands -------------------------------------------------------------------------------
    /// <summary>
    /// Files dropped on the window: videos and pictures become the wallpaper being edited, songs the
    /// music. A dropped folder goes to whichever it has more of.
    /// </summary>
    public void DropFiles(IReadOnlyList<string> paths)
    {
        var media = new List<string>();
        var songs = new List<string>();
        var other = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
                (IsMusicFolder(path) ? songs : media).Add(path);
            else if (MediaFiles.IsAudio(path))
                songs.Add(path);
            else if (MediaFiles.IsSupported(path))
                media.Add(path);
            else
                other.Add(path);
        }

        if (media.Count > 0 && Current is { } wp)
            wp.Files.Set(media);
        if (songs.Count > 0)
            Music.Songs.Set(songs);
        Message = other.Count == 0 ? null
            : $"\"{Path.GetFileName(other[0])}\" isn't a video, picture or song. Videos: {string.Join(" ", MediaFiles.VideoExtensions)}. " +
              $"Pictures: {string.Join(" ", MediaFiles.ImageExtensions)}. Music: {string.Join(" ", MediaFiles.AudioExtensions)}";
        ScheduleSave();
    }

    private static bool IsMusicFolder(string folder)
    {
        var some = MediaFiles.Expand([folder], f => MediaFiles.IsAudio(f) || MediaFiles.IsSupported(f), max: 200);
        return some.Count(MediaFiles.IsAudio) > some.Count(MediaFiles.IsSupported);
    }

    private void NextInPlaylist()
    {
        if (Current is { } wp)
            _engine.NextInPlaylist(wp is MonitorViewModel m ? m.Id : WallpaperEngine.SharedId);
    }

    private Task StartAsync() => Current is { } wp ? ShowAsync(wp, unpause: true) : Task.CompletedTask;

    /// <summary>
    /// Its files changed. Picked or dropped files go on the desktop in a moment; removing or moving
    /// some updates a wallpaper that's on, and with none left it comes off.
    /// </summary>
    private void ShowSoon(WallpaperViewModel wp, PlaylistChange change)
    {
        _toShow[wp] = _toShow.GetValueOrDefault(wp) || change.Added;
        _showTimer.Stop();
        _showTimer.Start();
    }

    private async Task ShowEditedAsync()
    {
        var edited = _toShow.ToList();
        _toShow.Clear();
        foreach (var (wp, added) in edited)
        {
            // A display's own wallpaper only shows in the "different on each" layout, the shared one only in the others.
            if ((wp is MonitorViewModel) != (Layout == WallpaperLayout.PerDisplay))
                continue;
            bool on = (wp is MonitorViewModel m ? _settings.For(m.Id) : _settings.AllDisplays).Active;
            if (!wp.HasFile)
            {
                if (on || wp.Status == WallpaperStatus.Error)
                    await StopAsync(wp);
            }
            else if (added || on)
                await ShowAsync(wp, unpause: added);
        }
    }

    /// <summary>Puts the wallpaper's files on the desktop (in place of what it showed).</summary>
    private async Task ShowAsync(WallpaperViewModel wp, bool unpause)
    {
        if (unpause && IsPaused)
            TogglePause();
        if (wp is MonitorViewModel m)
            await StartDisplayAsync(m);
        else
            await StartSharedAsync();
    }

    private async Task StartDisplayAsync(MonitorViewModel m)
    {
        if (Startable(m, m.ToSettings()) is not { } settings)
            return;
        var saved = _settings.For(m.Id);
        CarryOn(m.Id, saved, settings);
        m.SaveTo(saved);
        saved.Active = true;
        SaveNow();
        m.RefreshRunning();
        await _engine.SetAsync(m.Id, settings);
    }

    private async Task StartSharedAsync()
    {
        if (Startable(AllDisplays, AllDisplays.ToSettings()) is not { } settings)
            return;
        CarryOn(WallpaperEngine.SharedId, _settings.AllDisplays, settings);
        AllDisplays.SaveTo(_settings.AllDisplays);
        _settings.AllDisplays.Active = true;
        SaveNow();
        AllDisplays.RefreshRunning();
        await _engine.SetLayoutAsync(Layout, settings);
    }

    /// <summary>
    /// Files added to (or taken out of) a running wallpaper: the playlist carries on with the file on
    /// screen rather than starting over, if that one is still in it.
    /// </summary>
    private void CarryOn(string playlistId, MonitorSettings running, WallpaperSettings next)
    {
        if (!running.Active || next.Playlist is not { } playlist)
            return;
        var items = running.GetItems();
        if (items.Count == 0 || items.SequenceEqual(playlist.Items, StringComparer.OrdinalIgnoreCase))
            return; // same files: the engine keeps the run going by itself
        if (running.Items is { Count: > 0 } && running.NowShowing is { } file && running.ShownSince is { } since)
            _engine.ResumePlaylist(playlistId, file, since);
        else if (running.Items is null && running.FilePath is { } single)
            _engine.ResumePlaylist(playlistId, single, DateTime.UtcNow);
    }

    private Task StopAsync() => Current is { } wp ? StopAsync(wp) : Task.CompletedTask;

    private async Task StopAsync(WallpaperViewModel wp)
    {
        if (wp is MonitorViewModel m)
        {
            _settings.For(m.Id).Active = false;
            SaveNow();
            await _engine.SetAsync(m.Id, null);
        }
        else
        {
            _settings.AllDisplays.Active = false;
            SaveNow();
            await _engine.SetLayoutAsync(Layout, null);
        }
        if (wp.Status == WallpaperStatus.Error)
            wp.SetStatus(WallpaperStatus.Stopped, null);
    }

    private async Task StopAllAsync()
    {
        foreach (var saved in _settings.Monitors.Values)
            saved.Active = false;
        _settings.AllDisplays.Active = false;
        Music.MarkStopped();
        SaveNow();
        await _engine.StopAllAsync();
        foreach (var wp in Monitors.Cast<WallpaperViewModel>().Append(AllDisplays).Where(w => w.Status == WallpaperStatus.Error))
            wp.SetStatus(WallpaperStatus.Stopped, null);
    }

    /// <summary>
    /// Switches the layout right away. The first time a shared layout is picked, it starts from the
    /// selected display's wallpaper (running if that one was), so one click spreads it over every display.
    /// </summary>
    private async Task SwitchLayoutAsync(WallpaperLayout layout)
    {
        if (Layout == layout)
            return;
        Log.Info($"Layout: {layout}");
        _settings.Layout = layout;
        AllDisplays.Layout = layout;
        AllDisplays.SetStatus(WallpaperStatus.Stopped, null); // the engine reports the new state

        var shared = _settings.AllDisplays;
        if (layout != WallpaperLayout.PerDisplay && !AllDisplays.HasFile
            && (SelectedMonitor is { HasFile: true } ? SelectedMonitor : Monitors.FirstOrDefault(m => m.HasFile)) is { } source)
        {
            AllDisplays.CopyFrom(source);
            AllDisplays.SaveTo(shared);
            shared.Active = _settings.For(source.Id).Active;
        }

        foreach (var m in Monitors)
            m.ShowShared(layout == WallpaperLayout.PerDisplay ? null : AllDisplays, spanned: layout == WallpaperLayout.Span);
        OnPropertyChanged(nameof(IsPerDisplay));
        OnPropertyChanged(nameof(IsDuplicate));
        OnPropertyChanged(nameof(IsSpan));
        OnPropertyChanged(nameof(Layout));
        OnPropertyChanged(nameof(LayoutHint));
        OnPropertyChanged(nameof(ShowLayoutChoice));
        OnPropertyChanged(nameof(Current));
        CommandManager.InvalidateRequerySuggested();
        SaveNow();

        RefreshPreviews();

        var sharedSettings = layout != WallpaperLayout.PerDisplay && shared.Active
            ? Startable(AllDisplays, shared.ToWallpaperSettings())
            : null;
        await _engine.SetLayoutAsync(layout, sharedSettings);
        RefreshSharedStatus();
        RefreshPreviews();
    }

    /// <summary>"Same on all": the panel's status sums up the copies running on each display.</summary>
    private void RefreshSharedStatus()
    {
        if (Layout != WallpaperLayout.Duplicate)
            return;
        var shown = Monitors.Where(m => m.Status != WallpaperStatus.Stopped).ToList();
        var overall =
            shown.Count == 0 ? WallpaperStatus.Stopped
            : shown.Any(m => m.Status == WallpaperStatus.Error) ? WallpaperStatus.Error
            : shown.Any(m => m.Status == WallpaperStatus.Starting) ? WallpaperStatus.Starting
            : shown.Any(m => m.Status == WallpaperStatus.Playing) ? WallpaperStatus.Playing
            : WallpaperStatus.Paused;
        // One line when every display shows the same; otherwise a line each ("Display 2:  Paused  ·  an app is fullscreen").
        var text = shown.Count == 0 ? null
            : shown.All(m => m.Status == shown[0].Status && m.StatusDetail == shown[0].StatusDetail && m.Status == WallpaperStatus.Playing)
                ? shown[0].StatusDetail
                : string.Join("\n", shown.Select(m =>
                    $"Display {m.Number}:  {WallpaperViewModel.Describe(m.Status, m.StatusDetail, AllDisplays.ShowsImage)}"));
        AllDisplays.SetPerDisplayStatus(overall, text);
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
        if (m.ToSettings() is not { } settings || !_engine.IsActive(m.Id))
            return;
        _engine.UpdateLive(m.Id, Playing(_settings.For(m.Id), settings));
    }

    private void OnSharedLiveSettingChanged()
    {
        if (Layout == WallpaperLayout.PerDisplay || !_settings.AllDisplays.Active || AllDisplays.ToSettings() is not { } settings)
            return;
        _engine.UpdateSharedLive(Playing(_settings.AllDisplays, settings));
    }

    /// <summary>
    /// The new fit, sound, speed and timing, for the files that are actually playing (the saved ones):
    /// a changed file list takes over a moment later (<see cref="ShowSoon"/>).
    /// </summary>
    private static WallpaperSettings Playing(MonitorSettings saved, WallpaperSettings edited)
    {
        var items = saved.GetItems();
        if (items.Count == 0)
            return edited;
        var playing = edited with { Path = items[0], Playlist = null };
        return saved.Items is { Count: > 0 }
            ? playing with { Playlist = new Playlist(items.ToList(), edited.Playlist?.ChangeSeconds ?? saved.ChangeSeconds,
                edited.Playlist?.Shuffle ?? saved.Shuffle) }
            : playing;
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
            SaveWallpaper(m, _settings.For(m.Id));
        SaveWallpaper(AllDisplays, _settings.AllDisplays);
        _store.Save(_settings);
    }

    /// <summary>While a wallpaper runs, the saved files are the ones playing, not ones just picked and about to replace them.</summary>
    private static void SaveWallpaper(WallpaperViewModel vm, MonitorSettings saved)
    {
        var playingPath = saved.Active ? saved.FilePath : null;
        var playingItems = saved.Items;
        vm.SaveTo(saved);
        if (playingPath is not null)
        {
            saved.FilePath = playingPath;
            saved.Items = playingItems;
        }
    }
}
