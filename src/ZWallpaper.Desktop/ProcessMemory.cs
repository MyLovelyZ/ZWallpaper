using System.Runtime;
using System.Runtime.InteropServices;

namespace ZWallpaper.Desktop;

/// <summary>Gives memory back to Windows when the app goes quiet (settings window closed, startup done).</summary>
public static class ProcessMemory
{
    /// <summary>
    /// Compacts the .NET heap and then trims the working set: pages nobody is touching (startup
    /// code, the closed window's leftovers) leave RAM. Pages that are in use, like the video
    /// player's, come straight back on their next access.
    /// </summary>
    public static void Trim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, nint minimum, nint maximum, uint flags);
}
