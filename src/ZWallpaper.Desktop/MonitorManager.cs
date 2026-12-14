using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <param name="Id">
/// Stable identifier of the physical monitor (its device interface path), suitable for saving
/// settings. Falls back to <paramref name="DeviceName"/> when Windows doesn't report one.
/// </param>
/// <param name="DeviceName">GDI name like \\.\DISPLAY1. Can change between reboots.</param>
public sealed record MonitorInfo(
    int Index,
    string Id,
    string DeviceName,
    ScreenRect Bounds,
    ScreenRect WorkArea,
    bool IsPrimary,
    uint Dpi,
    int RefreshRate)
{
    /// <summary>Windows display scale, e.g. 1.25 for 125 %.</summary>
    public double Scale => Dpi / 96.0;

    public override string ToString() =>
        $"#{Index} {DeviceName}  {Bounds.Width}x{Bounds.Height} @ {RefreshRate} Hz, scale {Scale:P0}, " +
        $"origin ({Bounds.Left},{Bounds.Top}){(IsPrimary ? "  [primary]" : "")}";
}

/// <summary>
/// Reads the current monitor layout. Values are physical pixels as long as the host
/// process is Per-Monitor DPI Aware v2 (declared in the app manifest).
/// </summary>
public static partial class MonitorManager
{
    /// <summary>All monitors, primary first, then left-to-right.</summary>
    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var handles = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) => { handles.Add(h); return true; }, IntPtr.Zero);

        var raw = new List<MonitorInfo>(handles.Count);
        foreach (var h in handles)
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (!GetMonitorInfoW(h, ref mi))
                continue;

            uint dpi = GetDpiForMonitor(h, MDT_EFFECTIVE_DPI, out var dx, out _) == 0 ? dx : 96;

            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            int hz = EnumDisplaySettingsW(mi.szDevice, ENUM_CURRENT_SETTINGS, ref dm) ? (int)dm.dmDisplayFrequency : 0;

            var dd = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
            string id = EnumDisplayDevicesW(mi.szDevice, 0, ref dd, EDD_GET_DEVICE_INTERFACE_NAME)
                        && !string.IsNullOrEmpty(dd.DeviceID)
                ? dd.DeviceID
                : mi.szDevice;

            raw.Add(new MonitorInfo(
                Index: -1,
                Id: id,
                DeviceName: mi.szDevice,
                Bounds: ScreenRect.From(mi.rcMonitor),
                WorkArea: ScreenRect.From(mi.rcWork),
                IsPrimary: (mi.dwFlags & MONITORINFOF_PRIMARY) != 0,
                Dpi: dpi,
                RefreshRate: hz));
        }

        return raw
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .Select((m, i) => m with { Index = i })
            .ToList();
    }

    /// <summary>The bounding box of all monitors. Its origin can be negative.</summary>
    public static ScreenRect GetVirtualScreen()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new ScreenRect(x, y, x + GetSystemMetrics(SM_CXVIRTUALSCREEN), y + GetSystemMetrics(SM_CYVIRTUALSCREEN));
    }
}
