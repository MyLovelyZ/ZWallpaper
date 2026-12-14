using System.Collections.Concurrent;
using System.Diagnostics;
using ZWallpaper.Core;
using ZWallpaper.Desktop;
using ZWallpaper.Players;

namespace ZWallpaper.Tests;

/// <summary>Sleeping while a heavy app is open (<see cref="WallpaperEngine.SleepingFor"/>), against the fake desktop.</summary>
public sealed class SleepTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly WallpaperSettings Video = new(@"C:\Videos\sea.mp4");
    private static readonly WallpaperSettings Picture = new(@"C:\Pictures\beach.jpg");
    private const string V1 = @"C:\Videos\one.mp4", V2 = @"C:\Videos\two.mp4";
    private const string Song = @"C:\Music\one.mp3";
    private const string Sleeping = "Sleeping while Blender is open";

    private readonly FakeHost _host = new();
    private readonly WallpaperEngine _engine;
    private readonly ConcurrentQueue<(string Id, WallpaperStatus Status, string? Detail)> _events = new();
    private readonly ConcurrentQueue<MusicState> _music = new();
    private DateTime _now = T0;

    public SleepTests()
    {
        _host.Monitors.Add(FakeHost.Monitor("A"));
        _host.Monitors.Add(FakeHost.Monitor("B", left: 1920));
        _engine = new WallpaperEngine(_host, watch: false) { Clock = () => _now };
        _engine.StatusChanged += (id, status, detail) => _events.Enqueue((id, status, detail));
        _engine.MusicChanged += state => _music.Enqueue(state);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private FakeWallpaper Running(string id) => _host.Started.Last(w => w.MonitorId == id && !w.Disposed);

    private (WallpaperStatus Status, string? Detail) LastStatus(string id) =>
        _events.Where(e => e.Id == id).Select(e => (e.Status, e.Detail)).Last();

    private async Task TickAsync(DateTime at)
    {
        _now = at;
        _engine.CheckNow(at);
        await _engine.ReconcileAsync();
    }

    [Fact]
    public async Task Sleeping_unloads_every_video_at_once_and_pauses_the_music()
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetAsync("B", Video);
        await _engine.SetMusicAsync(new MusicSettings([Song]));

        _engine.SleepingFor = "Blender";
        _engine.CheckNow(T0);

        foreach (var id in new[] { "A", "B" })
        {
            var wp = Running(id);
            Assert.True(wp.IsPaused);
            Assert.True(wp.IsSuspended);
            Assert.Equal(1, wp.Suspends);
            Assert.Equal((WallpaperStatus.Paused, Sleeping), LastStatus(id));
        }
        Assert.True(_host.Music[0].IsPaused);
        Assert.Equal((WallpaperStatus.Paused, Sleeping), (_music.Last().Status, _music.Last().Detail));
    }

    [Fact]
    public async Task Sleeping_looks_at_no_windows_and_leaves_pictures_alone()
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetAsync("B", Picture);
        _engine.SleepingFor = "Blender";

        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(5));

        Assert.Equal(0, _host.CoveringQueries);
        Assert.Equal(1, Running("A").Suspends);
        var picture = Running("B");
        Assert.Equal(0, picture.Suspends);
        Assert.False(picture.Disposed);
    }

    [Fact]
    public async Task Waking_up_loads_the_videos_again_and_plays_the_music()
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetMusicAsync(new MusicSettings([Song]));
        var wp = Running("A");
        _engine.SleepingFor = "Blender";
        _engine.CheckNow(T0);

        _engine.SleepingFor = null;
        _engine.CheckNow(T0.AddMinutes(10));

        Assert.False(wp.IsSuspended);
        Assert.Equal(1, wp.Resumes);
        Assert.False(wp.ResumedPaused);
        Assert.False(wp.IsPaused);
        Assert.False(_host.Music[0].IsPaused);
    }

    [Fact]
    public async Task Waking_up_under_a_fullscreen_app_waits_until_the_video_can_be_seen()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.SleepingFor = "Blender";
        _engine.CheckNow(T0);

        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], name: "Game"));
        _engine.SleepingFor = null;
        _engine.CheckNow(T0.AddSeconds(1));
        Assert.True(wp.IsSuspended);
        Assert.Equal((WallpaperStatus.Paused, "Game is fullscreen on this display"), LastStatus("A"));

        _host.Covering.Clear();
        _engine.CheckNow(T0.AddSeconds(2));
        Assert.False(wp.IsSuspended);
        Assert.False(wp.IsPaused);
    }

    [Fact]
    public async Task Waking_up_while_paused_by_the_user_stays_paused()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.SetPaused(true);
        _engine.SleepingFor = "Blender";
        _engine.CheckNow(T0);

        _engine.SleepingFor = null;
        _engine.CheckNow(T0.AddSeconds(1));

        Assert.False(wp.IsSuspended);
        Assert.True(wp.ResumedPaused);
        Assert.True(wp.IsPaused);
    }

    [Fact]
    public async Task Another_app_takes_over_the_reason()
    {
        await _engine.SetAsync("A", Video);
        _engine.SleepingFor = "Blender";
        _engine.CheckNow(T0);

        _engine.SleepingFor = "DaVinci Resolve";
        _engine.CheckNow(T0.AddSeconds(1));

        Assert.Equal((WallpaperStatus.Paused, "Sleeping while DaVinci Resolve is open"), LastStatus("A"));
        Assert.Equal(1, Running("A").Suspends);
    }

    [Fact]
    public async Task Playlists_wait_while_sleeping_and_move_on_after()
    {
        await _engine.SetAsync("A", new WallpaperSettings(V1) { Playlist = new Playlist([V1, V2], ChangeSeconds: 10) });
        _engine.SleepingFor = "Blender";

        await TickAsync(T0.AddMinutes(1));
        await TickAsync(T0.AddHours(1));
        Assert.Equal(V1, Running("A").Settings.Path);

        _engine.SleepingFor = null;
        await TickAsync(T0.AddHours(1).AddSeconds(1));
        Assert.Equal(V2, Running("A").Settings.Path);
    }

    [Fact]
    public async Task A_video_started_while_sleeping_opens_paused_and_is_unloaded_at_the_next_check()
    {
        _engine.SleepingFor = "Blender";

        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        Assert.True(wp.IsPaused);
        Assert.Equal((WallpaperStatus.Paused, Sleeping), LastStatus("A"));

        _engine.CheckNow(T0);
        Assert.True(wp.IsSuspended);
    }

    [Fact]
    public async Task Music_started_while_sleeping_starts_paused()
    {
        _engine.SleepingFor = "Blender";

        await _engine.SetMusicAsync(new MusicSettings([Song]));

        Assert.True(_host.Music[0].IsPaused);
        Assert.Equal(Sleeping, _host.Music[0].AutoPauseReason);
    }
}

