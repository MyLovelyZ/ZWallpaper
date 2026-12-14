using System.IO;
using ZWallpaper.App.Services;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.App.ViewModels;

/// <summary>A choice in the "Change" list of a playlist.</summary>
public sealed record ChangeChoice(int Seconds, string Label);

/// <summary>
/// Settings and status of one wallpaper (videos and/or pictures, one or a playlist): a display's own
/// (<see cref="MonitorViewModel"/>), or the one shared by all displays (<see cref="AllDisplaysViewModel"/>).
/// The settings panel shows one of these.
/// </summary>
public abstract class WallpaperViewModel : ObservableObject
{
    public const double MinSpeed = 0.25, MaxSpeed = 2.0;

    private static readonly IReadOnlyList<FitMode> ImageFits = Enum.GetValues<FitMode>();
    private static readonly IReadOnlyList<FitMode> VideoFits = ImageFits.Where(f => f != FitMode.Tile).ToArray();

    /// <summary>How often a playlist moves on.</summary>
    public static readonly IReadOnlyList<ChangeChoice> Changes =
    [
        new(10, "Every 10 seconds"),
        new(60, "Every minute"),
        new(600, "Every 10 minutes"),
        new(900, "Every 15 minutes"),
        new(1800, "Every 30 minutes"),
        new(3600, "Every hour"),
        new(12 * 3600, "Every 12 hours"),
        new(24 * 3600, "Every 24 hours"),
        new(Playlist.WhenVideoEnds, "When each video ends"),
    ];

    private FitMode _fit;
    private bool _audio;
    private int _volume;
    private double _speed;
    private int _changeSeconds;
    private bool _shuffle;
    private WallpaperStatus _status = WallpaperStatus.Stopped;
    private string? _statusDetail;
    private PlaylistPosition? _nowShowing;
    private bool _copying;
    private readonly MonitorSettings _saved;

    /// <param name="saved">Kept: while the wallpaper runs, its files are the running ones (an edited
    /// list replaces them a moment later), so the status describes what's on screen.</param>
    protected WallpaperViewModel(MonitorSettings saved, IFileDialogs dialogs)
    {
        _saved = saved;
        Files = new PlaylistEditor(PlaylistKind.Wallpapers, dialogs, () => ForWhat);
        Files.Set(saved.GetItems());
        Files.Changed += (_, change) => OnFilesChanged(change);
        _fit = saved.Fit == FitMode.Tile && !HasImages ? FitMode.Fill : saved.Fit;
        _audio = saved.Audio;
        _volume = Math.Clamp(saved.Volume, 0, 100);
        _speed = ClampSpeed(saved.Speed);
        _changeSeconds = Changes.Any(c => c.Seconds == saved.ChangeSeconds) ? saved.ChangeSeconds : Playlist.DefaultChangeSeconds;
        _shuffle = saved.Shuffle;
        ResetSpeedCommand = new RelayCommand(() => Speed = 1.0, () => Math.Abs(_speed - 1.0) > 0.001);
    }

    /// <summary>Fit, sound, speed or playlist timing changed: apply to the running wallpaper right away.</summary>
    public event EventHandler? LiveSettingChanged;

    /// <summary>Any saved setting changed (including the files).</summary>
    public event EventHandler? SettingChanged;

    /// <summary>Someone changed the files (picked, dropped, removed or moved some): show them now.</summary>
    public event EventHandler<PlaylistChange>? FilesEdited;

    public abstract string Title { get; }
    public abstract string Details { get; }

    /// <summary>What the wallpaper covers, for the fit hints: "the screen", "all displays"…</summary>
    protected virtual string Area => "the screen";

    /// <summary>Ends the file dialogs' titles: "for display 2".</summary>
    protected abstract string ForWhat { get; }

    // ---- The files ------------------------------------------------------------------------------
    /// <summary>The video or picture, or a playlist of them (files and folders).</summary>
    public PlaylistEditor Files { get; }

    public bool HasFile => !Files.IsEmpty;

