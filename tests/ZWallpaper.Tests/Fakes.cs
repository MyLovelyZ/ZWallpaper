using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Mpv;
using ZWallpaper.Players;

namespace ZWallpaper.Tests;

/// <summary>A desktop with monitors and windows the test controls.</summary>
internal sealed class FakeHost : IWallpaperHost
{
    public List<MonitorInfo> Monitors { get; } = [];
    public List<FullscreenWindow> Covering { get; } = [];
    public List<FakeWallpaper> Started { get; } = [];
    public bool ShellReady { get; set; } = true;
    public int StoppedNotifications { get; private set; }
    public int DesktopResets { get; private set; }

    /// <summary>Make the next starts throw this.</summary>
    public Exception? StartError { get; set; }

    public static MonitorInfo Monitor(string id, int left = 0, int width = 1920, int height = 1080) =>
        new(0, id, $@"\\.\{id}", new ScreenRect(left, 0, left + width, height), new ScreenRect(left, 0, left + width, height - 48),
            IsPrimary: left == 0, Dpi: 96, RefreshRate: 60);

    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors.ToList();

    public IReadOnlyList<FullscreenWindow> FindCovering(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized) =>
        Covering.Where(w => includeMaximized || !w.IsMaximized).ToList();

    public bool IsShellReady() => ShellReady;

    public Task<IWallpaper> StartAsync(MonitorInfo monitor, VideoSettings settings, Action<IWallpaper> beforeLoad)
    {
        if (StartError is { } error)
            throw error;
        var wp = new FakeWallpaper(monitor.Id, monitor.Bounds, settings);
        beforeLoad(wp);
        Started.Add(wp);
        return Task.FromResult<IWallpaper>(wp);
    }

    public Task AfterStoppedAsync()
    {
        StoppedNotifications++;
        return Task.CompletedTask;
    }

    public void ResetDesktop() => DesktopResets++;

    public void Dispose() { }

    /// <summary>A window covering all of <paramref name="monitor"/> (fullscreen), or maximized on it.</summary>
    public static FullscreenWindow WindowOn(MonitorInfo monitor, bool maximized = false, string name = "Game") =>
        new(IntPtr.Zero, monitor.Bounds, 0, "TestWindow", maximized) { Name = name };
}

/// <summary>Records what the engine asks of a wallpaper.</summary>
internal sealed class FakeWallpaper(string monitorId, ScreenRect bounds, VideoSettings settings) : IWallpaper
{
    public string MonitorId { get; } = monitorId;
    public ScreenRect Bounds { get; private set; } = bounds;
    public VideoSettings Settings { get; private set; } = settings;
    public MpvVideoInfo? Info { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsSuspended { get; private set; }
    public string? AutoPauseReason { get; set; }
    public DateTime? HiddenSince { get; set; }
    public DateTime? ReloadFailedAt { get; set; }

    public bool Disposed { get; private set; }
    public int Suspends { get; private set; }
    public int Resumes { get; private set; }
    public bool? ResumedPaused { get; private set; }
    public bool FailResume { get; set; }
    public List<VideoSettings> Applied { get; } = [];

    public event Action<IWallpaper>? Started;
    public event Action<IWallpaper, string>? Failed;
    public event Action<IWallpaper>? Lost;

    /// <summary>mpv put the first frame on screen.</summary>
    public void RaiseStarted()
    {
        Info = new MpvVideoInfo(1920, 1080, "h264", 30, "d3d11va", "gpu-next");
        Started?.Invoke(this);
    }

    public void RaiseFailed(string error) => Failed?.Invoke(this, error);

    /// <summary>Our window was destroyed by explorer restarting.</summary>
    public void RaiseLost() => Lost?.Invoke(this);

    public void Apply(VideoSettings settings)
    {
        Settings = settings;
        Applied.Add(settings);
    }

    public void SetPaused(bool paused) => IsPaused = paused;

    public void Suspend()
    {
        IsSuspended = true;
        Suspends++;
    }

    public void Resume(bool paused)
    {
        if (FailResume)
            throw new InvalidOperationException("no GPU");
        IsSuspended = false;
        IsPaused = paused;
        ResumedPaused = paused;
        Resumes++;
    }

    public Task MoveAsync(ScreenRect bounds)
    {
        Bounds = bounds;
        return Task.CompletedTask;
    }

    public void CheckAlive() { }

    public double? ReadSpeed() => Settings.Speed;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
