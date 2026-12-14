using System.Globalization;
using System.Runtime.InteropServices;

namespace ZWallpaper.Mpv;

/// <summary>
/// One libmpv instance rendering into a host window (mpv's <c>--wid</c> embedding).
/// libmpv is thread-safe, so the methods here can be called from any thread.
/// <para>
/// Dispose it while the host window's thread is still pumping messages: mpv's own video
/// window is a child of the host, and tearing it down sends messages to the host's thread.
/// </para>
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    /// <summary>Defaults suited to a desktop wallpaper. Callers can override any of them.</summary>
    public static readonly IReadOnlyDictionary<string, string> WallpaperDefaults = new Dictionary<string, string>
    {
        // First, so nothing below is overridden by it. Cheap scaling instead of mpv's movie-grade
        // filters: hard to tell apart on a moving background, and about half the GPU work. Measured
        // on Intel UHD with a 4K60 video on a 2560x1600 screen: 84% GPU + 8 dropped frames/s by
        // default, 43% GPU and no drops with this profile.
        ["profile"] = "fast",
        ["vo"] = "gpu-next,gpu",          // modern renderer, fall back to the classic one
        ["gpu-api"] = "d3d11",
        ["hwdec"] = "auto-safe",          // DXVA2/D3D11VA hardware decoding when available
        ["loop-file"] = "inf",            // seamless loop
        // When not looping (a playlist moving on as each video ends): hold the last frame at the end
        // instead of closing the file, so there's no black frame before the next one. Without pausing,
        // so the next file plays straight away.
        ["keep-open"] = "yes",
        ["keep-open-pause"] = "no",
        ["idle"] = "yes",                 // keep the instance alive if a file fails to load
        ["stop-screensaver"] = "no",      // a wallpaper must not keep the PC awake
        ["osc"] = "no",
        ["osd-level"] = "0",
        ["input-default-bindings"] = "no",
        ["input-vo-keyboard"] = "no",
        ["input-cursor"] = "no",
        ["cursor-autohide"] = "no",
        ["ytdl"] = "no",
        // Nothing from outside the app: no mpv.conf, no user scripts, none of the built-in Lua
        // scripts (each is a thread + Lua VM per wallpaper), and no scanning of the video's folder
        // for subtitle/audio/cover files.
        ["config"] = "no",
        ["load-scripts"] = "no",
        ["load-stats-overlay"] = "no",
        ["load-console"] = "no",
        ["load-auto-profiles"] = "no",
        ["load-select"] = "no",
        ["load-positioning"] = "no",
        ["load-commands"] = "no",
        ["sub-auto"] = "no",
        ["audio-file-auto"] = "no",
        ["cover-art-auto"] = "no",
        ["load-unsafe-playlists"] = "no",
        ["resume-playback"] = "no",       // ignore "watch later" files from the user's own mpv
    };

    private readonly object _gate = new();
    private readonly Action<string>? _log;
    private readonly Thread _eventThread;
    private IntPtr _ctx;
    private volatile bool _disposing;
    private bool _reportedVideoInfo;

    /// <summary>First frame of a file is on screen. Raised on mpv's event thread.</summary>
    public event Action<MpvVideoInfo>? PlaybackStarted;

    /// <summary>A file could not be played. Raised on mpv's event thread.</summary>
    public event Action<string>? PlaybackFailed;

    /// <summary>A file was opened: its path (as given to <see cref="Load"/>) and its 0-based place in mpv's
    /// playlist. Raised on mpv's event thread.</summary>
    public event Action<MpvFileStarted>? FileStarted;

    /// <summary>
    /// Playback reached the end of a file that doesn't loop, and holds its last frame (keep-open).
    /// Raised on mpv's event thread.
    /// </summary>
    public event Action? EndReached;

    /// <summary>A file was closed, for whatever reason (finished, stopped, replaced or failed). Raised on mpv's event thread.</summary>
    public event Action? FileEnded;

    /// <summary>libmpv client API version as "major.minor".</summary>
    public static string ClientApiVersion
    {
        get
        {
            uint v = LibMpv.mpv_client_api_version();
            return $"{v >> 16}.{v & 0xFFFF}";
        }
    }

    /// <param name="hostWindow">Window mpv draws into, or <see cref="IntPtr.Zero"/> for sound only (then pass
    /// <c>vid=no</c>). A window must exist for the player's whole lifetime.</param>
    /// <param name="options">Options applied on top of <see cref="WallpaperDefaults"/>.</param>
    /// <param name="log">Receives mpv log lines and playback events (called on a background thread).</param>
    /// <param name="logLevel">mpv log level: fatal, error, warn, info, v, debug.</param>
    public MpvPlayer(IntPtr hostWindow, IReadOnlyDictionary<string, string>? options = null,
        Action<string>? log = null, string logLevel = "warn")
    {
        _log = log;
        _ctx = LibMpv.mpv_create();
        if (_ctx == IntPtr.Zero)
            throw new InvalidOperationException("mpv_create failed.");

        try
        {
            if (hostWindow != IntPtr.Zero)
                Check(LibMpv.mpv_set_option_string(_ctx, "wid", hostWindow.ToInt64().ToString(CultureInfo.InvariantCulture)), "set wid");

            var merged = new Dictionary<string, string>(WallpaperDefaults, StringComparer.OrdinalIgnoreCase);
            if (options is not null)
                foreach (var (k, v) in options)
                    merged[k] = v;

            foreach (var (name, value) in merged)
            {
                int rc = LibMpv.mpv_set_option_string(_ctx, name, value);
                if (rc < 0)
                    Report($"[mpv] option {name}={value} rejected: {LibMpv.ErrorString(rc)}");
            }

            // Before initialize, so problems during startup (GPU, decoder setup) are logged too.
            LibMpv.mpv_request_log_messages(_ctx, logLevel);
            Check(LibMpv.mpv_initialize(_ctx), "mpv_initialize");
            Check(LibMpv.mpv_observe_property(_ctx, 0, "eof-reached", MpvFormat.Flag), "observe eof-reached");
        }
        catch
        {
            LibMpv.mpv_terminate_destroy(_ctx);
            _ctx = IntPtr.Zero;
            throw;
        }

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    /// <param name="start">Start this many seconds into the file (e.g. to continue where an earlier player left off).</param>
    public void Load(string path, double? start = null)
    {
        if (start is > 0)
            // hr-seek=no: start at the nearest keyframe instead of decoding up to the exact spot,
            // which on a 4K video takes a couple of seconds of black screen.
            Command("loadfile", path, "replace", "-1",
                "start=" + start.Value.ToString("0.###", CultureInfo.InvariantCulture) + ",hr-seek=no");
        else
            Command("loadfile", path);
    }

    public void Command(params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1]; // last entry stays NULL
        try
        {
            for (int i = 0; i < args.Length; i++)
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);

            lock (_gate)
                Check(LibMpv.mpv_command(Ctx, ptrs), args.Length > 0 ? args[0] : "command");
        }
        finally
        {
            foreach (var p in ptrs)
                if (p != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(p);
        }
    }

    public void SetProperty(string name, string value)
    {
        lock (_gate)
            Check(LibMpv.mpv_set_property_string(Ctx, name, value), $"set {name}");
    }

    /// <summary>Returns the property as a string, or null if it is unavailable right now.</summary>
    public string? GetProperty(string name)
    {
        lock (_gate)
            return GetPropertyUnlocked(name);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_ctx == IntPtr.Zero)
                return;

            // Stop the event thread first: no other thread may touch the handle during destroy.
            _disposing = true;
            LibMpv.mpv_wakeup(_ctx);
            _eventThread.Join();

            LibMpv.mpv_terminate_destroy(_ctx);
            _ctx = IntPtr.Zero;
        }
    }

    private IntPtr Ctx => _ctx != IntPtr.Zero ? _ctx : throw new ObjectDisposedException(nameof(MpvPlayer));

    private string? GetPropertyUnlocked(string name)
    {
        var p = LibMpv.mpv_get_property_string(Ctx, name);
        if (p == IntPtr.Zero)
            return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { LibMpv.mpv_free(p); }
    }

    private void EventLoop()
    {
        while (!_disposing)
        {
            var ev = LibMpv.mpv_wait_event(_ctx, -1);
            if (ev == IntPtr.Zero)
                continue;

            var id = (MpvEventId)Marshal.ReadInt32(ev);
            var data = Marshal.ReadIntPtr(ev, MpvEventLayout.Data);

            switch (id)
            {
                case MpvEventId.Shutdown:
                    return;

                case MpvEventId.LogMessage:
                {
                    // struct mpv_event_log_message { const char* prefix; const char* level; const char* text; int log_level; }
                    var prefix = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data, 0));
                    var level = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data, IntPtr.Size));
                    var text = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data, 2 * IntPtr.Size));
                    Report($"[mpv/{prefix}] {level}: {text?.TrimEnd()}");
                    break;
                }

                case MpvEventId.FileLoaded:
                {
                    _reportedVideoInfo = false;
                    var path = GetPropertyUnlocked("path");
                    int index = int.TryParse(GetPropertyUnlocked("playlist-pos"), CultureInfo.InvariantCulture, out var i) ? i : -1;
                    Report($"[mpv] file loaded: {path}");
                    Raise(FileStarted, new MpvFileStarted(path, index));
                    break;
                }

                case MpvEventId.PropertyChange:
                {
                    var name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data, MpvEventLayout.PropertyName));
                    var format = (MpvFormat)Marshal.ReadInt32(data, MpvEventLayout.PropertyFormat);
                    var value = Marshal.ReadIntPtr(data, MpvEventLayout.PropertyData);
                    if (name == "eof-reached" && format == MpvFormat.Flag && value != IntPtr.Zero && Marshal.ReadInt32(value) != 0)
                    {
                        Report("[mpv] reached the end");
                        Raise(EndReached);
                    }
                    break;
                }

                case MpvEventId.PlaybackRestart:
                    // Fires on every loop iteration too, so only report once per file.
                    if (!_reportedVideoInfo)
                    {
                        _reportedVideoInfo = true;
                        // Unlocked on purpose: Dispose() holds the lock while joining this thread.
                        var info = ReadVideoInfoUnlocked();
                        Report($"[mpv] playing {info}");
                        Raise(PlaybackStarted, info);
                    }
                    break;

                case MpvEventId.EndFile:
                {
                    int reason = Marshal.ReadInt32(data, 0);
                    int error = Marshal.ReadInt32(data, 4);
                    if (reason == MpvEventLayout.EndFileReasonError)
                    {
                        var message = LibMpv.ErrorString(error);
                        Report($"[mpv] playback failed: {message}");
                        Raise(PlaybackFailed, message);
                    }
                    Raise(FileEnded);
                    break;
                }
            }
        }
    }

    // This runs on a raw thread: an exception escaping a handler would end the whole process.
    private void Raise<T>(Action<T>? handler, T arg)
    {
        try { handler?.Invoke(arg); }
        catch (Exception ex) { Report($"[mpv] event handler failed: {ex}"); }
    }

    private void Raise(Action? handler)
    {
        try { handler?.Invoke(); }
        catch (Exception ex) { Report($"[mpv] event handler failed: {ex}"); }
    }

    private void Report(string line)
    {
        try { _log?.Invoke(line); }
        catch { /* logging must never kill the event thread */ }
    }

    /// <summary>One-line summary: resolution, codec, decoder and renderer in use.</summary>
    public string Describe() => ReadVideoInfo().ToString();

    public MpvVideoInfo ReadVideoInfo()
    {
        lock (_gate)
            return ReadVideoInfoUnlocked();
    }

    private MpvVideoInfo ReadVideoInfoUnlocked()
    {
        int.TryParse(GetPropertyUnlocked("video-params/w"), CultureInfo.InvariantCulture, out var w);
        int.TryParse(GetPropertyUnlocked("video-params/h"), CultureInfo.InvariantCulture, out var h);
        double.TryParse(GetPropertyUnlocked("container-fps"), CultureInfo.InvariantCulture, out var fps);
        return new MpvVideoInfo(w, h, GetPropertyUnlocked("current-tracks/video/codec"), fps,
            GetPropertyUnlocked("hwdec-current"), GetPropertyUnlocked("current-vo"));
    }

    private static void Check(int rc, string what)
    {
        if (rc < 0)
            throw new MpvException(rc, $"{what} failed: {LibMpv.ErrorString(rc)}");
    }
}

