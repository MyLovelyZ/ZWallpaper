using System.IO;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.App.ViewModels;

/// <summary>One display: its hardware info, its wallpaper settings, and what is playing on it.</summary>
public sealed class MonitorViewModel : ObservableObject
{
    private MonitorInfo _info;
    private string? _videoPath;
    private FitMode _fit;
    private bool _audio;
    private int _volume;
    private double _speed;
    private WallpaperStatus _status = WallpaperStatus.Stopped;
    private string? _statusDetail;
    private double _x, _y, _w, _h;

    public MonitorViewModel(MonitorInfo info, MonitorSettings saved)
    {
        _info = info;
        _videoPath = saved.VideoPath;
        _fit = saved.Fit;
        _audio = saved.Audio;
        _volume = Math.Clamp(saved.Volume, 0, 100);
        _speed = ClampSpeed(saved.Speed);
        ResetSpeedCommand = new RelayCommand(() => Speed = 1.0, () => Math.Abs(_speed - 1.0) > 0.001);
    }

    /// <summary>Fit, sound or volume changed: apply to the running wallpaper right away.</summary>
    public event EventHandler? LiveSettingChanged;

    /// <summary>Any saved setting changed (including the path, which only takes effect on Apply).</summary>
    public event EventHandler? SettingChanged;

    // ---- Hardware --------------------------------------------------------------------
    public MonitorInfo Info => _info;
    public string Id => _info.Id;
    public int Number => _info.Index + 1;
    public string Title => _info.IsPrimary ? $"Display {Number}  ·  main display" : $"Display {Number}";
    public string Resolution => $"{_info.Bounds.Width} × {_info.Bounds.Height}";
    public string Details =>
        $"{_info.Bounds.Width} × {_info.Bounds.Height}  ·  {_info.RefreshRate} Hz  ·  {_info.Scale:P0} scale";

    public MonitorViewModel Update(MonitorInfo info)
    {
        _info = info;
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Resolution));
        OnPropertyChanged(nameof(Details));
        return this;
    }

    // ---- Layout in the "Displays" map ------------------------------------------------
    public double X { get => _x; set => SetProperty(ref _x, value); }
    public double Y { get => _y; set => SetProperty(ref _y, value); }
    public double W { get => _w; set => SetProperty(ref _w, value); }
    public double H { get => _h; set => SetProperty(ref _h, value); }

    // ---- Settings ----------------------------------------------------------------------
    public string? VideoPath
    {
        get => _videoPath;
        set
        {
            if (!SetProperty(ref _videoPath, string.IsNullOrWhiteSpace(value) ? null : value.Trim().Trim('"')))
                return;
            OnPropertyChanged(nameof(HasVideo));
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(TileStatus));
            OnPropertyChanged(nameof(StatusText));
            SettingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool HasVideo => _videoPath is not null;
    public string FileName => _videoPath is null ? "" : Path.GetFileName(_videoPath);

    public FitMode Fit
    {
        get => _fit;
        set
        {
            if (!SetProperty(ref _fit, value))
                return;
            OnPropertyChanged(nameof(FitHint));
            OnLiveChanged();
        }
    }

    public string FitHint => _fit switch
    {
        FitMode.Fill => "Covers the whole screen, crops the edges if needed",
        FitMode.Fit => "Shows the whole video, adds black bars if needed",
        _ => "Fills the screen, may distort the video",
    };

    public bool Audio { get => _audio; set { if (SetProperty(ref _audio, value)) OnLiveChanged(); } }
    public int Volume { get => _volume; set { if (SetProperty(ref _volume, Math.Clamp(value, 0, 100))) OnLiveChanged(); } }

    public const double MinSpeed = 0.25, MaxSpeed = 2.0;

    /// <summary>Playback speed, 0.25× to 2×. Applied live.</summary>
    public double Speed
    {
        get => _speed;
        set
        {
            // Round away slider noise like 0.7500000001.
            if (!SetProperty(ref _speed, ClampSpeed(value)))
                return;
            OnPropertyChanged(nameof(SpeedText));
            OnLiveChanged();
        }
    }

    public string SpeedText => Math.Abs(_speed - 1.0) < 0.001 ? "1× (normal)" : $"{_speed:0.##}×";

    public RelayCommand ResetSpeedCommand { get; }

    private static double ClampSpeed(double v) => Math.Round(Math.Clamp(double.IsFinite(v) ? v : 1.0, MinSpeed, MaxSpeed), 2);

    public VideoSettings? ToVideoSettings() =>
        _videoPath is null ? null : new VideoSettings(_videoPath, _fit, _audio, _volume, _speed);

    /// <summary>Copies settings into the saved model. Doesn't touch <see cref="MonitorSettings.Active"/>.</summary>
    public void SaveTo(MonitorSettings s)
    {
        s.VideoPath = _videoPath;
        s.Fit = _fit;
        s.Audio = _audio;
        s.Volume = _volume;
        s.Speed = _speed;
    }

    private void OnLiveChanged()
    {
        SettingChanged?.Invoke(this, EventArgs.Empty);
        LiveSettingChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Status --------------------------------------------------------------------------
    public WallpaperStatus Status => _status;
    public bool IsRunning => _status is WallpaperStatus.Playing or WallpaperStatus.Paused or WallpaperStatus.Starting;

    public void SetStatus(WallpaperStatus status, string? detail)
    {
        _status = status;
        _statusDetail = detail;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(TileStatus));
    }

    public string StatusText => _status switch
    {
        WallpaperStatus.Playing => _statusDetail is null ? "Playing" : $"Playing  ·  {_statusDetail}",
        WallpaperStatus.Paused => _statusDetail is null ? "Paused" : $"Paused  ·  {_statusDetail}",
        WallpaperStatus.Starting => _statusDetail ?? "Starting…",
        WallpaperStatus.Error => _statusDetail ?? "Something went wrong",
        _ => HasVideo ? "Not running. Click Apply to start." : "No video chosen yet. Click Browse or drop a video file here.",
    };

    public string TileStatus => _status switch
    {
        WallpaperStatus.Playing => $"▶  {FileName}",
        WallpaperStatus.Paused => $"❚❚  {FileName}",
        WallpaperStatus.Starting => "Starting…",
        WallpaperStatus.Error => "⚠  Error",
        _ => HasVideo ? "Stopped" : "No wallpaper",
    };
}
