using System.Reflection;

namespace ZWallpaper.Core;

public static class AppInfo
{
    /// <summary>The app's version, e.g. "0.1.0" (from &lt;Version&gt; in ZWallpaper.App.csproj).</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>
    /// True in Debug builds (<c>dotnet run</c>, F5). A dev build keeps its own settings and logs
    /// (<c>%AppData%\ZWallpaper.Dev</c>), single-instance lock and Start with Windows entry, so it
    /// can be tried while the installed app stays untouched. An older installed version could
    /// otherwise read settings it doesn't understand (a new fit mode) and reset them.
    /// </summary>
    public static bool IsDevBuild { get; } =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>"ZWallpaper", or "ZWallpaper (dev)" in a dev build: the window title and tray tooltip.</summary>
    public static string Name { get; } = IsDevBuild ? "ZWallpaper (dev)" : "ZWallpaper";

    private static string ReadVersion()
    {
        var asm = Assembly.GetEntryAssembly();
        var v = asm?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? asm?.GetName().Version?.ToString()
                ?? "?";
        int plus = v.IndexOf('+'); // drop the "+<git commit>" suffix the SDK appends
        return plus > 0 ? v[..plus] : v;
    }
}
