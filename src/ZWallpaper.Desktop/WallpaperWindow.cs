using System.ComponentModel;
using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>
/// A borderless, black, non-activating, click-through window that a renderer (mpv, WebView2…)
/// draws into, or that shows a still picture itself (<see cref="SetPicture"/>).
/// It is created as a hidden top-level popup; <see cref="DesktopHost.Attach"/>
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

    // A still image to draw: an image wallpaper, or a video's last frame while its player is unloaded.
    // Otherwise null: mpv draws in a child window.
    private GdiBitmap? _picture;

    public IntPtr Handle { get; private set; }

    /// <summary>The window still exists. Safe to call from any thread.</summary>
    public bool IsAlive => Handle is var h && h != IntPtr.Zero && IsWindow(h);

    /// <summary>
    /// Shows <paramref name="picture"/>, drawn at the window's size, and frees the previous one.
    /// The window owns it from now on. Call on the window's thread.
    /// </summary>
    public void SetPicture(GdiBitmap picture)
    {
        if (Handle == IntPtr.Zero)
        {
            picture.Dispose(); // already destroyed
            return;
        }
        var old = _picture;
        _picture = picture;
        old?.Dispose();
        InvalidateRect(Handle, IntPtr.Zero, false);
    }

    /// <summary>Frees the picture: the window is plain black again, or covered by a renderer. Call on the window's thread.</summary>
    public void ClearPicture()
    {
        var old = _picture;
        _picture = null;
        old?.Dispose();
        if (old is not null && Handle != IntPtr.Zero)
            InvalidateRect(Handle, IntPtr.Zero, true);
    }

    /// <summary>WM_PAINT: copies the picture to the screen.</summary>
    private void Paint(IntPtr hWnd, GdiBitmap picture)
    {
        var hdc = BeginPaint(hWnd, out var ps);
        try
        {
            Draw(hWnd, hdc, picture, ps.rcPaint);
        }
        finally
        {
            EndPaint(hWnd, ref ps);
        }
    }

    /// <summary>Draws the picture on <paramref name="hdc"/>: as is, or stretched (quick and rough) while a correctly sized one is on its way.</summary>
    private static void Draw(IntPtr hWnd, IntPtr hdc, GdiBitmap picture, RECT area)
    {
        GetClientRect(hWnd, out var client);
        var memory = CreateCompatibleDC(hdc);
        var previous = SelectObject(memory, picture.Handle);
        int width = client.Right - client.Left, height = client.Bottom - client.Top;
        if (width == picture.Width && height == picture.Height)
        {
            BitBlt(hdc, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, memory, area.Left, area.Top, SRCCOPY);
        }
        else
        {
            SetStretchBltMode(hdc, HALFTONE);
            SetBrushOrgEx(hdc, 0, 0, IntPtr.Zero);
            StretchBlt(hdc, 0, 0, width, height, memory, 0, 0, picture.Width, picture.Height, SRCCOPY);
        }
        SelectObject(memory, previous);
        DeleteDC(memory);
    }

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

            case WM_ERASEBKGND:
                // With a picture, WM_PAINT covers every pixel: skip the black fill (no flicker).
                if (s_windows.TryGetValue(hWnd, out var erasing) && erasing._picture is not null)
                    return new IntPtr(1);
                break;

            case WM_PAINT:
                if (s_windows.TryGetValue(hWnd, out var painting) && painting._picture is { } picture)
                {
                    try { painting.Paint(hWnd, picture); }
                    catch { /* never let an exception escape a WndProc */ }
                    return IntPtr.Zero;
                }
                break;

            case WM_PRINTCLIENT:
                // Screenshot tools (PrintWindow) ask for the picture this way.
                if (s_windows.TryGetValue(hWnd, out var printing) && printing._picture is { } printed)
                {
                    try
                    {
                        GetClientRect(hWnd, out var all);
                        Draw(hWnd, wParam, printed, all);
                    }
                    catch { /* never let an exception escape a WndProc */ }
                    return IntPtr.Zero;
                }
                break;

            case WM_DESTROY:
                if (s_windows.Remove(hWnd, out var window))
                {
                    window.Handle = IntPtr.Zero;
                    window._picture?.Dispose();
                    window._picture = null;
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
