using System.ComponentModel;
using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>
/// A borderless, black, non-activating, click-through window that a renderer (mpv, WebView2…)
/// draws into. It is created as a hidden top-level popup; <see cref="DesktopHost.Attach"/>
/// then re-parents it into the desktop's wallpaper layer.
/// Create, use and dispose it on the thread that runs <see cref="MessageLoop.Run"/>.
/// </summary>
public sealed class WallpaperWindow : IDisposable
{
    private const string ClassName = "ZWallpaper.Surface";

    // The delegate must stay alive for as long as any window of this class exists.
    private static readonly WndProc s_wndProc = WindowProc;
    private static readonly Dictionary<IntPtr, WallpaperWindow> s_windows = new();
    private static bool s_registered;

    public IntPtr Handle { get; private set; }

    /// <summary>The window still exists. Safe to call from any thread.</summary>
    public bool IsAlive => Handle is var h && h != IntPtr.Zero && IsWindow(h);

    /// <summary>Raised when the window is destroyed — by us, or because its parent (explorer) went away.</summary>
    public event EventHandler? Destroyed;

    private WallpaperWindow(IntPtr handle) => Handle = handle;

    public static WallpaperWindow Create(ScreenRect screenRect)
    {
        var hInstance = GetModuleHandleW(null);
        EnsureClassRegistered(hInstance);

        var hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
            ClassName,
            "ZWallpaper",
            WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed");

        var window = new WallpaperWindow(hwnd);
        s_windows[hwnd] = window;
        return window;
    }

    /// <summary>Asks the window to close. Safe to call from any thread.</summary>
    public void Close()
    {
        var h = Handle;
        if (h != IntPtr.Zero)
            PostMessageW(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose()
    {
        var h = Handle;
        if (h != IntPtr.Zero && IsWindow(h))
            DestroyWindow(h);
    }

    private static void EnsureClassRegistered(IntPtr hInstance)
    {
        if (s_registered)
            return;

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = hInstance,
            hbrBackground = GetStockObject(BLACK_BRUSH),
            lpszClassName = ClassName,
        };

        if (RegisterClassExW(ref wc) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed");

        s_registered = true;
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_NCHITTEST:
                // Never take mouse input: let it fall through to the desktop icons.
                return new IntPtr(HTTRANSPARENT);

            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE);

            case WM_DESTROY:
                if (s_windows.Remove(hWnd, out var window))
                {
                    window.Handle = IntPtr.Zero;
                    try { window.Destroyed?.Invoke(window, EventArgs.Empty); }
                    catch { /* an exception escaping a WndProc would kill the process */ }
                }
                break;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}

/// <summary>A plain Win32 message pump for the thread that owns the wallpaper windows.</summary>
public static class MessageLoop
{
    public static void Run()
    {
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    /// <summary>Ends <see cref="Run"/>. Must be called on the message-loop thread.</summary>
    public static void Quit(int exitCode = 0) => PostQuitMessage(exitCode);
}
