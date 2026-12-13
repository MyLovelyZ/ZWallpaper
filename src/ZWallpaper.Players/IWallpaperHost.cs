using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Mpv;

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
    Task<IWallpaper> StartAsync(MonitorInfo monitor, VideoSettings settings, Action<IWallpaper> beforeLoad);

    /// <summary>Wallpapers were stopped: let Windows redraw its own wallpaper where needed.</summary>
    Task AfterStoppedAsync();

    /// <summary>Explorer restarted: find the desktop windows again before the next start.</summary>
    void ResetDesktop();
}

/// <summary>One running wallpaper, as the engine sees it. See <see cref="VideoWallpaper"/>.</summary>
internal interface IWallpaper : IAsyncDisposable
{
    string MonitorId { get; }
    ScreenRect Bounds { get; }
    VideoSettings Settings { get; }
    MpvVideoInfo? Info { get; }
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

    void Apply(VideoSettings settings);
    void SetPaused(bool paused);
    void Suspend();
    void Resume(bool paused);
    Task MoveAsync(ScreenRect bounds);
    void CheckAlive();
    double? ReadSpeed();
}

/// <summary>The real desktop: explorer's wallpaper layer, mpv, one GPU per monitor.</summary>
internal sealed class DesktopWallpaperHost : IWallpaperHost
{
    private readonly DesktopThread _thread = new();
    private readonly SemaphoreSlim _locate = new(1, 1);
    private DesktopHost? _host;

    public IReadOnlyList<MonitorInfo> GetMonitors() => MonitorManager.GetMonitors();

    public IReadOnlyList<FullscreenWindow> FindCovering(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized) =>
        FullscreenDetector.Find(areas, includeMaximized);

    public bool IsShellReady() => DesktopHost.IsShellReady();

    public async Task<IWallpaper> StartAsync(MonitorInfo monitor, VideoSettings settings, Action<IWallpaper> beforeLoad)
    {
        var host = await GetHostAsync();
        var gpu = GpuAdapters.AdapterFor(monitor.DeviceName);
        var wp = await VideoWallpaper.StartAsync(_thread, host, monitor.Id, monitor.Bounds, settings, Log.Info,
            beforeLoad: beforeLoad, gpu: gpu);
        Log.Info($"Started {settings.Path} on {monitor.DeviceName} {monitor.Bounds}, GPU: {gpu ?? "system default"}");
        return wp;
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
