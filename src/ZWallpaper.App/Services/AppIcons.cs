using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ZWallpaper.App.Services;

/// <summary>Programs' icons, as Explorer shows them. Use on the UI thread.</summary>
public static class AppIcons
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000; // 32 px: sharp when shown at 20 px on a scaled display
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program's icon, or Windows' plain program icon if the file is gone; null if neither can be had.</summary>
    public static BitmapSource? Of(string? path)
    {
        var key = path ?? "";
        if (Cache.TryGetValue(key, out var icon))
            return icon;
        bool exists = !string.IsNullOrEmpty(path) && File.Exists(path);
        icon = Load(exists ? path! : ".exe", generic: !exists);
        Cache[key] = icon;
        return icon;
    }

    private static BitmapSource? Load(string path, bool generic)
    {
        var info = new SHFILEINFOW();
        uint flags = SHGFI_ICON | SHGFI_LARGEICON | (generic ? SHGFI_USEFILEATTRIBUTES : 0);
        if (SHGetFileInfoW(path, generic ? FILE_ATTRIBUTE_NORMAL : 0, ref info, (uint)Marshal.SizeOf<SHFILEINFOW>(), flags) == IntPtr.Zero
            || info.hIcon == IntPtr.Zero)
            return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string path, uint fileAttributes, ref SHFILEINFOW info, uint size, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);
}
