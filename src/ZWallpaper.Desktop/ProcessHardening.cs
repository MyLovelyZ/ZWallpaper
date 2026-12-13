using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>Process-wide safety settings, applied once at startup.</summary>
public static class ProcessHardening
{
    /// <summary>
    /// Stops Windows from loading DLLs out of the current directory (classic DLL planting: a
    /// malicious DLL next to a file the user opened). Affects libraries loaded later by anyone in
    /// the process, including libmpv's own on-demand loads.
    /// </summary>
    public static void Apply() => SetDllDirectoryW("");
}
