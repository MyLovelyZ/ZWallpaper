using System.Runtime.InteropServices;
using System.Windows.Interop;
using ZWallpaper.Core;

namespace ZWallpaper.App.Services;

/// <summary>One entry of the tray menu. <see cref="Separator"/> draws a line.</summary>
public sealed record TrayMenuItem(string? Text, Action? Click = null)
{
    public static readonly TrayMenuItem Separator = new(Text: null);
}

/// <summary>
/// The notification-area icon: the app keeps running here when the window is closed.
/// Plain Shell_NotifyIcon + a Win32 popup menu, so the app doesn't need Windows Forms
/// (about 8 MB less to download). Create and use it on the UI thread.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const uint IconId = 1;

    private readonly Action _open;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private readonly IntPtr _icon;
    private readonly bool _iconShared;
    private Action? _balloonClick;
    private bool _hintShown;
    private bool _disposed;

    /// <param name="open">Left click (or Enter) on the icon.</param>
    /// <param name="menu">Builds the right-click menu each time it opens. The first item is shown in bold.</param>
    public TrayIcon(Action open, Func<IReadOnlyList<TrayMenuItem>> menu)
    {
        _open = open;
        _menu = menu;

        // A hidden top-level window (not message-only): it receives the TaskbarCreated broadcast,
        // and SetForegroundWindow works on it, which the popup menu needs to close properly.
        _window = new HwndSource(new HwndSourceParameters("ZWallpaper.Tray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080,          // WS_EX_TOOLWINDOW: no taskbar button
        });
        _window.AddHook(WndProc);
        _taskbarCreated = (int)RegisterWindowMessageW("TaskbarCreated");

        EnableDarkMenus(_window.Handle);
        (_icon, _iconShared) = LoadAppIcon();
        Add();
    }

    /// <summary>The first time the window is closed, explain that the app is still running.</summary>
    public void ShowHintOnce()
    {
        if (_hintShown)
            return;
        _hintShown = true;
        ShowBalloon("ZWallpaper is still running", "Your wallpapers keep playing. Right-click the tray icon to exit.");
    }

    /// <summary>A notification next to the tray. <paramref name="onClick"/> runs if the user clicks it.</summary>
    public void ShowBalloon(string title, string text, Action? onClick = null)
    {
        _balloonClick = onClick;
        var data = NewData(NIF_INFO);
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = NIIF_NONE | NIIF_RESPECT_QUIET_TIME;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = AppInfo.Name;
        if (!Shell_NotifyIconW(NIM_ADD, ref data))
            return; // no taskbar yet (explorer starting): TaskbarCreated will add it
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    private NOTIFYICONDATAW NewData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _window.Handle,
        uID = IconId,
        uFlags = flags,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            Add(); // explorer.exe restarted: the old icon is gone
            return IntPtr.Zero;
        }
        if (msg != CallbackMessage)
            return IntPtr.Zero;

        handled = true;
        // NOTIFYICON_VERSION_4: the event is in LOWORD(lParam), the anchor point in wParam.
        switch ((int)(lParam.ToInt64() & 0xFFFF))
        {
            case NIN_SELECT or NIN_KEYSELECT:
                _open();
                break;
            case WM_CONTEXTMENU:
                ShowMenu(unchecked((short)(wParam.ToInt64() & 0xFFFF)), unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF)));
                break;
            case NIN_BALLOONUSERCLICK:
                var click = _balloonClick;
                _balloonClick = null;
                click?.Invoke();
                break;
            case NIN_BALLOONTIMEOUT or NIN_BALLOONHIDE:
                _balloonClick = null;
                break;
        }
        return IntPtr.Zero;
    }

    private void ShowMenu(int x, int y)
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Text is { } text)
                    AppendMenuW(menu, MF_STRING, (nuint)(i + 1), text);
                else
                    AppendMenuW(menu, MF_SEPARATOR, 0, null);
            }
            SetMenuDefaultItem(menu, 1, 0);

            // Without this the menu stays open when the user clicks elsewhere (KB135788).
            SetForegroundWindow(_window.Handle);
            int chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, _window.Handle, IntPtr.Zero);
            PostMessageW(_window.Handle, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);

            if (chosen > 0 && chosen <= items.Count)
                items[chosen - 1].Click?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    /// <summary>The app's icon from the exe, at the small-icon size the taskbar uses.</summary>
    private static (IntPtr Icon, bool Shared) LoadAppIcon()
    {
        uint dpi = GetDpiForSystem();
        int cx = GetSystemMetricsForDpi(SM_CXSMICON, dpi), cy = GetSystemMetricsForDpi(SM_CYSMICON, dpi);
        // The SDK embeds <ApplicationIcon> in the exe as icon group 32512.
        var icon = LoadImageW(GetModuleHandleW(null), 32512, IMAGE_ICON, cx, cy, 0);
        if (icon == IntPtr.Zero && Environment.ProcessPath is { } exe)
            ExtractIconExW(exe, 0, IntPtr.Zero, out icon, 1);
        if (icon != IntPtr.Zero)
            return (icon, false);
        return (LoadImageW(IntPtr.Zero, 32512 /* IDI_APPLICATION */, IMAGE_ICON, cx, cy, LR_SHARED), true);
    }

    /// <summary>
    /// Popup menus follow the Windows light/dark setting, like the window does. These uxtheme
    /// exports have no names (only ordinals), so each one is looked up and skipped if missing.
    /// </summary>
    private static void EnableDarkMenus(IntPtr hwnd)
    {
        try
        {
            var uxtheme = LoadLibraryExW("uxtheme.dll", IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (uxtheme == IntPtr.Zero)
                return;
            unsafe
            {
                var setPreferredAppMode = (delegate* unmanaged<int, int>)GetProcAddress(uxtheme, 135);
                var allowDarkModeForWindow = (delegate* unmanaged<IntPtr, int, int>)GetProcAddress(uxtheme, 133);
                var flushMenuThemes = (delegate* unmanaged<void>)GetProcAddress(uxtheme, 136);
                if (setPreferredAppMode is null || flushMenuThemes is null)
                    return;
                setPreferredAppMode(1); // AllowDark: dark when Windows apps are set to dark
                if (allowDarkModeForWindow is not null)
                    allowDarkModeForWindow(hwnd, 1);
                flushMenuThemes();
            }
        }
        catch
        {
            // Cosmetic only.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var data = NewData(0);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _window.RemoveHook(WndProc);
        _window.Dispose();
        if (_icon != IntPtr.Zero && !_iconShared)
            DestroyIcon(_icon);
    }

    // ---- Win32 -------------------------------------------------------------------------------
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint NIIF_NONE = 0x00, NIIF_RESPECT_QUIET_TIME = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    private const int NIN_BALLOONHIDE = 0x403, NIN_BALLOONTIMEOUT = 0x404, NIN_BALLOONUSERCLICK = 0x405;
    private const int WM_CONTEXTMENU = 0x007B;
    private const uint MF_STRING = 0x0000, MF_SEPARATOR = 0x0800;
    private const uint TPM_RIGHTBUTTON = 0x0002, TPM_RETURNCMD = 0x0100;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50;
    private const uint IMAGE_ICON = 1, LR_SHARED = 0x8000;
    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion; // union with uTimeout
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string? text);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr instance, nint name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, uint count);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcAddress(IntPtr module, nint ordinal);
}
