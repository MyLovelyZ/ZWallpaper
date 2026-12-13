namespace ZWallpaper.App.Services;

/// <summary>
/// Only one ZWallpaper may run (two would fight over the desktop). Starting it again just
/// brings the existing window to the front.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _wait;

    /// <summary>Another launch asked us to show the window. Raised on a thread-pool thread.</summary>
    public event Action? ShowRequested;

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
        _wait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => ShowRequested?.Invoke(),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Returns null if another instance is already running.</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        var mutex = new Mutex(initiallyOwned: false, $@"Local\{name}.Instance", out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return null;
        }
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
        return new SingleInstance(mutex, showEvent);
    }

    /// <summary>Another instance holds the lock right now.</summary>
    public static bool IsRunning(string name)
    {
        if (!Mutex.TryOpenExisting($@"Local\{name}.Instance", out var mutex))
            return false;
        mutex.Dispose();
        return true;
    }

    public static void SignalExisting(string name)
    {
        if (EventWaitHandle.TryOpenExisting($@"Local\{name}.Show", out var ev))
        {
            using (ev)
                ev.Set();
        }
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _showEvent.Dispose();
        _mutex.Dispose();
    }
}