/// <summary>The app watcher, with real processes.</summary>
public sealed class AppWatcherTests
{
    [Fact]
    public void Finds_running_processes_by_program_file_name()
    {
        var self = Path.GetFileName(Environment.ProcessPath)!;

        var found = RunningProcesses.Find(new HashSet<string>([self.ToUpperInvariant()], StringComparer.OrdinalIgnoreCase));

        Assert.Contains(found, p => p.Id == (uint)Environment.ProcessId);
    }

    [Fact]
    public async Task Sees_an_app_open_and_close()
    {
        using var watcher = new AppWatcher { PollInterval = TimeSpan.FromMilliseconds(100) };
        var changes = new ConcurrentQueue<string?>();
        watcher.Changed += changes.Enqueue;
        watcher.Watch(["ping.exe"]);
        await Task.Delay(300);
        Assert.Null(watcher.Running);

        using var ping = StartPing();
        try
        {
            await WaitUntil(() => watcher.Running == "ping.exe");
        }
        finally
        {
            ping.Kill();
        }
        await WaitUntil(() => watcher.Running is null);
        Assert.Equal(new string?[] { "ping.exe", null }, changes.ToArray());
    }

    [Fact]
    public async Task Taking_a_running_app_off_the_list_wakes_up()
    {
        using var watcher = new AppWatcher { PollInterval = TimeSpan.FromMilliseconds(100) };
        using var ping = StartPing();
        try
        {
            watcher.Watch(["PING.EXE"]);
            await WaitUntil(() => watcher.Running == "PING.EXE");

            watcher.Watch([]);
            await WaitUntil(() => watcher.Running is null);
        }
        finally
        {
            ping.Kill();
        }
    }

    /// <summary>A harmless program that runs for a minute unless stopped.</summary>
    private static Process StartPing() =>
        Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true, // not into the test output
        })!;

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "timed out waiting");
    }
}