    /// <summary>More than one file, or a folder: they take turns.</summary>
    public bool IsPlaylist => Files.Entries.Count > 1 || Files.Entries.Any(e => e.IsFolder);

    /// <summary>Only pictures (so no sound or speed).</summary>
    public bool IsImage => HasFile && Files.Entries.All(e => !e.IsFolder && MediaFiles.IsImage(e.Path));

    private bool HasImages => Files.Entries.Any(e => e.IsFolder || MediaFiles.IsImage(e.Path));
    private bool HasVideos => Files.Entries.Any(e => e.IsFolder || !MediaFiles.IsImage(e.Path));

    /// <summary>A playlist is running (whatever the list being edited is now).</summary>
    public bool IsRunningPlaylist => IsRunning && _saved.Items is { Count: > 0 };

    /// <summary>The file on screen now (a running playlist's current one), else the first one chosen.</summary>
    private string? ShownPath => IsRunning
        ? (IsRunningPlaylist ? _nowShowing?.File : null) ?? _saved.GetItems().FirstOrDefault() ?? Files.Entries.FirstOrDefault()?.Path
        : Files.Entries.FirstOrDefault()?.Path;

    public string FileName => ShownPath is { } path ? Path.GetFileName(path) : "";

    /// <summary>The file to preview: the one on screen, else the first file chosen (a folder has no one picture).</summary>
    public string? PreviewPath => ShownPath is { } path && !Directory.Exists(path)
        ? path
        : Files.Entries.FirstOrDefault(e => !e.IsFolder)?.Path;

    /// <summary>A picture is on screen (or would be): "Showing" rather than "Playing".</summary>
    public bool ShowsImage => MediaFiles.IsImage(ShownPath);

    /// <summary>Sound and speed only mean something for videos.</summary>
    public bool ShowsVideoOptions => !HasFile || HasVideos;