/// <summary>A file was opened: its path and its 0-based place in mpv's playlist (-1 if unknown).</summary>
public readonly record struct MpvFileStarted(string? Path, int PlaylistIndex);

/// <summary>What mpv is actually doing with the current file.</summary>
public sealed record MpvVideoInfo(int Width, int Height, string? Codec, double Fps, string? HwDec, string? VideoOutput)
{
    /// <summary>True when a hardware decoder (d3d11va, dxva2, nvdec…) is in use.</summary>
    public bool IsHardwareDecoded => !string.IsNullOrEmpty(HwDec) && HwDec != "no";

    /// <summary>Human-friendly, e.g. "2560×1440 · H264 · 30 fps · GPU decoding (d3d11va)".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Width > 0 && Height > 0)
                parts.Add($"{Width}×{Height}");
            if (!string.IsNullOrEmpty(Codec))
                parts.Add(Codec.ToUpperInvariant());
            if (Fps > 0)
                parts.Add($"{Fps:0.##} fps");
            parts.Add(IsHardwareDecoded ? $"GPU decoding ({HwDec})" : "CPU decoding");
            return string.Join(" · ", parts);
        }
    }

    public override string ToString() =>
        $"{Width}x{Height} {Codec} @ {Fps:0.##} fps, hwdec={HwDec ?? "?"}, vo={VideoOutput ?? "?"}";
}
