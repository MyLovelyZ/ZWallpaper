using System.Runtime.InteropServices;

namespace ZWallpaper.Mpv;

/// <summary>Raw libmpv client API (mpv/client.h). All strings are UTF-8.</summary>
internal static class LibMpv
{
    private const string Dll = "libmpv-2.dll";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint mpv_client_api_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr ctx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    /// <summary>Returns a string that must be released with <see cref="mpv_free"/>, or NULL.</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(IntPtr data);

    /// <summary><paramref name="args"/> is a NULL-terminated array of UTF-8 strings.</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    /// <summary>Asks for an <see cref="MpvEventId.PropertyChange"/> event whenever the property changes.</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(IntPtr ctx, ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, MpvFormat format);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_request_log_messages(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

    /// <summary>Returns a pointer to an mpv_event owned by mpv, valid until the next call.</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_wakeup(IntPtr ctx);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_error_string(int error);

    public static string ErrorString(int error) =>
        Marshal.PtrToStringUTF8(mpv_error_string(error)) ?? $"error {error}";
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    VideoReconfig = 17,
    PlaybackRestart = 21,
    PropertyChange = 22,
}

internal enum MpvFormat
{
    None = 0,
    Flag = 3, // int: 0 or 1
}

internal static class MpvEventLayout
{
    // struct mpv_event { int event_id; int error; uint64_t reply_userdata; void* data; }
    public const int Data = 16;

    // struct mpv_event_end_file { int reason; int error; ... }
    public const int EndFileReasonError = 4;

    // struct mpv_event_property { const char* name; mpv_format format; void* data; } (64-bit layout)
    public const int PropertyName = 0;
    public const int PropertyFormat = 8;
    public const int PropertyData = 16;
}

public sealed class MpvException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
