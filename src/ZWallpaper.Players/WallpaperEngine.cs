using System.Collections.Concurrent;
using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.Players;

public enum WallpaperStatus { Stopped, Starting, Playing, Paused, Error }

/// <summary>
/// Runs wallpapers on monitors. Callers say what they <em>want</em> per monitor
/// (<see cref="SetAsync"/>); the engine makes reality match, now and whenever monitors change
/// (<see cref="ReconcileAsync"/>) or explorer.exe restarts.
/// All public members are safe to call from any thread. Events are raised on background threads.
/// </summary>
public sealed class WallpaperEngine : IAsyncDisposable
{
    private readonly DesktopThread _thread = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, VideoSettings> _wanted = new();
    private readonly ConcurrentDictionary<string, VideoWallpaper> _active = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _fullscreenWatch;
    private DesktopHost? _host;
    private volatile bool _paused;
    private volatile bool _pauseWhenFullscreen = true;
    private volatile bool _pauseWhenMaximized = true;
    private volatile bool _sessionLocked;
    private volatile bool _disposed;

    public WallpaperEngine()
    {
        _fullscreenWatch = Task.Run(() => WatchFullscreenAsync(_stop.Token));
    }

    /// <summary>(monitorId, status, detail). Detail is the video info when playing, or the error message.</summary>
    public event Action<string, WallpaperStatus, string?>? StatusChanged;

    /// <summary>Paused by the user ("Pause all").</summary>
    public bool IsPaused => _paused;

    /// <summary>Pause a monitor's wallpaper while a fullscreen app covers that monitor.</summary>
    public bool PauseWhenFullscreen { get => _pauseWhenFullscreen; set => _pauseWhenFullscreen = value; }

    /// <summary>Pause a monitor's wallpaper while an app is maximized on that monitor.</summary>
    public bool PauseWhenMaximized { get => _pauseWhenMaximized; set => _pauseWhenMaximized = value; }

    /// <summary>The Windows session is locked: nobody can see the desktop, so everything pauses.</summary>
    public bool SessionLocked { get => _sessionLocked; set => _sessionLocked = value; }

    public bool IsActive(string monitorId) => _active.ContainsKey(monitorId);

    /// <summary>Plays <paramref name="settings"/> on the monitor, or stops it when null.</summary>
    public async Task SetAsync(string monitorId, VideoSettings? settings)
    {
        if (settings is null)
            _wanted.TryRemove(monitorId, out _);
        else
            _wanted[monitorId] = settings;
        await ReconcileAsync();
    }

    /// <summary>
    /// Fast path for live tweaks (volume slider, fit mode): updates a running wallpaper in place.
    /// Does nothing if that monitor isn't playing.
    /// </summary>
    public void UpdateLive(string monitorId, VideoSettings settings)
    {
        if (!_active.TryGetValue(monitorId, out var wp))
            return;
        _wanted[monitorId] = settings;
        try
        {
            double oldSpeed = wp.Settings.Speed;
            lock (wp)
            {
                wp.Apply(settings);
                RaiseStatus(wp); // refresh the "· 0.5× speed" part of the status
            }
            if (oldSpeed != settings.Speed)
                Log.Info($"Speed on {monitorId}: {settings.Speed:0.##}x requested, mpv reports {wp.ReadSpeed():0.##}x");
        }
        catch (Exception ex) { Log.Error($"Live update failed on {monitorId}", ex); }
    }

    public async Task StopAllAsync()
    {
        _wanted.Clear();
        await ReconcileAsync();
    }

