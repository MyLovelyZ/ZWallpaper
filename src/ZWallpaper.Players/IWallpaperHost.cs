using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.Players;

/// <summary>
/// What <see cref="WallpaperEngine"/> needs from Windows: monitors, covering windows, and starting
/// wallpapers. <see cref="DesktopWallpaperHost"/> is the real one; tests use a fake.
/// </summary>
internal interface IWallpaperHost : IDisposable
{
    IReadOnlyList<MonitorInfo> GetMonitors();

    /// <summary>Visible app windows that cover (or are maximized on) any of <paramref name="areas"/>, top-most first.</summary>
    IReadOnlyList<FullscreenWindow> FindCovering(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized);

    /// <summary>Explorer's desktop exists (it doesn't for a moment after explorer.exe restarts).</summary>
    bool IsShellReady();

    /// <param name="beforeLoad">Called before the file starts loading: subscribe to events here so none are missed.</param>
    Task<IWallpaper> StartAsync(MonitorInfo monitor, WallpaperSettings settings, Action<IWallpaper> beforeLoad);

    /// <summary>Wallpapers were stopped: let Windows redraw its own wallpaper where needed.</summary>
    Task AfterStoppedAsync();

    /// <summary>Explorer restarted: find the desktop windows again before the next start.</summary>
    void ResetDesktop();

    /// <summary>
    /// Starts background music: <paramref name="files"/> (shuffled if the settings say so), starting with
    /// the one at <paramref name="start"/>, and round again after the last.
    /// </summary>
    /// <param name="beforeLoad">Called before the first file loads: subscribe to events here so none are missed.</param>
    IMusicPlayer StartMusic(IReadOnlyList<string> files, int start, MusicSettings settings, bool paused,
        Action<IMusicPlayer> beforeLoad);
}

/// <summary>Background music, as the engine sees it. See <see cref="MusicPlayer"/>.</summary>
internal interface IMusicPlayer : IDisposable
{
    MusicSettings Settings { get; }

    /// <summary>Every song, in name order.</summary>
    IReadOnlyList<string> Files { get; }

    /// <summary>The song playing (or paused) now, and its place in the playing order (1-based); null before the first one opens.</summary>
    string? NowPlaying { get; }
    int Number { get; }

    bool IsPaused { get; }

    /// <summary>Why the engine paused it automatically (e.g. "Game is fullscreen"), or null.</summary>
    string? AutoPauseReason { get; set; }

    /// <summary>The next song started (or the first one).</summary>
    event Action<IMusicPlayer>? TrackChanged;

    /// <summary>Nothing in the list could be played; the player has stopped.</summary>
    event Action<IMusicPlayer, string>? Failed;

    void SetVolume(int volume);
    void SetPaused(bool paused);

    /// <summary>Shuffles the songs after the current one, or puts them back in order. The current song carries on.</summary>
    void SetShuffle(bool shuffle);

    /// <summary>Skips to the next song now.</summary>
    void Next();
}

/// <summary>One running wallpaper, as the engine sees it. See <see cref="VideoWallpaper"/> and <see cref="ImageWallpaper"/>.</summary>
internal interface IWallpaper : IAsyncDisposable
{
    /// <summary>The monitor it's on, or <see cref="WallpaperEngine.SpanId"/> when it spans all of them.</summary>
    string MonitorId { get; }
    ScreenRect Bounds { get; }
    WallpaperSettings Settings { get; }

    /// <summary>What's on screen, e.g. "3840×2160 · H264 · 60 fps · GPU decoding"; null until it is.</summary>
    string? Summary { get; }

    /// <summary>A still image: nothing runs, so the engine never pauses or unloads it.</summary>
    bool IsStatic { get; }

    bool IsPaused { get; }
    bool IsSuspended { get; }

    /// <summary>Why the engine paused this automatically (e.g. "Chrome is fullscreen"), or null.</summary>
    string? AutoPauseReason { get; set; }

    /// <summary>Since when the wallpaper has been out of sight in a way that allows unloading it, or null.</summary>
    DateTime? HiddenSince { get; set; }

    /// <summary>When reloading the player last failed, to retry slowly instead of on every check.</summary>
    DateTime? ReloadFailedAt { get; set; }

    event Action<IWallpaper>? Started;
    event Action<IWallpaper, string>? Failed;
    event Action<IWallpaper>? Lost;

    /// <summary>A video that doesn't loop (<see cref="WallpaperSettings.Loop"/>) played to its end. Never for images.</summary>
    event Action<IWallpaper>? Ended;

    void Apply(WallpaperSettings settings);
    void SetPaused(bool paused);
    void Suspend();
    void Resume(bool paused);
    Task MoveAsync(ScreenRect bounds);
    void CheckAlive();
    double? ReadSpeed();
}

/// <summary>The real desktop: explorer's wallpaper layer, mpv for videos, GDI for images, one GPU per monitor.</summary>
internal sealed class DesktopWallpaperHost : IWallpaperHost
{
    private readonly DesktopThread _thread = new();
    private readonly SemaphoreSlim _locate = new(1, 1);
    private DesktopHost? _host;

    public IReadOnlyList<MonitorInfo> GetMonitors() => MonitorManager.GetMonitors();

    public IReadOnlyList<FullscreenWindow> FindCovering(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized) =>
        FullscreenDetector.Find(areas, includeMaximized);

    public bool IsShellReady() => DesktopHost.IsShellReady();

    public async Task<IWallpaper> StartAsync(MonitorInfo monitor, WallpaperSettings settings, Action<IWallpaper> beforeLoad)
    {
        var host = await GetHostAsync();
        var where = monitor.Id == WallpaperEngine.SpanId ? "all displays" : monitor.DeviceName;
        if (settings.IsImage)
        {
            var image = await ImageWallpaper.StartAsync(_thread, host, monitor.Id, monitor.Bounds, settings, beforeLoad);
            Log.Info($"Showing {settings.Path} ({image.Summary}) on {where} {monitor.Bounds}, fit: {settings.Fit}");
            return image;
        }

        // Spanning: one window over every display, rendered on the main display's GPU.
        var gpu = GpuAdapters.AdapterFor(monitor.DeviceName);
        var wp = await VideoWallpaper.StartAsync(_thread, host, monitor.Id, monitor.Bounds, settings, Log.Info,
            beforeLoad: beforeLoad, gpu: gpu);
        Log.Info($"Started {settings.Path} on {where} {monitor.Bounds}, GPU: {gpu ?? "system default"}");
        return wp;
    }

    public IMusicPlayer StartMusic(IReadOnlyList<string> files, int start, MusicSettings settings, bool paused,
        Action<IMusicPlayer> beforeLoad)
    {
        var music = MusicPlayer.Start(files, start, settings, paused, beforeLoad, Log.Info);
        Log.Info($"Music: {files.Count} song(s), starting with {files[start]}{(settings.Shuffle ? ", shuffled" : "")}");
        return music;
    }

    public Task AfterStoppedAsync() =>
        _host?.Layout == DesktopLayout.Legacy ? _thread.InvokeAsync(DesktopHost.RefreshWallpaper) : Task.CompletedTask;

    public void ResetDesktop() => _host = null;

    private async Task<DesktopHost> GetHostAsync()
    {
        await _locate.WaitAsync();
        try
        {
            if (_host is { IsAlive: true } host)
                return host;
            _host = await _thread.InvokeAsync(() => DesktopHost.Locate(Log.Info));
            Log.Info(_host.Describe());
            return _host;
        }
        finally
        {
            _locate.Release();
        }
    }

    public void Dispose() => _thread.Dispose();
}
