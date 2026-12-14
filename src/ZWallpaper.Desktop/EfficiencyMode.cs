using System.Runtime.InteropServices;

namespace ZWallpaper.Desktop;

/// <summary>
/// Windows' Efficiency mode for this process, the same as Task Manager's (the leaf icon): its threads run at
/// the lowest priority, only when nothing else wants the CPU, and on the slow, frugal cores at low clock speeds.
/// </summary>
public static class EfficiencyMode
{
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint IDLE_PRIORITY_CLASS = 0x40;
    private const uint NORMAL_PRIORITY_CLASS = 0x20;

    /// <summary>On, or back to normal (Windows decides again). Returns false if Windows refused.</summary>
    public static bool Set(bool on)
    {
        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = on ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0, // 0: no say of ours, Windows decides
            StateMask = on ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
        };
        var process = GetCurrentProcess();
        bool throttled = SetProcessInformation(process, ProcessPowerThrottling, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        bool priority = SetPriorityClass(process, on ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);
        return throttled && priority;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass,
        ref PROCESS_POWER_THROTTLING_STATE information, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);
}
