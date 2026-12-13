using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using static ZWallpaper.Desktop.Native.NativeMethods;

namespace ZWallpaper.Desktop;

/// <summary>
/// A dedicated thread with a Win32 message loop that owns all wallpaper windows.
/// <para>
/// Wallpaper windows are children of explorer's Progman, and Windows links the input queues of
/// cross-process parent/child threads. Keeping them off the UI thread means a busy UI can't stall
/// the desktop, and the desktop can't stall the UI.
/// </para>
/// </summary>
public sealed class DesktopThread : IDisposable
{
    private const uint WM_INVOKE = WM_APP + 0x100;

    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Thread _thread;
    private uint _threadId;
    private volatile bool _stopped;

    public DesktopThread(string name = "ZWallpaper.Desktop")
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public Task InvokeAsync(Action action) => InvokeAsync(() => { action(); return true; });

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (IsCurrentThread)
        {
            try { return Task.FromResult(func()); }
            catch (Exception ex) { return Task.FromException<T>(ex); }
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Checking _stopped and enqueueing under one lock means an item is either drained by the
        // thread or rejected here: it can never be left in the queue with nobody to run it.
        lock (_queue)
        {
            ObjectDisposedException.ThrowIf(_stopped, this);
            _queue.Enqueue(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            if (!PostThreadMessageW(_threadId, WM_INVOKE, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "PostThreadMessage failed");
        }
        return tcs.Task;
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        // Make sure the thread has a message queue before anyone posts to it.
        PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        _ready.Set();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.hwnd == IntPtr.Zero && msg.message == WM_INVOKE)
            {
                Drain();
                continue;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        lock (_queue)
            _stopped = true;
        Drain(); // run anything queued during shutdown so callers don't hang
    }

    private void Drain()
    {
        while (_queue.TryDequeue(out var action))
            action();
    }

    public void Dispose()
    {
        if (_stopped)
            return;
        PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}
