using System.Reflection;

namespace ZWallpaper.Core;

public static class AppInfo
{
    /// <summary>The app's version, e.g. "0.1.0" (from &lt;Version&gt; in ZWallpaper.App.csproj).</summary>
    public static string Version { get; } = ReadVersion();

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
