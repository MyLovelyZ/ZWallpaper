using System.Collections.Concurrent;
using ZWallpaper.Core;
using ZWallpaper.Players;

namespace ZWallpaper.Tests;

public sealed class WallpaperEngineTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly VideoSettings Video = new(@"C:\Videos\sea.mp4");

    private readonly FakeHost _host = new();
    private readonly WallpaperEngine _engine;
    private readonly ConcurrentQueue<(string Id, WallpaperStatus Status, string? Detail)> _events = new();

    public WallpaperEngineTests()
    {
        _host.Monitors.Add(FakeHost.Monitor("A"));
        _host.Monitors.Add(FakeHost.Monitor("B", left: 1920));
        _engine = new WallpaperEngine(_host, watch: false) { RecoverRetryDelay = TimeSpan.FromMilliseconds(10) };
        _engine.StatusChanged += (id, status, detail) => _events.Enqueue((id, status, detail));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private FakeWallpaper Running(string id) => _host.Started.Last(w => w.MonitorId == id && !w.Disposed);

    private (WallpaperStatus Status, string? Detail) LastStatus(string id) =>
        _events.Where(e => e.Id == id).Select(e => (e.Status, e.Detail)).Last();

    // ---- Start / stop / reconcile ----------------------------------------------------------------

    [Fact]
    public async Task Set_starts_a_wallpaper_on_that_monitor_only()
    {
        await _engine.SetAsync("A", Video);

        var wp = Assert.Single(_host.Started);
        Assert.Equal("A", wp.MonitorId);
        Assert.True(_engine.IsActive("A"));
        Assert.False(_engine.IsActive("B"));
        Assert.Equal(WallpaperStatus.Starting, LastStatus("A").Status);
    }

    [Fact]
    public async Task Started_event_reports_playing_with_video_details()
    {
        await _engine.SetAsync("A", Video);
        Running("A").RaiseStarted();

        var (status, detail) = LastStatus("A");
        Assert.Equal(WallpaperStatus.Playing, status);
        Assert.Contains("1920×1080", detail);
    }

    [Fact]
    public async Task Failed_playback_is_reported_as_an_error()
    {
        await _engine.SetAsync("A", Video);
        Running("A").RaiseFailed("unrecognized file format");

        var (status, detail) = LastStatus("A");
        Assert.Equal(WallpaperStatus.Error, status);
        Assert.Contains("unrecognized file format", detail);
    }

    [Fact]
    public async Task Setting_null_stops_and_disposes_it()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");

        await _engine.SetAsync("A", null);

        Assert.True(wp.Disposed);
        Assert.False(_engine.IsActive("A"));
        Assert.Equal(WallpaperStatus.Stopped, LastStatus("A").Status);
        Assert.Equal(1, _host.StoppedNotifications);
    }

    [Fact]
    public async Task Stop_all_stops_every_monitor()
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetAsync("B", Video);

        await _engine.StopAllAsync();

        Assert.All(_host.Started, w => Assert.True(w.Disposed));
        Assert.False(_engine.IsActive("A"));
        Assert.False(_engine.IsActive("B"));
    }

    [Fact]
    public async Task New_settings_are_applied_in_place_without_a_restart()
    {
        await _engine.SetAsync("A", Video);
        var faster = Video with { Speed = 1.5 };

        await _engine.SetAsync("A", faster);

        var wp = Assert.Single(_host.Started);
        Assert.Equal(faster, Assert.Single(wp.Applied));
    }

    [Fact]
    public async Task Unplugged_monitor_stops_and_starts_again_when_plugged_back_in()
    {
        await _engine.SetAsync("B", Video);
        var first = Running("B");
        var monitorB = _host.Monitors[1];

        _host.Monitors.Remove(monitorB);
        await _engine.ReconcileAsync();
        Assert.True(first.Disposed);
        Assert.False(_engine.IsActive("B"));

        _host.Monitors.Add(monitorB);
        await _engine.ReconcileAsync();
        Assert.True(_engine.IsActive("B"));
        Assert.Equal(2, _host.Started.Count);
    }

    [Fact]
    public async Task Wanted_on_a_disconnected_monitor_waits_for_it()
    {
        await _engine.SetAsync("C", Video);
        Assert.Empty(_host.Started);

        _host.Monitors.Add(FakeHost.Monitor("C", left: 3840));
        await _engine.ReconcileAsync();
        Assert.Equal("C", Assert.Single(_host.Started).MonitorId);
    }

    [Fact]
    public async Task Resolution_change_moves_the_running_wallpaper()
    {
        await _engine.SetAsync("A", Video);
        _host.Monitors[0] = FakeHost.Monitor("A", width: 2560, height: 1440);

        await _engine.ReconcileAsync();

        var wp = Assert.Single(_host.Started);
        Assert.Equal(2560, wp.Bounds.Width);
    }

    [Fact]
    public async Task Start_failure_is_reported_and_nothing_is_active()
    {
        _host.StartError = new InvalidOperationException("GPU lost");

        await _engine.SetAsync("A", Video);

        Assert.False(_engine.IsActive("A"));
        Assert.Equal((WallpaperStatus.Error, "GPU lost"), LastStatus("A"));
    }

    [Fact]
    public async Task Missing_libmpv_gets_a_clear_message()
    {
        _host.StartError = new DllNotFoundException("libmpv-2.dll");

        await _engine.SetAsync("A", Video);

        Assert.Contains("libmpv-2.dll is missing", LastStatus("A").Detail);
    }

    [Fact]
    public async Task Explorer_restart_reattaches_on_a_new_window()
    {
        await _engine.SetAsync("A", Video);
        var lost = Running("A");

        lost.RaiseLost();
        await WaitUntil(() => _host.Started.Count == 2);

        Assert.True(lost.Disposed);
        Assert.Equal(1, _host.DesktopResets);
        Assert.True(_engine.IsActive("A"));
    }

    [Fact]
    public async Task Explorer_restart_waits_for_the_shell()
    {
        await _engine.SetAsync("A", Video);
        _host.ShellReady = false;

        Running("A").RaiseLost();
        await Task.Delay(50);
        Assert.Single(_host.Started); // not re-attached while the desktop is missing

        _host.ShellReady = true;
        await WaitUntil(() => _host.Started.Count == 2);
    }

    // ---- Pause rules -------------------------------------------------------------------------------

    [Fact]
    public async Task Pause_all_pauses_and_resume_all_resumes()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");

        _engine.SetPaused(true);
        Assert.True(wp.IsPaused);
        Assert.Equal(WallpaperStatus.Paused, LastStatus("A").Status);

        _engine.SetPaused(false);
        Assert.False(wp.IsPaused);
    }

    [Fact]
    public async Task Wallpapers_started_while_paused_start_paused()
    {
        _engine.SetPaused(true);
        await _engine.SetAsync("A", Video);

        Assert.True(Running("A").IsPaused);
    }

    [Fact]
    public async Task Fullscreen_app_pauses_only_the_monitor_it_covers()
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetAsync("B", Video);
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], name: "Game"));

        _engine.CheckNow(T0);

        Assert.True(Running("A").IsPaused);
        Assert.False(Running("B").IsPaused);
        Assert.Equal((WallpaperStatus.Paused, "Game is fullscreen on this display"), LastStatus("A"));

        _host.Covering.Clear();
        _engine.CheckNow(T0.AddSeconds(1));
        Assert.False(Running("A").IsPaused);
    }

    [Fact]
    public async Task Fullscreen_rule_can_be_switched_off()
    {
        await _engine.SetAsync("A", Video);
        _engine.PauseWhenFullscreen = false;
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0]));

        _engine.CheckNow(T0);

        Assert.False(Running("A").IsPaused);
    }

    [Fact]
    public async Task Maximized_window_pauses_unless_switched_off()
    {
        await _engine.SetAsync("A", Video);
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], maximized: true, name: "Editor"));

        _engine.CheckNow(T0);
        Assert.Equal((WallpaperStatus.Paused, "Editor is maximized on this display"), LastStatus("A"));

        _engine.PauseWhenMaximized = false;
        _engine.CheckNow(T0.AddSeconds(1));
        Assert.False(Running("A").IsPaused);
    }

    [Theory]
    [InlineData("locked", "Paused while the PC is locked")]
    [InlineData("screen off", "Paused while the screen is off")]
    [InlineData("battery", "Paused while on battery")]
    [InlineData("energy saver", "Paused while Energy Saver is on")]
    public async Task System_states_pause_every_monitor(string state, string reason)
    {
        await _engine.SetAsync("A", Video);
        await _engine.SetAsync("B", Video);

        SetState(state, true);
        _engine.CheckNow(T0);
        Assert.All(_host.Started, w => Assert.True(w.IsPaused));
        Assert.Equal((WallpaperStatus.Paused, reason), LastStatus("A"));

        SetState(state, false);
        _engine.CheckNow(T0.AddSeconds(1));
        Assert.All(_host.Started, w => Assert.False(w.IsPaused));
    }

    [Theory]
    [InlineData("battery")]
    [InlineData("energy saver")]
    public async Task Power_rules_can_be_switched_off(string state)
    {
        await _engine.SetAsync("A", Video);
        _engine.PauseOnBattery = false;
        _engine.PauseInEnergySaver = false;

        SetState(state, true);
        _engine.CheckNow(T0);

        Assert.False(Running("A").IsPaused);
    }

    [Fact]
    public async Task User_pause_stays_when_an_automatic_pause_ends()
    {
        await _engine.SetAsync("A", Video);
        _engine.SetPaused(true);
        _engine.OnBattery = true;
        _engine.CheckNow(T0);

        _engine.OnBattery = false;
        _engine.CheckNow(T0.AddSeconds(1));

        Assert.True(Running("A").IsPaused);
    }

    [Fact]
    public async Task Fullscreen_reason_wins_over_battery()
    {
        await _engine.SetAsync("A", Video);
        _engine.OnBattery = true;
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], name: "Game"));

        _engine.CheckNow(T0);

        Assert.Equal((WallpaperStatus.Paused, "Game is fullscreen on this display"), LastStatus("A"));
    }

    // ---- Unloading hidden wallpapers ----------------------------------------------------------------

    [Theory]
    [InlineData("locked")]
    [InlineData("screen off")]
    [InlineData("fullscreen")]
    public async Task Hidden_for_a_minute_unloads_the_player(string state)
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        SetState(state, true);

        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddSeconds(59));
        Assert.Equal(0, wp.Suspends);

        _engine.CheckNow(T0.AddSeconds(60));
        Assert.True(wp.IsSuspended);
        Assert.Equal(WallpaperStatus.Paused, LastStatus("A").Status);
    }

    [Theory]
    [InlineData("maximized")]
    [InlineData("battery")]
    [InlineData("energy saver")]
    public async Task Paused_but_visible_or_often_toggled_is_never_unloaded(string state)
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        SetState(state, true);

        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddHours(1));

        Assert.True(wp.IsPaused);
        Assert.Equal(0, wp.Suspends);
    }

    [Fact]
    public async Task Briefly_hidden_resets_the_unload_timer()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");

        _engine.SessionLocked = true;
        _engine.CheckNow(T0);
        _engine.SessionLocked = false;
        _engine.CheckNow(T0.AddSeconds(30));
        _engine.SessionLocked = true;
        _engine.CheckNow(T0.AddSeconds(31));
        _engine.CheckNow(T0.AddSeconds(80));

        Assert.Equal(0, wp.Suspends);
        _engine.CheckNow(T0.AddSeconds(91));
        Assert.Equal(1, wp.Suspends);
    }

    [Fact]
    public async Task Unloaded_wallpaper_reloads_playing_once_visible()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.DisplayOff = true;
        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(2));
        Assert.True(wp.IsSuspended);

        _engine.DisplayOff = false;
        _engine.CheckNow(T0.AddMinutes(3));

        Assert.False(wp.IsSuspended);
        Assert.False(wp.ResumedPaused);
        Assert.False(wp.IsPaused);
    }

    [Fact]
    public async Task Unloaded_wallpaper_stays_unloaded_while_a_maximized_window_still_hides_it()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        var monitor = _host.Monitors[0];
        _host.Covering.Add(FakeHost.WindowOn(monitor, name: "Game"));
        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(2));
        Assert.True(wp.IsSuspended);

        _host.Covering[0] = FakeHost.WindowOn(monitor, maximized: true, name: "Editor");
        _engine.CheckNow(T0.AddMinutes(3));
        Assert.True(wp.IsSuspended);

        _host.Covering.Clear();
        _engine.CheckNow(T0.AddMinutes(4));
        Assert.False(wp.IsSuspended);
    }

    [Fact]
    public async Task Reload_on_battery_shows_a_still_frame()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.SessionLocked = true;
        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(2));

        _engine.OnBattery = true;
        _engine.SessionLocked = false;
        _engine.CheckNow(T0.AddMinutes(3));

        Assert.False(wp.IsSuspended);
        Assert.True(wp.ResumedPaused);
        Assert.Equal((WallpaperStatus.Paused, "Paused while on battery"), LastStatus("A"));
    }

    [Fact]
    public async Task Reload_while_user_paused_reloads_paused()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.SetPaused(true);
        _engine.SessionLocked = true;
        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(2));

        _engine.SessionLocked = false;
        _engine.CheckNow(T0.AddMinutes(3));

        Assert.True(wp.ResumedPaused);
    }

    [Fact]
    public async Task Failed_reload_is_reported_once_and_retried_slowly()
    {
        await _engine.SetAsync("A", Video);
        var wp = Running("A");
        _engine.SessionLocked = true;
        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddMinutes(2));
        wp.FailResume = true;

        _engine.SessionLocked = false;
        var t = T0.AddMinutes(3);
        _engine.CheckNow(t);
        Assert.Equal(WallpaperStatus.Error, LastStatus("A").Status);
        int errors = _events.Count(e => e.Status == WallpaperStatus.Error);

        _engine.CheckNow(t.AddSeconds(10)); // too soon: no retry, the error stays
        Assert.Equal(errors, _events.Count(e => e.Status == WallpaperStatus.Error));
        Assert.Equal(WallpaperStatus.Error, LastStatus("A").Status);

        wp.FailResume = false;
        _engine.CheckNow(t.AddSeconds(31));
        Assert.False(wp.IsSuspended);
    }

    [Fact]
    public async Task Unload_delay_is_configurable()
    {
        _engine.UnloadWhenHiddenAfter = TimeSpan.FromSeconds(5);
        await _engine.SetAsync("A", Video);
        _engine.DisplayOff = true;

        _engine.CheckNow(T0);
        _engine.CheckNow(T0.AddSeconds(5));

        Assert.True(Running("A").IsSuspended);
    }

    // ---- Helpers ------------------------------------------------------------------------------------

    private void SetState(string state, bool on)
    {
        switch (state)
        {
            case "locked": _engine.SessionLocked = on; break;
            case "screen off": _engine.DisplayOff = on; break;
            case "battery": _engine.OnBattery = on; break;
            case "energy saver": _engine.EnergySaver = on; break;
            case "fullscreen" or "maximized":
                _host.Covering.Clear();
                if (on)
                    _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], maximized: state == "maximized"));
                break;
            default: throw new ArgumentException(state);
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "timed out waiting");
    }
}
