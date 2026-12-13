using System.Globalization;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Mpv;

namespace ZWallpaper.Players;

/// <summary>A looping video on one monitor: a <see cref="WallpaperWindow"/> plus an <see cref="MpvPlayer"/>.</summary>
public sealed class VideoWallpaper : IAsyncDisposable
{
    private readonly DesktopThread _thread;
    private readonly WallpaperWindow _window;
    private readonly MpvPlayer _player;
    private int _disposed;
    private int _lost;

    public string MonitorId { get; }
    public ScreenRect Bounds { get; private set; }
    public VideoSettings Settings { get; private set; }
    public MpvVideoInfo? Info { get; private set; }

    /// <summary>Whether mpv is currently paused (for any reason).</summary>
    public bool IsPaused { get; private set; }

    /// <summary>Why the engine paused this automatically (e.g. "Chrome is fullscreen"), or null.</summary>
    public string? AutoPauseReason { get; internal set; }

    public event Action<VideoWallpaper>? Started;
    public event Action<VideoWallpaper, string>? Failed;

    /// <summary>The window was destroyed by someone else, typically because explorer.exe restarted.</summary>
    public event Action<VideoWallpaper>? Lost;

    private VideoWallpaper(DesktopThread thread, WallpaperWindow window, MpvPlayer player,
        string monitorId, ScreenRect bounds, VideoSettings settings)
    {
        _thread = thread;
        _window = window;
        _player = player;
        MonitorId = monitorId;
        Bounds = bounds;
        Settings = settings;
    }

    /// <param name="beforeLoad">Called before the file starts loading: subscribe to events here so none are missed.</param>
    /// <param name="gpu">GPU to decode and render on (DXGI adapter description), or null for the system default.
    /// Use the one driving the monitor: see <see cref="GpuAdapters.AdapterFor"/>.</param>
    public static async Task<VideoWallpaper> StartAsync(DesktopThread thread, DesktopHost host, string monitorId,
        ScreenRect bounds, VideoSettings settings, Action<string>? log = null, Action<VideoWallpaper>? beforeLoad = null,
        string? gpu = null)
    {
        EnsureLocalFile(settings.Path);
        var window = await thread.InvokeAsync(() =>
        {
            var w = WallpaperWindow.Create(bounds);
            host.Attach(w.Handle, bounds);
            return w;
        });

        MpvPlayer player;
        try
        {
            var options = PropertiesFor(settings);
            if (!string.IsNullOrEmpty(gpu))
                options["d3d11-adapter"] = gpu;
            player = new MpvPlayer(window.Handle, options, log);
        }
        catch
        {
            await thread.InvokeAsync(window.Dispose);
            throw;
        }

        var wallpaper = new VideoWallpaper(thread, window, player, monitorId, bounds, settings);
        player.PlaybackStarted += info => { wallpaper.Info = info; wallpaper.Started?.Invoke(wallpaper); };
        player.PlaybackFailed += error => wallpaper.Failed?.Invoke(wallpaper, error);
        window.Destroyed += (_, _) => wallpaper.OnWindowDestroyed();

        try
        {
            beforeLoad?.Invoke(wallpaper);
            player.Load(settings.Path);
        }
        catch
        {
            await wallpaper.DisposeAsync();
            throw;
        }
        return wallpaper;
    }

    /// <summary>Applies new settings in place: no flicker, no new window. Only changed values are sent to mpv.</summary>
    public void Apply(VideoSettings settings)
    {
        EnsureLocalFile(settings.Path);
        var old = Settings;
        Settings = settings;
        var before = PropertiesFor(old);
        foreach (var (name, value) in PropertiesFor(settings))
            if (!before.TryGetValue(name, out var was) || was != value)
                _player.SetProperty(name, value);
        if (!string.Equals(old.Path, settings.Path, StringComparison.OrdinalIgnoreCase))
            _player.Load(settings.Path);
    }

    /// <summary>
    /// mpv treats anything with "://" (or a playlist) as something to open, including network URLs.
    /// Wallpapers are local files only.
    /// </summary>
    private static void EnsureLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains("://", StringComparison.Ordinal))
            throw new ArgumentException($"Not a local file path: {path}", nameof(path));
    }

    /// <summary>
    /// Raises <see cref="Lost"/> if our window is gone without us closing it. Backstop for the
    /// WM_DESTROY notification, called periodically by the engine.
    /// </summary>
    public void CheckAlive()
    {
        if (Volatile.Read(ref _disposed) == 0 && !_window.IsAlive)
            OnWindowDestroyed();
    }

    /// <summary>The speed mpv is actually playing at (read back from mpv).</summary>
    public double? ReadSpeed() =>
        double.TryParse(_player.GetProperty("speed"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public void SetPaused(bool paused)
    {
        _player.SetProperty("pause", paused ? "yes" : "no");
        IsPaused = paused;
    }

    public Task MoveAsync(ScreenRect bounds)
    {
        Bounds = bounds;
        return _thread.InvokeAsync(() =>
        {
            if (_window.Handle != IntPtr.Zero)
                DesktopHost.Place(_window.Handle, bounds);
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        // mpv's video window is a child of ours: shut mpv down while the desktop thread keeps
        // pumping messages, then destroy our window on that thread.
        await Task.Run(_player.Dispose);
        await _thread.InvokeAsync(_window.Dispose);
    }

    private void OnWindowDestroyed()
    {
        if (Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _lost, 1) == 0)
            Lost?.Invoke(this);
    }

    /// <summary>mpv properties for these settings. Valid both as startup options and at runtime.</summary>
    private static Dictionary<string, string> PropertiesFor(VideoSettings s)
    {
        var p = new Dictionary<string, string>
        {
            // Fill = crop to cover, Fit = letterbox, Stretch = ignore aspect ratio.
            ["panscan"] = s.Fit == FitMode.Fill ? "1.0" : "0.0",
            ["keepaspect"] = s.Fit == FitMode.Stretch ? "no" : "yes",
            // Audio keeps its natural pitch at other speeds (mpv's audio-pitch-correction is on by default).
            ["speed"] = Math.Clamp(s.Speed, 0.1, 10.0).ToString("0.###", CultureInfo.InvariantCulture),
        };

        if (s.Audio)
        {
            p["aid"] = "auto";
            p["mute"] = "no";
            p["volume"] = Math.Clamp(s.Volume, 0, 100).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            p["aid"] = "no"; // don't decode audio at all
        }
        return p;
    }
}
