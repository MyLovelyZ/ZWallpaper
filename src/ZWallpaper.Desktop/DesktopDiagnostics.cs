using System.Text;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>Prints the Progman/WorkerW window tree: the first thing to look at when the wallpaper doesn't show.</summary>
public static class DesktopDiagnostics
{
    public static string Hex(IntPtr h) => $"0x{h.ToInt64():X8}";

    /// <param name="highlight">Windows to mark in the output (e.g. our own wallpaper window).</param>
    public static string DumpTree(params IntPtr[] highlight)
    {
        var tops = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (ClassOf(h) is "Progman" or "WorkerW")
                tops.Add(h);
            return true;
        }, IntPtr.Zero);

        var sb = new StringBuilder();
        sb.AppendLine("Desktop window tree (top-level Progman/WorkerW, z-order top -> bottom):");
        foreach (var h in tops)
            Dump(sb, h, depth: 1, maxDepth: 3, highlight);
        return sb.ToString();
    }

    private static void Dump(StringBuilder sb, IntPtr h, int depth, int maxDepth, IntPtr[] highlight)
    {
        GetWindowRect(h, out var r);
        sb.Append(' ', depth * 2)
          .Append(Hex(h)).Append(' ')
          .Append(ClassOf(h).PadRight(22))
          .Append(IsWindowVisible(h) ? "visible " : "hidden  ")
          .Append($"[{r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}] ")
          .Append($"ex=0x{GetStyle(h, GWL_EXSTYLE):X8}");
        if (Array.IndexOf(highlight, h) >= 0)
            sb.Append("   <== ZWallpaper");
        sb.AppendLine();

        if (depth >= maxDepth)
            return;
        for (var c = GetWindow(h, GW_CHILD); c != IntPtr.Zero; c = GetWindow(c, GW_HWNDNEXT))
            Dump(sb, c, depth + 1, maxDepth, highlight);
    }
}
