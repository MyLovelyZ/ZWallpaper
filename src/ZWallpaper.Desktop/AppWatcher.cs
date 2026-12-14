using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZWallpaper.Desktop;

/// <summary>
/// Tells when one of the chosen apps (by program file name, like "blender.exe") is running.
/// While none is, it looks at the list of processes every <see cref="PollInterval"/> (a fraction of a
/// millisecond of CPU time). While one is, it waits on the process itself and costs nothing at all until it
/// exits. <see cref="Changed"/> is raised on the watcher's own thread.
/// </summary>
public sealed class AppWatcher : IDisposable
{
    private const int MaxWaits = 60; // WaitHandle.WaitAny takes at most 64 handles
    private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;
    private HashSet<string> _apps = new(StringComparer.OrdinalIgnoreCase);
    private string? _running;
    private int _disposed;

    public AppWatcher()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "ZWallpaper.AppWatcher" };
        _thread.Start();
    }

    /// <summary>How often to look for the apps while none of them is running.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The program file name of a running one (as given to <see cref="Watch"/>), or null when none is.</summary>
    public string? Running => Volatile.Read(ref _running);

    /// <summary><see cref="Running"/> changed.</summary>
    public event Action<string?>? Changed;

    /// <summary>Problems worth logging.</summary>
    public event Action<string>? Diagnostics;

    /// <summary>Which apps to look for, by program file name ("blender.exe"). Empty: none.</summary>
    public void Watch(IEnumerable<string> programFileNames)
    {
        var apps = new HashSet<string>(programFileNames.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return;
            _apps = apps;
            _wake.Set();
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                HashSet<string> apps;
                lock (_gate)
                    apps = _apps;

                var found = apps.Count == 0 ? [] : RunningProcesses.Find(apps);
                Report(found.Count > 0 ? apps.First(a => a.Equals(found[0].Exe, StringComparison.OrdinalIgnoreCase)) : null);

                var exits = found.Take(MaxWaits).Select(p => ProcessExit.Open(p.Id)).OfType<ProcessExit>().ToList();
                try
                {
                    // Waiting on every one of them that could be opened: woken the moment one exits, then look again.
                    var timeout = apps.Count == 0 ? Timeout.InfiniteTimeSpan
                        : found.Count == 0 || exits.Count < found.Count ? PollInterval
                        : Recheck;
                    WaitHandle[] waits = [_stop, _wake, .. exits];
                    if (WaitHandle.WaitAny(waits, timeout) == 0)
                        return;
                }
                finally
                {
                    foreach (var exit in exits)
                        exit.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Report(null);
            Diagnostics?.Invoke($"The app watcher stopped: {ex.Message}");
        }
    }

    private void Report(string? running)
    {
        if (string.Equals(Volatile.Read(ref _running), running, StringComparison.OrdinalIgnoreCase))
            return;
        Volatile.Write(ref _running, running);
        try { Changed?.Invoke(running); }
        catch { /* a handler's problem must not stop the watching */ }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            _stop.Set();
        }
        // The events are left to the GC: the thread may still be on its way out of a wait on them.
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>A process's handle, signalled when it exits.</summary>
    private sealed class ProcessExit : WaitHandle
    {
        private const uint SYNCHRONIZE = 0x00100000;

        private ProcessExit(SafeWaitHandle handle) => SafeWaitHandle = handle;

        /// <summary>Null when it can't be opened (already gone, or protected).</summary>
        public static ProcessExit? Open(uint processId)
        {
            var handle = OpenProcess(SYNCHRONIZE, false, processId);
            return handle == IntPtr.Zero ? null : new ProcessExit(new SafeWaitHandle(handle, ownsHandle: true));
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);
    }
}

/// <summary>The processes running right now, read with a Toolhelp snapshot (no handles opened, nothing kept).</summary>
public static class RunningProcesses
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>The running processes whose program file name is in <paramref name="programFileNames"/>.</summary>
    public static List<(uint Id, string Exe)> Find(IReadOnlySet<string> programFileNames)
    {
        var found = new List<(uint, string)>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == InvalidHandle)
            return found;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                if (programFileNames.Contains(entry.szExeFile))
                    found.Add((entry.th32ProcessID, entry.szExeFile));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return found;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
