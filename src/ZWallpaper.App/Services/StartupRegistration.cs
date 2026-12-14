using Microsoft.Win32;
using ZWallpaper.Core;

namespace ZWallpaper.App.Services;

/// <summary>"Start with Windows" via HKCU\...\Run. Starts minimized to the tray.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string ValueName = AppInfo.IsDevBuild ? "ZWallpaper (dev)" : "ZWallpaper";

    private static string Command => $"\"{Environment.ProcessPath}\" --minimized";

    /// <summary>
    /// True only if the entry starts <em>this</em> exe. An entry left by another copy (an old
    /// install, a dev build) counts as off, so ticking the box points it here.
    /// </summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value
                && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
            key.SetValue(ValueName, Command);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