    private void OnFilesChanged(PlaylistChange change)
    {
        if (_fit == FitMode.Tile && !HasImages)
        {
            _fit = FitMode.Fill; // videos can't tile
            OnPropertyChanged(nameof(Fit));
        }
        OnPropertyChanged(nameof(HasFile));
        OnPropertyChanged(nameof(IsPlaylist));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(ShowsVideoOptions));
        OnPropertyChanged(nameof(FitModes));
        OnPropertyChanged(nameof(FitHint));
        OnPropertyChanged(nameof(ChangeHint));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(TileStatus));
        OnPropertyChanged(nameof(CanStart));
        RefreshStatusText();
        SettingChanged?.Invoke(this, EventArgs.Empty);
        if (!_copying)
            FilesEdited?.Invoke(this, change);
    }

    // ---- Playlist -------------------------------------------------------------------------------
    public IReadOnlyList<ChangeChoice> ChangeChoices => Changes;

    /// <summary>Seconds each file stays, or <see cref="Playlist.WhenVideoEnds"/>. Applied live.</summary>
    public int ChangeSeconds
    {
        get => _changeSeconds;
        set
        {
            if (!SetProperty(ref _changeSeconds, value))
                return;
            OnPropertyChanged(nameof(ChangeHint));
            OnLiveChanged();
        }
    }

    public bool Shuffle { get => _shuffle; set { if (SetProperty(ref _shuffle, value)) OnLiveChanged(); } }

    public string ChangeHint => _changeSeconds == Playlist.WhenVideoEnds && HasImages
        ? $"Pictures stay for {Playlist.PictureTimeWhenVideoEnds.TotalMinutes:0} minute"
        : "";

    /// <summary>The engine moved the playlist (or started it).</summary>
    public void SetNowShowing(PlaylistPosition? position)
    {
        _nowShowing = position;
        RefreshRunning();
    }

    /// <summary>
    /// The running files were saved (new ones went on the desktop, or it came off): a video that keeps
    /// playing reports no new status, but it may have become, or stopped being, a playlist.
    /// </summary>
    public void RefreshRunning()
    {
        OnPropertyChanged(nameof(IsRunningPlaylist));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(TileStatus));
        RefreshStatusText();
    }

    /// <summary>"3 of 12" while a playlist runs.</summary>
    protected string? PlaylistLine => _nowShowing is { } p && IsRunningPlaylist ? $"{p.Number} of {p.Count}" : null;

    // ---- Settings -----------------------------------------------------------------------------
    /// <summary>Tile is for pictures only.</summary>
    public IReadOnlyList<FitMode> FitModes => HasImages ? ImageFits : VideoFits;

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

    public string FitHint
    {
        get
        {
            var what = IsImage ? "picture" : HasImages && HasVideos ? "picture or video" : "video";
            return _fit switch
            {
                FitMode.Fill => $"Covers {Area}, crops the edges if needed",
                FitMode.Fit => $"Shows the whole {what}, adds black bars if needed",
                FitMode.Stretch => $"Fills {Area} exactly, may distort the {what}",
                FitMode.Center => $"Original size in the middle of {Area}, no scaling",
                _ => IsImage ? "Repeats the picture at its original size" : "Repeats pictures at their original size (videos fill)",
            };
        }
    }

    public bool Audio { get => _audio; set { if (SetProperty(ref _audio, value)) OnLiveChanged(); } }
    public int Volume { get => _volume; set { if (SetProperty(ref _volume, Math.Clamp(value, 0, 100))) OnLiveChanged(); } }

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

    /// <summary>What to ask the engine for, or null when nothing is chosen.</summary>
    public WallpaperSettings? ToSettings()
    {
        var paths = Files.Paths;
        if (paths.Count == 0)
            return null;
        var settings = new WallpaperSettings(paths[0], _fit, _audio, _volume, _speed);
        return IsPlaylist ? settings with { Playlist = new Playlist(paths, _changeSeconds, _shuffle) } : settings;
    }

    /// <summary>Copies settings into the saved model. Doesn't touch <see cref="MonitorSettings.Active"/> or where a playlist is.</summary>
    public void SaveTo(MonitorSettings s)
    {
        var paths = Files.Paths;
        s.FilePath = paths.FirstOrDefault();
        s.Items = IsPlaylist ? paths.ToList() : null;
        s.ChangeSeconds = _changeSeconds;
        s.Shuffle = _shuffle;
        s.Fit = _fit;
        s.Audio = _audio;
        s.Volume = _volume;
        s.Speed = _speed;
    }

    /// <summary>Takes over another wallpaper's files and settings (without starting it).</summary>
    public void CopyFrom(WallpaperViewModel other)
    {
        _copying = true;
        try { Files.Set(other.Files.Paths); }
        finally { _copying = false; }
        ChangeSeconds = other.ChangeSeconds;
        Shuffle = other.Shuffle;
        Fit = other.Fit;
        Audio = other.Audio;
        Volume = other.Volume;
        Speed = other.Speed;
    }

    private void OnLiveChanged()
    {
        SettingChanged?.Invoke(this, EventArgs.Empty);
        LiveSettingChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Status ----------------------------------------------------------------------------------
    public WallpaperStatus Status => _status;
    public string? StatusDetail => _statusDetail;
    public bool IsRunning => _status is WallpaperStatus.Playing or WallpaperStatus.Paused or WallpaperStatus.Starting;

    /// <summary>Files chosen but not on the desktop (stopped, or it failed): the Start button shows.</summary>
    public bool CanStart => HasFile && !IsRunning;

    public virtual void SetStatus(WallpaperStatus status, string? detail)
    {
        _status = status;
        _statusDetail = detail;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(IsRunningPlaylist));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(TileStatus));
        RefreshStatusText();
    }

    protected void RefreshStatusText()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusDetails));
    }

    /// <summary>The status in plain words: "Playing  ·  beach.mp4".</summary>
    public virtual string StatusText => _status switch
    {
        WallpaperStatus.Playing => $"{(ShowsImage ? "Showing" : "Playing")}  ·  {FileName}",
        WallpaperStatus.Paused => _statusDetail is null ? $"Paused  ·  {FileName}" : PausedText(_statusDetail),
        WallpaperStatus.Starting => _statusDetail ?? "Starting…",
        WallpaperStatus.Error => _statusDetail ?? "Something went wrong",
        _ => HasFile
            ? "Off. Click Start to put it back on the desktop."
            : "Nothing chosen yet. Click Choose…, or drop videos and pictures on this window.",
    };

    /// <summary>The small print under the status: where a playlist is, size, codec, decoding.</summary>
    public virtual string? StatusDetails => _status switch
    {
        WallpaperStatus.Playing => Join(PlaylistLine, _statusDetail),
        WallpaperStatus.Paused => PlaylistLine,
        _ => null,
    };

    protected static string? Join(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrEmpty(p)).ToList() is { Count: > 0 } some ? string.Join("  ·  ", some) : null;

    /// <summary>The tile in the displays map, e.g. "▶  sea.mp4".</summary>
    public virtual string TileStatus => Tile(_status, this);

    /// <summary>One display's line in the "same on all" status: "Playing  ·  2560×1440 · H264 · GPU decoding".</summary>
    public static string Describe(WallpaperStatus status, string? detail, bool image)
    {
        var running = image ? "Showing" : "Playing";
        return status switch
        {
            WallpaperStatus.Playing => detail is null ? running : $"{running}  ·  {detail}",
            WallpaperStatus.Paused => PausedText(detail),
            WallpaperStatus.Starting => detail ?? "Starting…",
            WallpaperStatus.Error => detail ?? "Something went wrong",
            _ => "Off",
        };
    }

    /// <summary>"Paused  ·  Game is fullscreen on this display", but a reason that says it all by itself
    /// ("Paused while on battery", "Sleeping while Blender is open") alone.</summary>
    public static string PausedText(string? why) =>
        why is null ? "Paused"
        : why.StartsWith("Paused", StringComparison.Ordinal) || why.StartsWith("Sleeping", StringComparison.Ordinal) ? why
        : $"Paused  ·  {why}";

    protected static string Tile(WallpaperStatus status, WallpaperViewModel file) => status switch
    {
        WallpaperStatus.Playing => $"{(file.ShowsImage ? "🖼" : "▶")}  {file.FileName}",
        WallpaperStatus.Paused => $"❚❚  {file.FileName}",
        WallpaperStatus.Starting => "Starting…",
        WallpaperStatus.Error => "⚠  Error",
        _ => file.HasFile ? "Off" : "No wallpaper",
    };
}

