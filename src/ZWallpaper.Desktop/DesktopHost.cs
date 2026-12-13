using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

public enum DesktopLayout
{
    /// <summary>
    /// Windows 10 / Windows 11 before 24H2. After 0x052C, SHELLDLL_DefView (the icons) lives in a
    /// top-level WorkerW, and a second, empty top-level WorkerW sits right behind it.
    /// </summary>
    Legacy,

    /// <summary>
    /// Windows 11 24H2 and later ("raised desktop"). Progman keeps SHELLDLL_DefView and gets a
    /// WorkerW <em>child</em>; the desktop is composed with DirectComposition.
    /// </summary>
    Raised,
}

/// <summary>Where to parent the wallpaper window. Only matters on <see cref="DesktopLayout.Raised"/>.</summary>
public enum AttachMode
{
    /// <summary>Legacy: the empty WorkerW. Raised: Progman, between SHELLDLL_DefView and WorkerW.</summary>
    Auto,
    /// <summary>Force Progman as parent (raised layout only).</summary>
    Progman,
    /// <summary>Force the WorkerW as parent.</summary>
    WorkerW,
}

/// <summary>
/// Finds the desktop's wallpaper layer and attaches windows to it (the "WorkerW trick").
/// <para>
/// The host .exe must be Per-Monitor DPI Aware v2 and declare Windows 10 compatibility in its
/// manifest; the latter is required for layered child windows, which the raised layout needs.
/// </para>
/// </summary>
public sealed class DesktopHost
{
    private readonly Action<string>? _log;

    public DesktopLayout Layout { get; }
    public IntPtr Progman { get; }
    public IntPtr DefView { get; }
    public IntPtr WorkerW { get; }

    /// <summary>False once explorer.exe has restarted; call <see cref="Locate"/> again.</summary>
    public bool IsAlive => IsWindow(Progman) && IsWindow(WorkerW);

    private DesktopHost(DesktopLayout layout, IntPtr progman, IntPtr defView, IntPtr workerW, Action<string>? log)
    {
        Layout = layout;
        Progman = progman;
        DefView = defView;
        WorkerW = workerW;
        _log = log;
    }