    /// <summary>"Pause all" / "Resume all". Fullscreen auto-pause still applies on top.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        foreach (var wp in _active.Values)
            UpdatePause(wp, wp.AutoPauseReason, forceStatus: true);
    }

    /// <summary>
    /// Every 750 ms: is a fullscreen (or maximized) app hiding a monitor with a wallpaper? Then pause
    /// that one. Polling is simple and cheap (one EnumWindows), and catches every way of going fullscreen.
    /// Option changes take effect on the next tick.
    /// </summary>
    private async Task WatchFullscreenAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(750));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var active = _active.Values.ToArray();
                if (active.Length == 0)
                    continue;
                try
                {
                    foreach (var wp in active)
                        wp.CheckAlive(); // explorer restarted under us? (backstop for WM_DESTROY)

                    bool locked = _sessionLocked, fs = _pauseWhenFullscreen, max = _pauseWhenMaximized;
                    var covering = !locked && (fs || max)
                        ? FullscreenDetector.Find(active.Select(w => w.Bounds).ToArray(), includeMaximized: max)
                        : [];
                    foreach (var wp in active)
                    {
                        var reason = locked
                            ? "Paused while the PC is locked"
                            : covering.FirstOrDefault(w => w.Covers(wp.Bounds) && (w.IsMaximized ? max : fs))?.Describe();
                        UpdatePause(wp, reason); // no-op unless something changed
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Fullscreen check failed", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Applies "paused = user paused OR auto-paused" to one wallpaper, and reports changes.</summary>
    private void UpdatePause(VideoWallpaper wp, string? autoReason, bool forceStatus = false)
    {
        lock (wp)
        {
            bool reasonChanged = wp.AutoPauseReason != autoReason;
            wp.AutoPauseReason = autoReason;
            bool shouldPause = _paused || autoReason is not null;
            bool stateChanged = wp.IsPaused != shouldPause;
            if (!reasonChanged && !stateChanged && !forceStatus)
                return;

            if (stateChanged)
            {
                try { wp.SetPaused(shouldPause); }
                catch (ObjectDisposedException) { return; } // stopped meanwhile
                catch (Exception ex) { Log.Error("Pause failed", ex); return; }
            }
            if (reasonChanged)
                Log.Info(autoReason is null ? $"Auto-pause ended on {wp.MonitorId}" : $"Auto-paused {wp.MonitorId}: {autoReason}");
            RaiseStatus(wp);
        }
    }

    private void RaiseStatus(VideoWallpaper wp)
    {
        if (wp.IsPaused)
            Raise(wp.MonitorId, WallpaperStatus.Paused, _paused ? null : wp.AutoPauseReason);
        else if (wp.Info is not null) // otherwise it hasn't started yet; Started will report it
        {
            double speed = wp.Settings.Speed;
            var detail = Math.Abs(speed - 1.0) < 0.001 ? wp.Info.Summary : $"{wp.Info.Summary} · {speed:0.##}× speed";
            Raise(wp.MonitorId, WallpaperStatus.Playing, detail);
        }
    }

    /// <summary>Makes the running wallpapers match the wanted ones on the monitors connected right now.</summary>
    public async Task ReconcileAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
                return;

            var monitors = MonitorManager.GetMonitors().ToDictionary(m => m.Id);
            bool stoppedAny = false;

            // 1. Stop what is no longer wanted, or whose monitor was unplugged.
            foreach (var (id, wp) in _active.ToArray())
            {
                if (_wanted.ContainsKey(id) && monitors.ContainsKey(id))
                    continue;
                _active.TryRemove(id, out _);
                await wp.DisposeAsync();
                stoppedAny = true;
                Raise(id, WallpaperStatus.Stopped, null);
            }

            // 2. Start or update what is wanted on connected monitors.
            foreach (var (id, settings) in _wanted.ToArray())
            {
                if (!monitors.TryGetValue(id, out var monitor))
                    continue; // not connected right now; will start when it comes back

                try
                {
                    if (_active.TryGetValue(id, out var wp))
                    {
                        if (wp.Bounds != monitor.Bounds)
                            await wp.MoveAsync(monitor.Bounds);
                        if (wp.Settings != settings)
                            lock (wp)
                                wp.Apply(settings);
                        continue;
                    }

                    Raise(id, WallpaperStatus.Starting, null);
                    var host = await GetHostAsync();
                    var gpu = GpuAdapters.AdapterFor(monitor.DeviceName);
                    wp = await VideoWallpaper.StartAsync(_thread, host, id, monitor.Bounds, settings, Log.Info, gpu: gpu,
                        beforeLoad: w =>
                        {
                            w.Started += RaiseStatus;
                            w.Failed += (x, error) => Raise(x.MonitorId, WallpaperStatus.Error, $"Can't play this file ({error})");
                            w.Lost += OnLost;
                            if (_paused)
                                UpdatePause(w, autoReason: null);
                        });
                    _active[id] = wp;
                    Log.Info($"Started {settings.Path} on {monitor.DeviceName} {monitor.Bounds}, GPU: {gpu ?? "system default"}");
                }
                catch (DllNotFoundException)
                {
                    Raise(id, WallpaperStatus.Error, "libmpv-2.dll is missing next to ZWallpaper.exe");
                }
                catch (Exception ex)
                {
                    Log.Error($"Could not start wallpaper on {monitor.DeviceName}", ex);
                    Raise(id, WallpaperStatus.Error, ex.Message);
                }
            }

            if (stoppedAny && _host?.Layout == DesktopLayout.Legacy)
                await _thread.InvokeAsync(DesktopHost.RefreshWallpaper);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<DesktopHost> GetHostAsync()
    {
        if (_host is { IsAlive: true })
            return _host;
        _host = await _thread.InvokeAsync(() => DesktopHost.Locate(Log.Info));
        Log.Info(_host.Describe());
        return _host;
    }

    /// <summary>Our window vanished (explorer restarted): drop it and re-attach once the desktop is back.</summary>
    private void OnLost(VideoWallpaper lost) => _ = Task.Run(async () =>
    {
        try { await RecoverAsync(lost); }
        catch (Exception ex) { Log.Error($"Re-attaching on {lost.MonitorId} failed", ex); }
    });

    private async Task RecoverAsync(VideoWallpaper lost)
    {
        Log.Info($"Wallpaper window on {lost.MonitorId} was destroyed; re-attaching");
        Raise(lost.MonitorId, WallpaperStatus.Starting, "Desktop was reset, re-attaching…");

        await _gate.WaitAsync();
        try
        {
            if (_active.TryGetValue(lost.MonitorId, out var current) && current == lost)
                _active.TryRemove(lost.MonitorId, out _);
            _host = null;
        }
        finally
        {
            _gate.Release();
        }
        await lost.DisposeAsync();

        for (int attempt = 0; attempt < 10 && !_disposed; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (!_wanted.ContainsKey(lost.MonitorId))
                return; // the user stopped it meanwhile
            if (!DesktopHost.IsShellReady())
                continue;
            await ReconcileAsync();
            if (_active.ContainsKey(lost.MonitorId))
                return;
        }

        if (!_disposed && _wanted.ContainsKey(lost.MonitorId) && !_active.ContainsKey(lost.MonitorId))
        {
            Log.Info($"Gave up re-attaching on {lost.MonitorId}");
            Raise(lost.MonitorId, WallpaperStatus.Error, "Couldn't reattach to the desktop. Press Apply to try again.");
        }
    }

    private void Raise(string monitorId, WallpaperStatus status, string? detail)
    {
        try { StatusChanged?.Invoke(monitorId, status, detail); }
        catch (Exception ex) { Log.Error("StatusChanged handler failed", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _stop.Cancel();
        await _fullscreenWatch;
        _wanted.Clear();
        await ReconcileAsync(); // stops everything
        _disposed = true;
        _thread.Dispose();
    }
}