/// <summary>The wallpaper every display shows in the "same on all" and "one across all" layouts.</summary>
public sealed class AllDisplaysViewModel(MonitorSettings saved, IFileDialogs dialogs) : WallpaperViewModel(saved, dialogs)
{
    private WallpaperLayout _layout;
    private ScreenRect _area;
    private string? _perDisplayText;

    public WallpaperLayout Layout
    {
        get => _layout;
        set
        {
            if (!SetProperty(ref _layout, value))
                return;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(FitHint));
        }
    }

    /// <summary>The rectangle around all displays.</summary>
    public void SetArea(ScreenRect area)
    {
        _area = area;
        OnPropertyChanged(nameof(Details));
    }

    public override string Title => _layout == WallpaperLayout.Span
        ? "All displays  ·  one wallpaper across them"
        : "All displays  ·  the same wallpaper on each";

    public override string Details => _layout == WallpaperLayout.Span
        ? $"{_area.Width} × {_area.Height} in total, as if the displays were one big screen"
        : "Fitted to each display on its own";

    protected override string Area => _layout == WallpaperLayout.Span ? "all displays" : "each display";

    protected override string ForWhat => "for all displays";

    public override void SetStatus(WallpaperStatus status, string? detail)
    {
        _perDisplayText = null;
        base.SetStatus(status, detail);
    }

    /// <summary>"Same on all": every display runs its own copy, so the status has a line per display.</summary>
    public void SetPerDisplayStatus(WallpaperStatus overall, string? text)
    {
        base.SetStatus(overall, null);
        _perDisplayText = text;
        RefreshStatusText();
    }

    public override string? StatusDetails => _perDisplayText is { } text
        ? (PlaylistLine is { } line ? line + "\n" + text : text)
        : base.StatusDetails;
}
