using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>A program: its file (C:\…\blender.exe) and the name people know it by ("Blender").</summary>
public sealed record AppProgram(string Path, string Name)
{
    /// <summary>"blender.exe": what <see cref="AppWatcher"/> looks for.</summary>
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Named after the program's own description (else its product name, else its file name without ".exe").</summary>
    public static AppProgram FromFile(string path)
    {
        string? name = null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription
                : !string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unreadable: the file name will do.
        }
        return new AppProgram(path, name?.Trim() ?? System.IO.Path.GetFileNameWithoutExtension(path));
    }
}

/// <summary>The apps that have a window open right now: the ones to offer when choosing apps to sleep for.</summary>
public static class OpenApps
{
    private const uint GW_OWNER = 4;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    // Parts of Windows that are always running: sleeping while one of them is open would mean never waking up.
    private static readonly HashSet<string> AlwaysRunning = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "LockApp.exe", "ShellHost.exe",
        "dwm.exe", "csrss.exe", "winlogon.exe", "svchost.exe", "sihost.exe", "taskhostw.exe", "ctfmon.exe",
    };

    /// <summary>Part of Windows, always running (like explorer.exe), or ZWallpaper itself.</summary>
    public static bool IsAlwaysRunning(string programFileName) =>
        AlwaysRunning.Contains(programFileName)
        || string.Equals(programFileName, System.IO.Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>Apps with a window open now (shown or minimized), one entry per program, by name.
    /// Not ZWallpaper itself, and not the parts of Windows that are always running.</summary>
    public static List<AppProgram> List()
    {
        var processIds = new HashSet<uint>();
        uint own = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            // Main windows: shown, with a title, not owned by another window, not a tool window.
            if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero || GetWindowTextLengthW(h) == 0)
                return true;
            if ((GetStyle(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0)
                return true;
            // Cloaked: not really on screen (another virtual desktop, a suspended Store app, a ghost window).
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid != own && pid != 0)
                processIds.Add(pid);
            return true;
        }, IntPtr.Zero);

        var apps = new Dictionary<string, AppProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in processIds)
        {
            if (PathOf(pid) is not { } path)
                continue;
            var file = System.IO.Path.GetFileName(path);
            if (!apps.ContainsKey(file) && !IsAlwaysRunning(file))
                apps[file] = AppProgram.FromFile(path);
        }
        return apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The program file of a process, or null if it can't be read.</summary>
    private static string? PathOf(uint processId)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            var path = new StringBuilder(1024);
            int size = path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
