using System.Windows;
using System.Windows.Media;
using ZWallpaper.App.Services;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.App.ViewModels;

/// <summary>One display: its hardware info, its own wallpaper settings, and what is running on it.</summary>
public sealed class MonitorViewModel(MonitorInfo info, MonitorDetails? details, MonitorSettings saved, IFileDialogs dialogs)
    : WallpaperViewModel(saved, dialogs)
{
    /// <summary>The tile's border in the displays map (MainWindow.xaml): the preview sits inside it.</summary>
    private const double TileBorder = 2;

    private MonitorInfo _info = info;
    private MonitorDetails? _details = details;
    private double _x, _y, _w, _h, _mapScale;
    private ScreenRect _mapArea;
    private WallpaperViewModel? _shared;
    private bool _spanned;
    private Brush? _preview;
    private bool _previewDim;
    private object? _previewRequest;

    // ---- Hardware --------------------------------------------------------------------
    public MonitorInfo Info => _info;
    public string Id => _info.Id;
    public int Number => _info.Index + 1;

    /// <summary>"Lenovo L27q-30", "Built-in display"…</summary>
    public string Name => _details?.Name ?? "Display";

    public override string Title => $"Display {Number}  ·  {Name}" + (_info.IsPrimary ? "  ·  main display" : "");

    /// <summary>For the tile: "2560 × 1440  ·  144 Hz", or "…  ·  60 Hz (max 144)" when it could go faster.</summary>
    public string Resolution => $"{_info.Bounds.Width} × {_info.Bounds.Height}  ·  {RefreshText}";

    public override string Details => $"{Resolution}  ·  {_info.Scale:P0} scale";

    public string TileTip
    {
        get
        {
            var size = $"{_info.Bounds.Width} × {_info.Bounds.Height}";
            int max = MaxRefreshRate;
            var speed = _info.RefreshRate <= 0 ? ""
                : max > _info.RefreshRate
                    ? $" at {_info.RefreshRate} Hz. It can go up to {max} Hz at this size: Windows Settings > System > Display > Advanced display."
                    : $" at {_info.RefreshRate} Hz, the fastest it can go at this size.";
            return $"Display {Number}: {Name}\n{size}{speed}";
        }
    }

    private int MaxRefreshRate => Math.Max(_info.RefreshRate, _details?.MaxRefreshRate ?? 0);

    private string RefreshText =>
        _info.RefreshRate <= 0 ? (MaxRefreshRate > 0 ? $"up to {MaxRefreshRate} Hz" : "")
        : MaxRefreshRate > _info.RefreshRate ? $"{_info.RefreshRate} Hz (max {MaxRefreshRate})"
        : $"{_info.RefreshRate} Hz";

    protected override string ForWhat => $"for display {Number}";

    public MonitorViewModel Update(MonitorInfo info, MonitorDetails? details)
    {
        _info = info;
        _details = details;
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Resolution));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(TileTip));
        return this;
    }

    // ---- Layout in the "Displays" map ------------------------------------------------
    public double X { get => _x; private set => SetProperty(ref _x, value); }
    public double Y { get => _y; private set => SetProperty(ref _y, value); }
    public double W { get => _w; private set => SetProperty(ref _w, value); }
    public double H { get => _h; private set => SetProperty(ref _h, value); }

    /// <summary>Where the tile is in the map, and how the map relates to the screens (for the preview).</summary>
    /// <param name="scale">Map units per screen pixel.</param>
    /// <param name="area">The screen area the map shows (all displays); its top-left is the map's (0, 0).</param>
    public void Place(double x, double y, double w, double h, double scale, ScreenRect area)
    {
        X = x;
        Y = y;
        W = w;
        H = h;
        _mapScale = scale;
        _mapArea = area;
    }

    /// <summary>
    /// In the "same on all" and "one across all" layouts the tile shows the shared wallpaper's file;
    /// spanned, its status too (one wallpaper for every display). Null: the display's own.
    /// </summary>
    public void ShowShared(WallpaperViewModel? shared, bool spanned)
    {
        _shared = shared;
        _spanned = spanned;
        RefreshTile();
    }

    public void RefreshTile() => OnPropertyChanged(nameof(TileStatus));

    public override string TileStatus =>
        _shared is null ? base.TileStatus : Tile(_spanned ? _shared.Status : Status, _shared);

    // ---- Preview in the map ------------------------------------------------------------
    /// <summary>The wallpaper as it looks on this display, or null for none.</summary>
    public Brush? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
                OnPropertyChanged(nameof(HasPreview));
        }
    }

    public bool HasPreview => _preview is not null;

    /// <summary>Dimmed while the wallpaper isn't running (chosen, but not on the screen).</summary>
    public double PreviewOpacity => _previewDim ? 0.5 : 1.0;

    /// <summary>
    /// Shows <paramref name="path"/> in the tile the way the wallpaper puts it on the screen: with its
    /// <paramref name="fit"/> over <paramref name="area"/> (this display, or all of them when spanned).
    /// </summary>
    public async Task ShowPreviewAsync(Previews previews, string? path, FitMode fit, ScreenRect area, bool dim)
    {
        if (_previewDim != dim)
        {
            _previewDim = dim;
            OnPropertyChanged(nameof(PreviewOpacity));
        }

        var request = (path, fit, area, _x, _y, _mapScale);
        if (Equals(_previewRequest, request))
            return;
        _previewRequest = request;
        if (path is null)
        {
            Preview = null;
            return;
        }

        Thumbnail? thumbnail;
        try { thumbnail = await previews.GetAsync(path); }
        catch (Exception) { thumbnail = null; } // a path Windows won't take: just no preview
        if (Equals(_previewRequest, request)) // nothing newer asked for meanwhile
            Preview = thumbnail is null ? null : BrushFor(thumbnail, fit, area);
    }

    public void ClearPreview()
    {
        _previewRequest = null;
        Preview = null;
    }

    private ImageBrush BrushFor(Thumbnail thumbnail, FitMode fit, ScreenRect area)
    {
        // Where the wallpaper draws the picture over its area, in screen pixels (the same math it uses)…
        var place = ImageLayout.Place(thumbnail.Width, thumbnail.Height, area.Width, area.Height, fit);
        // …then in map units, relative to the inside of this tile.
        double left = _x + TileBorder, top = _y + TileBorder;
        var viewport = new Rect(
            (area.Left - _mapArea.Left + place.X) * _mapScale - left,
            (area.Top - _mapArea.Top + place.Y) * _mapScale - top,
            Math.Max(1, place.Width * _mapScale),
            Math.Max(1, place.Height * _mapScale));
        var brush = new ImageBrush(thumbnail.Image)
        {
            Stretch = Stretch.Fill,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = viewport,
            TileMode = fit == FitMode.Tile ? TileMode.Tile : TileMode.None,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        return brush;
    }
}
