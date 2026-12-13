using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>
/// A visible app window that hides a monitor's wallpaper: either fullscreen (covers the whole monitor)
/// or maximized (fills the monitor except the taskbar).
/// </summary>
public sealed record FullscreenWindow(IntPtr Handle, ScreenRect Bounds, uint ProcessId, string ClassName, bool IsMaximized)
{
    /// <summary>Fullscreen: covers all of <paramref name="monitor"/>. Maximized: is maximized on it.</summary>
    public bool Covers(ScreenRect monitor) =>
        IsMaximized ? FullscreenDetector.CenterIn(Bounds, monitor) : FullscreenDetector.Covers(Bounds, monitor);

    public string Describe() => $"{AppName} is {(IsMaximized ? "maximized" : "fullscreen")} on this display";

    /// <summary>Known name, if any; otherwise <see cref="AppName"/> looks it up from the process.</summary>
    public string? Name { get; init; }

    /// <summary>Friendly app name, e.g. "Google Chrome", falling back to the process name.</summary>
    public string AppName => Name ?? FullscreenDetector.AppNameOf(ProcessId);
}

/// <summary>
/// Finds windows that hide monitors: fullscreen ones, and optionally maximized ones.
/// </summary>
public static class FullscreenDetector
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW",                              // the desktop itself
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd",         // taskbars
        "XamlExplorerHostIslandWindow",                    // Alt+Tab / Task View (brief, would cause flicker)
        "Windows.UI.Core.CoreWindow",                      // Start, Search, notification center
    };

    private static readonly ConcurrentDictionary<uint, string> AppNames = new();

    /// <summary>Visible app windows that fully cover at least one of <paramref name="areas"/>
    /// (or, with <paramref name="includeMaximized"/>, are maximized on one of them). Top-most first.</summary>
    public static List<FullscreenWindow> Find(IReadOnlyCollection<ScreenRect> areas, bool includeMaximized = false)
    {
        var result = new List<FullscreenWindow>();
        if (areas.Count == 0)
            return result;

        uint ownPid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h))
                return true;

            // Overlays (NVIDIA, Discord, Steam…) are click-through, tool or no-activate windows. Real apps aren't.
            uint ex = GetStyle(h, GWL_EXSTYLE);
            if ((ex & (WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0)
                return true;

            // Layered windows faded (nearly) all the way out don't hide anything.
            if ((ex & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(h, out uint _, out byte alpha, out uint flags)
                && (flags & LWA_ALPHA) != 0 && alpha < 16)
                return true;

            // Cloaked = not actually shown (other virtual desktop, suspended UWP app…).
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var bounds = BoundsOf(h);
            bool fullscreen = areas.Any(a => Covers(bounds, a));
            bool maximized = !fullscreen && includeMaximized && IsZoomed(h) && areas.Any(a => CenterIn(bounds, a));
            if (!fullscreen && !maximized)
                return true;

            GetWindowThreadProcessId(h, out uint pid);
            if (pid == ownPid)
                return true;
            var cls = ClassOf(h);
            if (IgnoredClasses.Contains(cls))
                return true;

            result.Add(new FullscreenWindow(h, bounds, pid, cls, IsMaximized: maximized));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    internal static bool Covers(ScreenRect window, ScreenRect area) =>
        window.Left <= area.Left && window.Top <= area.Top && window.Right >= area.Right && window.Bottom >= area.Bottom;

    /// <summary>A maximized window belongs to the monitor its center is on.</summary>
    internal static bool CenterIn(ScreenRect window, ScreenRect area)
    {
        int cx = window.Left + window.Width / 2, cy = window.Top + window.Height / 2;
        return cx >= area.Left && cx < area.Right && cy >= area.Top && cy < area.Bottom;
    }

    /// <summary>The visible frame (without the invisible resize borders), in physical pixels.</summary>
    private static ScreenRect BoundsOf(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0)
            GetWindowRect(h, out r);
        return ScreenRect.From(r);
    }

    internal static string AppNameOf(uint pid)
    {
        if (AppNames.TryGetValue(pid, out var name))
            return name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            try
            {
                using var module = p.MainModule;
                var description = module?.FileVersionInfo.FileDescription;
                name = string.IsNullOrWhiteSpace(description) ? p.ProcessName : description.Trim();
            }
            catch
            {
                name = p.ProcessName; // elevated/protected processes don't expose their modules
            }
        }
        catch
        {
            name = "An app";
        }
        if (AppNames.Count > 256)
            AppNames.Clear();
        AppNames[pid] = name;
        return name;
    }
}
