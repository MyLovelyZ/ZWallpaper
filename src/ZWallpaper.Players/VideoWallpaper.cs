using System.IO;
using System.Globalization;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Mpv;

namespace ZWallpaper.Players;

/// <summary>
/// A looping video on one monitor (or across all of them): a <see cref="WallpaperWindow"/> plus an <see cref="MpvPlayer"/>.
/// While nobody can see it for a long time, the player can be unloaded (<see cref="Suspend"/>) to give
/// its memory back, and loaded again later at the same spot (<see cref="Resume"/>); the window stays, showing
/// the last frame.
/// </summary>
internal sealed class VideoWallpaper : IWallpaper
{
    private readonly DesktopThread _thread;
    private readonly WallpaperWindow _window;
    private readonly string? _gpu;
    private readonly Action<string>? _log;
    private MpvPlayer? _player;
    private double? _resumeAt;
    private int _stillFrames; // still frames shown so far (see ShowStillFrame)
    private int _disposed;
    private int _lost;

    public string MonitorId { get; }
    public ScreenRect Bounds { get; private set; }
    public WallpaperSettings Settings { get; private set; }
    public MpvVideoInfo? Info { get; private set; }
    public string? Summary => Info?.Summary;
    public bool IsStatic => false;

    /// <summary>Whether mpv is currently paused (for any reason).</summary>
    public bool IsPaused { get; private set; }

    public string? AutoPauseReason { get; set; }
    public DateTime? HiddenSince { get; set; }
    public DateTime? ReloadFailedAt { get; set; }

    /// <summary>The player is unloaded to save memory; the window shows its last frame, still, until <see cref="Resume"/>.</summary>
    public bool IsSuspended => _player is null;

    public event Action<IWallpaper>? Started;
    public event Action<IWallpaper, string>? Failed;

    /// <summary>The window was destroyed by someone else, typically because explorer.exe restarted.</summary>
    public event Action<IWallpaper>? Lost;

    /// <summary>Not looping (<see cref="WallpaperSettings.Loop"/>), the video reached its end and holds the last frame.</summary>
    public event Action<IWallpaper>? Ended;

    private VideoWallpaper(DesktopThread thread, WallpaperWindow window, string? gpu, Action<string>? log,
        string monitorId, ScreenRect bounds, WallpaperSettings settings)
    {
        _thread = thread;
        _window = window;
        _gpu = gpu;
        _log = log;
        MonitorId = monitorId;
        Bounds = bounds;
        Settings = settings;
    }

