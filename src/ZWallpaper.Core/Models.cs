namespace ZWallpaper.Core;

public enum FitMode
{
    /// <summary>Cover the whole screen, cropping the edges if the aspect ratio differs.</summary>
    Fill,
    /// <summary>Show the whole video, with black bars if the aspect ratio differs.</summary>
    Fit,
    /// <summary>Stretch to the screen, distorting if the aspect ratio differs.</summary>
    Stretch,
}

/// <summary>What to play on one monitor. Value equality, so changes are easy to detect.</summary>
/// <param name="Speed">Playback speed: 1 = normal, 0.5 = half speed, 2 = double speed.</param>
public sealed record VideoSettings(string Path, FitMode Fit = FitMode.Fill, bool Audio = false, int Volume = 50, double Speed = 1.0);

/// <summary>Saved per-monitor configuration.</summary>
public sealed class MonitorSettings
{
    public string? VideoPath { get; set; }
    public FitMode Fit { get; set; } = FitMode.Fill;
    public bool Audio { get; set; }
    public int Volume { get; set; } = 50;
    public double Speed { get; set; } = 1.0;

    /// <summary>Was playing when the app last saved; restored at startup.</summary>
    public bool Active { get; set; }
}

public sealed class AppSettings
{
    /// <summary>Keyed by <c>MonitorInfo.Id</c> (stable per physical monitor).</summary>
    public Dictionary<string, MonitorSettings> Monitors { get; set; } = new();

    public string? LastFolder { get; set; }

    /// <summary>Pause a display's wallpaper while a fullscreen app (game, video…) covers it.</summary>
    public bool PauseWhenFullscreen { get; set; } = true;

    /// <summary>Pause a display's wallpaper while an app is maximized on it (the wallpaper is hidden anyway).</summary>
    public bool PauseWhenMaximized { get; set; } = true;

    /// <summary>Pause all wallpapers while the PC runs on battery (they show a still frame).</summary>
    public bool PauseOnBattery { get; set; } = true;

    /// <summary>Pause all wallpapers while Windows' Energy Saver (Battery Saver) is on.</summary>
    public bool PauseInEnergySaver { get; set; } = true;

    /// <summary>Look for a new version on GitHub at startup and twice a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    public MonitorSettings For(string monitorId)
    {
        if (!Monitors.TryGetValue(monitorId, out var s))
            Monitors[monitorId] = s = new MonitorSettings();
        return s;
    }
}
