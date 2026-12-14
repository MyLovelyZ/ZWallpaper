using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.Players;

/// <summary>
/// A still image on one monitor (or across all of them): drawn once into a <see cref="WallpaperWindow"/>,
/// after which nothing runs at all. It costs one screen-sized bitmap of memory (about 15 MB at
/// 2560×1440) and no CPU or GPU time, so there is nothing to pause or unload.
/// </summary>
internal sealed class ImageWallpaper : IWallpaper
{
    private readonly DesktopThread _thread;
    private readonly WallpaperWindow _window;
    private int _drawing; // number of the latest redraw; older ones are thrown away
    private int _disposed;
    private int _lost;

    public string MonitorId { get; }
    public ScreenRect Bounds { get; private set; }
    public WallpaperSettings Settings { get; private set; }
    public string? Summary { get; private set; }
    public bool IsStatic => true;
    public bool IsPaused => false;
    public bool IsSuspended => false;
    public string? AutoPauseReason { get; set; }
    public DateTime? HiddenSince { get; set; }
    public DateTime? ReloadFailedAt { get; set; }

    public event Action<IWallpaper>? Started;
    public event Action<IWallpaper, string>? Failed;
    public event Action<IWallpaper>? Lost;

    /// <summary>A picture never ends; a playlist moves on from it after a while instead.</summary>
    public event Action<IWallpaper>? Ended { add { } remove { } }

    private ImageWallpaper(DesktopThread thread, WallpaperWindow window, string monitorId, ScreenRect bounds,
        WallpaperSettings settings, string summary)
    {
        _thread = thread;
        _window = window;
        MonitorId = monitorId;
        Bounds = bounds;
        Settings = settings;
        Summary = summary;
    }

    /// <summary>Draws the image first, then puts the window on the desktop with it: no black flash.</summary>
    /// <exception cref="System.IO.InvalidDataException">Not an image Windows can read.</exception>
    public static async Task<ImageWallpaper> StartAsync(DesktopThread thread, DesktopHost host, string monitorId,
        ScreenRect bounds, WallpaperSettings settings, Action<IWallpaper>? beforeLoad = null)
    {
        VideoWallpaper.EnsureLocalFile(settings.Path);
        var picture = await ImageRenderer.RenderAsync(settings.Path, bounds.Width, bounds.Height, settings.Fit);

        WallpaperWindow window;
        try
        {
            window = await thread.InvokeAsync(() =>
            {
                var w = WallpaperWindow.Create(bounds);
                try
                {
                    w.SetPicture(picture.Bitmap); // the window owns it from here
                    host.Attach(w.Handle, bounds);
                    return w;
                }
                catch
                {
                    w.Dispose();
                    throw;
                }
            });
        }
        catch
        {
            picture.Bitmap.Dispose(); // no-op if the window took it
            throw;
        }

        var wallpaper = new ImageWallpaper(thread, window, monitorId, bounds, settings, picture.Summary);
        window.Destroyed += (_, _) => wallpaper.OnWindowDestroyed();
        beforeLoad?.Invoke(wallpaper);
        wallpaper.Started?.Invoke(wallpaper);
        return wallpaper;
    }

    /// <summary>New file or fit: draws it again in the background, then swaps the picture.</summary>
    public void Apply(WallpaperSettings settings)
    {
        VideoWallpaper.EnsureLocalFile(settings.Path);
        var old = Settings;
        Settings = settings;
        if (!string.Equals(old.Path, settings.Path, StringComparison.OrdinalIgnoreCase) || old.Fit != settings.Fit)
            _ = RedrawAsync();
    }

    public async Task MoveAsync(ScreenRect bounds)
    {
        Bounds = bounds;
        await _thread.InvokeAsync(() =>
        {
            if (_window.Handle != IntPtr.Zero)
                DesktopHost.Place(_window.Handle, bounds); // shows the old picture stretched meanwhile
        });
        await RedrawAsync();
    }

    /// <summary>Draws the current settings at the current size. Problems are reported through <see cref="Failed"/>.</summary>
    private async Task RedrawAsync()
    {
        int number = Interlocked.Increment(ref _drawing);
        var settings = Settings;
        var bounds = Bounds;
        RenderedImage? picture = null;
        try
        {
            picture = await ImageRenderer.RenderAsync(settings.Path, bounds.Width, bounds.Height, settings.Fit);
            var bitmap = picture.Bitmap;
            bool shown = await _thread.InvokeAsync(() =>
            {
                if (number != Volatile.Read(ref _drawing) || Volatile.Read(ref _disposed) == 1 || !_window.IsAlive)
                    return false; // a newer redraw is coming, or we're gone
                _window.SetPicture(bitmap);
                return true;
            });
            if (!shown)
                return;
            Summary = picture.Summary;
            picture = null; // the window owns the bitmap now
            Started?.Invoke(this); // refreshes the status line
        }
        catch (Exception ex)
        {
            if (number == Volatile.Read(ref _drawing) && Volatile.Read(ref _disposed) == 0)
            {
                Log.Error($"Couldn't draw {settings.Path}", ex);
                Failed?.Invoke(this, ex.Message);
            }
        }
        finally
        {
            picture?.Bitmap.Dispose();
        }
    }

    // Nothing plays, so there is nothing to pause, unload or reload.
    public void SetPaused(bool paused) { }
    public void Suspend() { }
    public void Resume(bool paused) { }
    public double? ReadSpeed() => null;

    public void CheckAlive()
    {
        if (Volatile.Read(ref _disposed) == 0 && !_window.IsAlive)
            OnWindowDestroyed();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        await _thread.InvokeAsync(_window.Dispose); // frees the picture too
    }

    private void OnWindowDestroyed()
    {
        if (Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _lost, 1) == 0)
            Lost?.Invoke(this);
    }
}
