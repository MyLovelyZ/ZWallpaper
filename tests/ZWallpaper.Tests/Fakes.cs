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
    public List<FakeMusic> Music { get; } = [];
    public bool ShellReady { get; set; } = true;
    public int StoppedNotifications { get; private set; }
    public int DesktopResets { get; private set; }
    public int CoveringQueries { get; private set; }

    /// <summary>Make the next starts throw this.</summary>
    public Exception? StartError { get; set; }

    public static MonitorInfo Monitor(string id, int left = 0, int width = 1920, int height = 1080) =>
        new(0, id, $@"\\.\{id}", new ScreenRect(left, 0, left + width, height), new ScreenRect(left, 0, left + width, height - 48),
            IsPrimary: left == 0, Dpi: 96, RefreshRate: 60);

    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors.ToList();

    public IReadOnlyList<FullscreenWindow> FindCovering(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized)
    {
        CoveringQueries++;
        return Covering.Where(w => includeMaximized || !w.IsMaximized).ToList();
    }

    public bool IsShellReady() => ShellReady;

    public Task<IWallpaper> StartAsync(MonitorInfo monitor, WallpaperSettings settings, Action<IWallpaper> beforeLoad)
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

    public IMusicPlayer StartMusic(IReadOnlyList<string> files, int start, MusicSettings settings, bool paused,
        Action<IMusicPlayer> beforeLoad)
    {
        var music = new FakeMusic(files, start, settings, paused);
        beforeLoad(music);
        Music.Add(music);
        return music;
    }

    public void Dispose() { }

    /// <summary>A window covering all of <paramref name="monitor"/> (fullscreen), or maximized on it.</summary>
    public static FullscreenWindow WindowOn(MonitorInfo monitor, bool maximized = false, string name = "Game") =>
        new(IntPtr.Zero, monitor.Bounds, 0, "TestWindow", maximized) { Name = name };
}

/// <summary>Records what the engine asks of a wallpaper.</summary>
internal sealed class FakeWallpaper(string monitorId, ScreenRect bounds, WallpaperSettings settings) : IWallpaper
{
    public string MonitorId { get; } = monitorId;
    public ScreenRect Bounds { get; private set; } = bounds;
    public WallpaperSettings Settings { get; private set; } = settings;
    public string? Summary { get; private set; }
    public bool IsStatic { get; } = settings.IsImage;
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
    public List<WallpaperSettings> Applied { get; } = [];

    public event Action<IWallpaper>? Started;
    public event Action<IWallpaper, string>? Failed;
    public event Action<IWallpaper>? Lost;
    public event Action<IWallpaper>? Ended;

    /// <summary>The first frame (or the image) is on screen.</summary>
    public void RaiseStarted()
    {
        Summary = IsStatic ? "1920×1080 · JPG" : new MpvVideoInfo(1920, 1080, "h264", 30, "d3d11va", "gpu-next").Summary;
        Started?.Invoke(this);
    }

    public void RaiseFailed(string error) => Failed?.Invoke(this, error);

    /// <summary>A video that doesn't loop played to its end.</summary>
    public void RaiseEnded() => Ended?.Invoke(this);

    /// <summary>Our window was destroyed by explorer restarting.</summary>
    public void RaiseLost() => Lost?.Invoke(this);

    public void Apply(WallpaperSettings settings)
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

/// <summary>Background music that records what the engine asks of it.</summary>
internal sealed class FakeMusic(IReadOnlyList<string> files, int start, MusicSettings settings, bool paused) : IMusicPlayer
{
    public MusicSettings Settings { get; private set; } = settings;
    public IReadOnlyList<string> Files { get; } = files;
    public int Start { get; } = start;
    public string? NowPlaying { get; private set; }
    public int Number { get; private set; }
    public bool IsPaused { get; private set; } = paused;
    public string? AutoPauseReason { get; set; }
    public bool Disposed { get; private set; }
    public int Skips { get; private set; }

    public event Action<IMusicPlayer>? TrackChanged;
    public event Action<IMusicPlayer, string>? Failed;

    /// <summary>mpv opened the song at <paramref name="index"/> (in <see cref="Files"/>).</summary>
    public void RaiseTrack(int index)
    {
        NowPlaying = Files[index];
        Number = index + 1;
        TrackChanged?.Invoke(this);
    }

    public void RaiseFailed(string error) => Failed?.Invoke(this, error);

    public void SetVolume(int volume) => Settings = Settings with { Volume = volume };
    public void SetPaused(bool paused) => IsPaused = paused;
    public void SetShuffle(bool shuffle) => Settings = Settings with { Shuffle = shuffle };
    public void Next() => Skips++;
    public void Dispose() => Disposed = true;
}