    public static DesktopHost Locate(Action<string>? log = null)
    {
        var progman = FindWindowW("Progman", null);
        if (progman == IntPtr.Zero)
            throw new InvalidOperationException("Progman window not found. Is explorer.exe running as the shell?");

        bool noRedirection = (GetStyle(progman, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
        log?.Invoke($"Progman {DesktopDiagnostics.Hex(progman)} (WS_EX_NOREDIRECTIONBITMAP={noRedirection})");

        for (int attempt = 0; attempt < 10; attempt++)
        {
            // Ask Progman to spawn the WorkerW behind the icons. (0xD, 0x1) is what current
            // wallpaper engines send; plain (0, 0) is the older variant, tried as a fallback.
            var wParam = attempt % 2 == 0 ? new IntPtr(0xD) : IntPtr.Zero;
            var lParam = attempt % 2 == 0 ? new IntPtr(0x1) : IntPtr.Zero;
            SendMessageTimeoutW(progman, WM_SPAWN_WORKER, wParam, lParam, SMTO_NORMAL, 1000, out _);

            // Raised layout (24H2+): both live inside Progman.
            var defViewInProgman = FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            var workerChild = FindWindowExW(progman, IntPtr.Zero, "WorkerW", null);
            if (defViewInProgman != IntPtr.Zero && workerChild != IntPtr.Zero)
                return new DesktopHost(DesktopLayout.Raised, progman, defViewInProgman, workerChild, log);

            // Legacy layout: find the top-level window hosting SHELLDLL_DefView; the wallpaper
            // WorkerW is the next top-level WorkerW after it in z-order.
            IntPtr defView = IntPtr.Zero, workerW = IntPtr.Zero;
            EnumWindows((top, _) =>
            {
                var dv = FindWindowExW(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv == IntPtr.Zero)
                    return true;
                defView = dv;
                workerW = FindWindowExW(IntPtr.Zero, top, "WorkerW", null);
                return false;
            }, IntPtr.Zero);

            if (defView != IntPtr.Zero && workerW != IntPtr.Zero)
                return new DesktopHost(DesktopLayout.Legacy, progman, defView, workerW, log);

            log?.Invoke($"WorkerW not ready yet (attempt {attempt + 1}), retrying…");
            Thread.Sleep(150);
        }

        throw new InvalidOperationException(
            "Could not find a WorkerW behind the desktop icons. Run with --diag and inspect the window tree.");
    }

    /// <summary>
    /// Re-parents <paramref name="hwnd"/> (created by <see cref="WallpaperWindow"/>) into the
    /// wallpaper layer, sizes it to <paramref name="screenRect"/> and shows it.
    /// </summary>
    /// <param name="layered">Raised layout only: add WS_EX_LAYERED so DirectComposition draws it.</param>
    public void Attach(IntPtr hwnd, ScreenRect screenRect, AttachMode mode = AttachMode.Auto, bool layered = true)
    {
        // A window being re-parented should be a real child: swap WS_POPUP for WS_CHILD.
        var style = GetStyle(hwnd, GWL_STYLE);
        SetStyle(hwnd, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);

        IntPtr parent;
        if (Layout == DesktopLayout.Raised)
        {
            if (layered)
            {
                SetStyle(hwnd, GWL_EXSTYLE, GetStyle(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED);
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            }
            parent = mode == AttachMode.WorkerW ? WorkerW : Progman;
        }
        else
        {
            if (mode == AttachMode.Progman)
                _log?.Invoke("AttachMode.Progman only applies to the raised (24H2+) layout; using WorkerW.");
            parent = WorkerW;
        }

        if (SetParent(hwnd, parent) == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 0)
                throw new Win32Exception(err, "SetParent failed");
        }

        if (parent == Progman)
        {
            const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            // "Insert after" = directly below: we sit right under the icons.
            SetWindowPos(hwnd, DefView, 0, 0, 0, 0, flags);
            // Keep WorkerW (the static wallpaper) at the very bottom. Don't place it directly under
            // us: that would put it above other wallpaper engines' windows (e.g. Lively) and hide them.
            SetWindowPos(WorkerW, HWND_BOTTOM, 0, 0, 0, 0, flags);
        }

        Place(hwnd, screenRect);
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);

        _log?.Invoke($"Attached {DesktopDiagnostics.Hex(hwnd)} to {ClassOf(parent)} {DesktopDiagnostics.Hex(parent)} " +
                     $"(layout={Layout}, layered={layered && Layout == DesktopLayout.Raised})");
    }

    /// <summary>Moves an attached window so it covers <paramref name="screenRect"/> (screen coordinates).</summary>
    public static void Place(IntPtr hwnd, ScreenRect screenRect)
    {
        // The parent spans the whole virtual screen and its client origin is not necessarily (0,0)
        // in screen space (monitors left of / above the primary have negative coordinates).
        var parent = GetAncestor(hwnd, GA_PARENT);
        var pts = new[] { new POINT(screenRect.Left, screenRect.Top), new POINT(screenRect.Right, screenRect.Bottom) };
        MapWindowPoints(IntPtr.Zero, parent, pts, 2);

        int width = pts[1].X - pts[0].X, height = pts[1].Y - pts[0].Y;
        SetWindowPos(hwnd, IntPtr.Zero, pts[0].X, pts[0].Y, width, height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        // Resize the renderer's own child window (mpv creates one inside ours) to match.
        // Async, because that window belongs to the renderer's thread.
        for (var child = GetWindow(hwnd, GW_CHILD); child != IntPtr.Zero; child = GetWindow(child, GW_HWNDNEXT))
            SetWindowPos(child, IntPtr.Zero, 0, 0, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    /// <summary>True once explorer.exe has created the desktop (it may not have yet right after sign-in).</summary>
    public static bool IsShellReady()
    {
        var progman = FindWindowW("Progman", null);
        return progman != IntPtr.Zero && IsWindowVisible(progman);
    }

    /// <summary>
    /// Re-applies the current static wallpaper so Windows repaints the desktop. Call after removing
    /// a wallpaper window; otherwise its last frame can stay on screen (legacy layout).
    /// </summary>
    public static void RefreshWallpaper()
    {
        var sb = new StringBuilder(1024);
        if (SystemParametersInfoGet(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            SystemParametersInfoSet(SPI_SETDESKWALLPAPER, 0, sb.ToString(), 0);
    }

    public string Describe() =>
        $"Desktop layout: {Layout}{(Layout == DesktopLayout.Raised ? " (Windows 11 24H2+)" : "")}\n" +
        $"  Progman          {DesktopDiagnostics.Hex(Progman)}\n" +
        $"  SHELLDLL_DefView {DesktopDiagnostics.Hex(DefView)}  (desktop icons)\n" +
        $"  WorkerW          {DesktopDiagnostics.Hex(WorkerW)}  (wallpaper layer)";
}
