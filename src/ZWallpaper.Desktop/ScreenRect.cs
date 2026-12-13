namespace ZWallpaper.Desktop;

/// <summary>A rectangle in physical screen pixels (the process is per-monitor DPI aware).</summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    internal static ScreenRect From(Native.NativeMethods.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    public override string ToString() => $"{Width}x{Height} at ({Left},{Top})";
}
