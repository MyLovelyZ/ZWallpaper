using System.ComponentModel;
using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>
/// A 32-bit, top-down bitmap (DIB section) that GDI can draw, with direct access to its pixels
/// (BGRA, <see cref="Stride"/> bytes per row). A still wallpaper is one of these, screen-sized.
/// </summary>
public sealed class GdiBitmap : IDisposable
{
    private IntPtr _handle;

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>The first pixel's address. Valid until <see cref="Dispose"/>.</summary>
    public IntPtr Bits { get; }

    public IntPtr Handle => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(GdiBitmap));

    private GdiBitmap(IntPtr handle, IntPtr bits, int width, int height)
    {
        _handle = handle;
        Bits = bits;
        Width = width;
        Height = height;
    }

    /// <summary>A new bitmap, all black. Safe to fill from any thread.</summary>
    public static GdiBitmap Create(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // negative = top-down rows, like WPF and WIC
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };
        var handle = CreateDIBSection(IntPtr.Zero, ref header, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
        if (handle == IntPtr.Zero || bits == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Couldn't create a {width}x{height} bitmap");
        return new GdiBitmap(handle, bits, width, height);
    }

    /// <summary>The pixel as 0xAARRGGBB.</summary>
    public uint GetPixel(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        _ = Handle; // throws once disposed
        return unchecked((uint)Marshal.ReadInt32(Bits, y * Stride + x * 4));
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero)
            DeleteObject(h);
        GC.SuppressFinalize(this);
    }

    ~GdiBitmap()
    {
        var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero)
            DeleteObject(h);
    }
}
