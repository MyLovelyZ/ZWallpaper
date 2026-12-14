using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>What Windows knows about a display beyond where it is: its name and its fastest refresh rate.</summary>
/// <param name="Name">"Lenovo L27q-30", "Built-in display" for a laptop's own screen, or "Display" if unknown.</param>
/// <param name="MaxRefreshRate">The highest refresh rate (Hz) at the display's current resolution, 0 if unknown.</param>
public sealed record MonitorDetails(string Name, int MaxRefreshRate);

public static partial class MonitorManager
{
    /// <summary>
    /// Names and fastest refresh rates, keyed by <see cref="MonitorInfo.Id"/>. Slower than
    /// <see cref="GetMonitors"/> (it walks every display mode), so it's for the window, not for the engine.
    /// </summary>
    public static IReadOnlyDictionary<string, MonitorDetails> GetDetails(IEnumerable<MonitorInfo> monitors)
    {
        List<Target> targets;
        try { targets = ReadTargets(); }
        catch (Exception) { targets = []; } // no names then, but never a crash over a label

        var result = new Dictionary<string, MonitorDetails>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in monitors)
        {
            // The device path is the same id we use; the GDI name is the fallback (e.g. when cloned).
            var target = targets.FirstOrDefault(t => string.Equals(t.DevicePath, m.Id, StringComparison.OrdinalIgnoreCase))
                         ?? targets.FirstOrDefault(t => string.Equals(t.GdiName, m.DeviceName, StringComparison.OrdinalIgnoreCase));
            result[m.Id] = new MonitorDetails(NameOf(target), MaxRefreshRate(m));
        }
        return result;
    }

    /// <summary>The fastest mode Windows offers for this display at its current size (either way round).</summary>
    private static int MaxRefreshRate(MonitorInfo monitor)
    {
        int width = monitor.Bounds.Width, height = monitor.Bounds.Height, max = 0;
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        for (int i = 0; EnumDisplaySettingsW(monitor.DeviceName, i, ref dm); i++)
        {
            bool sameSize = (dm.dmPelsWidth == width && dm.dmPelsHeight == height)
                            || (dm.dmPelsWidth == height && dm.dmPelsHeight == width);
            if (sameSize && dm.dmDisplayFrequency > 1) // 0 and 1 mean "the hardware's default"
                max = Math.Max(max, (int)dm.dmDisplayFrequency);
        }
        return Math.Max(max, monitor.RefreshRate);
    }

    // ---- Names ----------------------------------------------------------------------------------

    private sealed record Target(string GdiName, string DevicePath, string EdidName, string? Maker, bool BuiltIn);

    /// <summary>Makers by the three-letter code in a monitor's EDID. Unknown codes just use the EDID name.</summary>
    private static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ACR"] = "Acer", ["AOC"] = "AOC", ["APP"] = "Apple", ["AUS"] = "ASUS", ["BNQ"] = "BenQ",
        ["DEL"] = "Dell", ["EIZ"] = "EIZO", ["ENC"] = "EIZO", ["FUS"] = "Fujitsu", ["GBT"] = "Gigabyte",
        ["GSM"] = "LG", ["HPN"] = "HP", ["HWP"] = "HP", ["HSD"] = "HannStar", ["IVM"] = "iiyama",
        ["LEN"] = "Lenovo", ["MSI"] = "MSI", ["NEC"] = "NEC", ["PHL"] = "Philips", ["SAM"] = "Samsung",
        ["SHP"] = "Sharp", ["SNY"] = "Sony", ["VSC"] = "ViewSonic", ["XMI"] = "Xiaomi",
    };

    /// <summary>"Lenovo L27q-30": the EDID name with its maker spelled out.</summary>
    private static string NameOf(Target? target)
    {
        if (target is null)
            return "Display";
        if (target.BuiltIn)
            return "Built-in display"; // a laptop panel's EDID name is a part number like "NE160QDM-NY1"

        var name = target.EdidName.Trim();
        var maker = target.Maker is { } code ? Makers.GetValueOrDefault(code) : null;
        if (name.Length == 0)
            return maker is null ? "Display" : $"{maker} display";
        if (maker is null)
            return name;
        if (target.Maker is { } c && name.StartsWith(c + " ", StringComparison.OrdinalIgnoreCase))
            return maker + name[c.Length..];                     // "LEN L27q-30" → "Lenovo L27q-30"
        if (name.StartsWith(maker, StringComparison.OrdinalIgnoreCase))
            return maker + name[maker.Length..];                 // "DELL U2720Q" → "Dell U2720Q"
        return $"{maker} {name}";                                // "Odyssey G7" → "Samsung Odyssey G7"
    }

    /// <summary>Every active display path: the GDI name it is shown as, and the monitor's own name.</summary>
    private static List<Target> ReadTargets()
    {
        var targets = new List<Target>();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
                return targets;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = Marshal.AllocHGlobal((int)Math.Max(1, modeCount) * ModeInfoSize);
            try
            {
                int rc = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (rc == ERROR_INSUFFICIENT_BUFFER)
                    continue; // displays changed in between: ask again
                if (rc != 0)
                    return targets;
            }
            finally
            {
                Marshal.FreeHGlobal(modes);
            }

            foreach (var path in paths.Take((int)pathCount))
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                source.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                source.header.adapterId = path.sourceInfo.adapterId;
                source.header.id = path.sourceInfo.id;
                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                target.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                target.header.adapterId = path.targetInfo.adapterId;
                target.header.id = path.targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || DisplayConfigGetDeviceInfo(ref target) != 0)
                    continue;

                bool fromEdid = (target.flags & 1) != 0;
                targets.Add(new Target(
                    source.viewGdiDeviceName ?? "",
                    target.monitorDevicePath ?? "",
                    fromEdid ? target.monitorFriendlyDeviceName ?? "" : "",
                    (target.flags & 4) != 0 ? MakerCode(target.edidManufactureId) : null,
                    IsBuiltIn(target.outputTechnology)));
            }
            return targets;
        }
        return targets;
    }

    private static bool IsBuiltIn(uint outputTechnology) => outputTechnology is
        OUTPUT_TECHNOLOGY_INTERNAL or OUTPUT_TECHNOLOGY_LVDS or OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED or OUTPUT_TECHNOLOGY_UDI_EMBEDDED;

    /// <summary>The three letters packed into the EDID manufacturer id (stored big-endian), e.g. "LEN".</summary>
    private static string? MakerCode(ushort raw)
    {
        static string? Letters(int v)
        {
            char a = (char)('A' - 1 + ((v >> 10) & 31)), b = (char)('A' - 1 + ((v >> 5) & 31)), c = (char)('A' - 1 + (v & 31));
            return a is >= 'A' and <= 'Z' && b is >= 'A' and <= 'Z' && c is >= 'A' and <= 'Z' ? $"{a}{b}{c}" : null;
        }
        return Letters((raw >> 8) | ((raw & 0xFF) << 8)) ?? Letters(raw);
    }

    // ---- DisplayConfig interop ------------------------------------------------------------------

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const uint OUTPUT_TECHNOLOGY_LVDS = 6;
    private const uint OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED = 11;
    private const uint OUTPUT_TECHNOLOGY_UDI_EMBEDDED = 13;
    private const uint OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000;
    private const int ModeInfoSize = 64; // DISPLAYCONFIG_MODE_INFO: not read, only room for it

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags; // 1: name from EDID, 2: name forced, 4: EDID ids valid
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, IntPtr modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);
}