    /// <param name="beforeLoad">Called before the file starts loading: subscribe to events here so none are missed.</param>
    /// <param name="gpu">GPU to decode and render on (DXGI adapter description), or null for the system default.
    /// Use the one driving the monitor: see <see cref="GpuAdapters.AdapterFor"/>.</param>
    public static async Task<VideoWallpaper> StartAsync(DesktopThread thread, DesktopHost host, string monitorId,
        ScreenRect bounds, WallpaperSettings settings, Action<string>? log = null, Action<IWallpaper>? beforeLoad = null,
        string? gpu = null)
    {
        EnsureLocalFile(settings.Path);
        var window = await thread.InvokeAsync(() =>
        {
            var w = WallpaperWindow.Create(bounds);
            host.Attach(w.Handle, bounds);
            return w;
        });

        var wallpaper = new VideoWallpaper(thread, window, gpu, log, monitorId, bounds, settings);
        MpvPlayer player;
        try
        {
            player = wallpaper.CreatePlayer(paused: false);
        }
        catch
        {
            await thread.InvokeAsync(window.Dispose);
            throw;
        }
        wallpaper._player = player;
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

    private MpvPlayer CreatePlayer(bool paused)
    {
        var options = PropertiesFor(Settings);
        if (!string.IsNullOrEmpty(_gpu))
            options["d3d11-adapter"] = _gpu;
        if (paused)
            options["pause"] = "yes"; // shows the first frame, then holds it
        var player = new MpvPlayer(_window.Handle, options, _log);
        player.PlaybackStarted += info => { Info = info; DropStillFrameSoon(); Started?.Invoke(this); };
        player.PlaybackFailed += error => Failed?.Invoke(this, error);
        player.EndReached += () => { if (!Settings.Loop) Ended?.Invoke(this); };
        return player;
    }

    /// <summary>
    /// Unloads the player: its decoder, GPU textures and buffers (hundreds of MB for a 4K video) are freed.
    /// The frame on screen stays as a still picture, and the position is remembered so <see cref="Resume"/>
    /// continues from there.
    /// Call under lock(this), and not on the desktop thread (mpv's teardown needs it pumping).
    /// </summary>
    public void Suspend()
    {
        if (_player is not { } player || Volatile.Read(ref _disposed) == 1)
            return;
        _resumeAt = double.TryParse(player.GetProperty("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null;
        ShowStillFrame(player);
        _player = null;
        player.Dispose();
    }

    /// <summary>
    /// Puts the frame mpv shows now into our own window as a picture (a screen-sized bitmap, ~15 MB at
    /// 2560×1440), so the desktop doesn't go black while the player is unloaded. Best effort: without it, it does.
    /// </summary>
    private void ShowStillFrame(MpvPlayer player)
    {
        var file = Path.Combine(Path.GetTempPath(), "ZWallpaper", "frames", $"{Guid.NewGuid():N}.jpg");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            player.Command("screenshot-to-file", file, "video"); // the video's own pixels: no subtitles or messages
            var fit = Settings.Fit == FitMode.Tile ? FitMode.Fill : Settings.Fit; // the way mpv shows it, see PropertiesFor
            var bitmap = ImageRenderer.RenderAsync(file, Bounds.Width, Bounds.Height, fit).GetAwaiter().GetResult().Bitmap;
            Interlocked.Increment(ref _stillFrames);
            try { _ = _thread.InvokeAsync(() => _window.SetPicture(bitmap)); } // the window owns it from there
            catch { bitmap.Dispose(); throw; }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"No still frame for {MonitorId}: {ex.Message}");
        }
        finally
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Playing again: once the video surely covers our window, free the still frame under it.</summary>
    private void DropStillFrameSoon()
    {
        int shown = Volatile.Read(ref _stillFrames);
        if (shown == 0)
            return;
        _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ =>
        {
            // Unloaded again meanwhile: a newer still frame is up, keep it.
            if (shown != Volatile.Read(ref _stillFrames) || _player is null || Volatile.Read(ref _disposed) == 1)
                return;
            try { _ = _thread.InvokeAsync(_window.ClearPicture); }
            catch (ObjectDisposedException) { }
        }, TaskScheduler.Default);
    }

    /// <summary>Loads the player again after <see cref="Suspend"/>, at the remembered position.
    /// Call under lock(this), like <see cref="Suspend"/>.</summary>
    public void Resume(bool paused)
    {
        if (_player is not null || Volatile.Read(ref _disposed) == 1)
            return;
        var player = CreatePlayer(paused);
        try
        {
            player.Load(Settings.Path, _resumeAt);
        }
        catch
        {
            player.Dispose();
            throw;
        }
        _player = player;
        IsPaused = paused;
    }

    /// <summary>Applies new settings in place: no flicker, no new window. Only changed values are sent to mpv.</summary>
    public void Apply(WallpaperSettings settings)
    {
        EnsureLocalFile(settings.Path);
        var old = Settings;
        Settings = settings;
        bool newFile = !string.Equals(old.Path, settings.Path, StringComparison.OrdinalIgnoreCase);
        if (newFile)
            _resumeAt = null;
        if (_player is null)
            return; // suspended: Resume() starts from the new settings
        var before = PropertiesFor(old);
        foreach (var (name, value) in PropertiesFor(settings))
            if (!before.TryGetValue(name, out var was) || was != value)
                _player.SetProperty(name, value);
        if (newFile)
        {
            _player.Load(settings.Path);
            _player.SetProperty("pause", IsPaused ? "yes" : "no"); // the next file of a playlist plays (or not) like the last one
        }
    }

    /// <summary>
    /// mpv treats anything with "://" (or a playlist) as something to open, including network URLs.
    /// Wallpapers are local files only.
    /// </summary>
    internal static void EnsureLocalFile(string path)
    {
        if (!IsLocalFile(path))
            throw new ArgumentException($"Not a local file path: {path}", nameof(path));
    }

    internal static bool IsLocalFile(string path) =>
        Path.IsPathFullyQualified(path) && !path.Contains("://", StringComparison.Ordinal);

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
        double.TryParse(_player?.GetProperty("speed"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public void SetPaused(bool paused)
    {
        _player?.SetProperty("pause", paused ? "yes" : "no");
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
        // The engine calls Suspend/Resume under lock(this): wait for one in flight, then take the player.
        MpvPlayer? player;
        lock (this)
        {
            player = _player;
            _player = null;
        }
        if (player is not null)
            await Task.Run(player.Dispose);
        await _thread.InvokeAsync(_window.Dispose);
    }

    private void OnWindowDestroyed()
    {
        if (Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _lost, 1) == 0)
            Lost?.Invoke(this);
    }

    /// <summary>mpv properties for these settings. Valid both as startup options and at runtime.</summary>
    private static Dictionary<string, string> PropertiesFor(WallpaperSettings s)
    {
        // Tiling is for images; a tiled video would be a mess, so it gets Fill.
        var fit = s.Fit == FitMode.Tile ? FitMode.Fill : s.Fit;
        var p = new Dictionary<string, string>
        {
            // Fill = crop to cover, Fit = letterbox, Stretch = ignore aspect ratio, Center = original size.
            ["panscan"] = fit == FitMode.Fill ? "1.0" : "0.0",
            ["keepaspect"] = fit == FitMode.Stretch ? "no" : "yes",
            ["video-unscaled"] = fit == FitMode.Center ? "yes" : "no",
            ["loop-file"] = s.Loop ? "inf" : "no",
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
