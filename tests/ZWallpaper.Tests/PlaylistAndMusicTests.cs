using System.Collections.Concurrent;
using ZWallpaper.Core;
using ZWallpaper.Players;

namespace ZWallpaper.Tests;

/// <summary>Playlists (wallpapers that change) and background music, against the fake desktop.</summary>
public sealed class PlaylistAndMusicTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private const string A = @"C:\Pics\a.jpg", B = @"C:\Videos\b.mp4", C = @"C:\Pics\c.jpg";
    private const string V1 = @"C:\Videos\one.mp4", V2 = @"C:\Videos\two.mp4", V3 = @"C:\Videos\three.mp4";
    private const string Song1 = @"C:\Music\one.mp3", Song2 = @"C:\Music\two.mp3", Song3 = @"C:\Music\three.mp3";

    private readonly FakeHost _host = new();
    private readonly WallpaperEngine _engine;
    private readonly ConcurrentQueue<(string Id, WallpaperStatus Status, string? Detail)> _events = new();
    private readonly ConcurrentQueue<(string Id, PlaylistPosition Position)> _moves = new();
    private readonly ConcurrentQueue<MusicState> _music = new();
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "zwallpaper-tests-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = T0;

    public PlaylistAndMusicTests()
    {
        _host.Monitors.Add(FakeHost.Monitor("A"));
        _host.Monitors.Add(FakeHost.Monitor("B", left: 1920));
        _engine = new WallpaperEngine(_host, watch: false) { Clock = () => _now };
        _engine.StatusChanged += (id, status, detail) => _events.Enqueue((id, status, detail));
        _engine.PlaylistMoved += (id, position) => _moves.Enqueue((id, position));
        _engine.MusicChanged += state => _music.Enqueue(state);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    private static WallpaperSettings PlaylistOf(int changeSeconds, bool shuffle = false, params string[] items) =>
        new(items[0]) { Playlist = new Playlist(items, changeSeconds, shuffle) };

    private FakeWallpaper Running(string id) => _host.Started.Last(w => w.MonitorId == id && !w.Disposed);

    private (WallpaperStatus Status, string? Detail) LastStatus(string id) =>
        _events.Where(e => e.Id == id).Select(e => (e.Status, e.Detail)).Last();

    /// <summary>One check at <paramref name="at"/>, and whatever it set off.</summary>
    private async Task TickAsync(DateTime at)
    {
        _now = at;
        _engine.CheckNow(at);
        await _engine.ReconcileAsync();
    }

    private string Folder(params string[] files)
    {
        var dir = Path.Combine(_temp, Guid.NewGuid().ToString("N"));
        foreach (var file in files)
        {
            var path = Path.Combine(dir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ---- Playlists ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_playlist_starts_with_its_first_file_and_changes_when_the_time_is_up()
    {
        await _engine.SetAsync("A", PlaylistOf(600, false, A, B, C));
        var first = Running("A");
        Assert.Equal(A, first.Settings.Path);
        Assert.Null(first.Settings.Playlist); // the player only sees its file

        await TickAsync(T0.AddSeconds(599));
        Assert.Same(first, Running("A"));

        await TickAsync(T0.AddSeconds(600));
        var second = Running("A");
        Assert.Equal(B, second.Settings.Path); // a video now: a new kind of player…
        Assert.True(first.Disposed);           // …and the picture's went away after it started
        Assert.Equal([A, B], _moves.Where(m => m.Id == "A").Select(m => m.Position.File));
        Assert.Equal((2, 3), (_moves.Last().Position.Number, _moves.Last().Position.Count));
    }

    [Fact]
    public async Task A_playlist_starts_over_after_the_last_file()
    {
        await _engine.SetAsync("A", PlaylistOf(10, false, A, C));

        await TickAsync(T0.AddSeconds(10));
        await TickAsync(T0.AddSeconds(20));

        Assert.Equal(A, Running("A").Settings.Path);
        Assert.Equal([C, A], Running("A").Applied.Select(s => s.Path)); // same picture player, new file each time
    }

    [Fact]
    public async Task Shuffle_shows_every_file_once_before_any_comes_again()
    {
        string[] pictures = [@"C:\P\1.jpg", @"C:\P\2.jpg", @"C:\P\3.jpg", @"C:\P\4.jpg", @"C:\P\5.jpg"];
        await _engine.SetAsync("A", PlaylistOf(10, true, pictures));

        for (int i = 1; i < 5; i++)
            await TickAsync(T0.AddSeconds(10 * i));

        var round = _moves.Select(m => m.Position.File).ToList();
        Assert.Equal(5, round.Count);
        Assert.Equal(pictures.Order(), round.Order());
    }

    [Fact]
    public async Task In_video_end_mode_videos_play_once_and_the_playlist_moves_on_when_they_end()
    {
        await _engine.SetAsync("A", PlaylistOf(Playlist.WhenVideoEnds, false, V1, V2));
        var player = Running("A");
        Assert.False(player.Settings.Loop);

        await TickAsync(T0.AddHours(5)); // no clock for videos in this mode
        Assert.Equal(V1, player.Settings.Path);

        player.RaiseEnded();
        await _engine.ReconcileAsync();
        Assert.Equal(V2, player.Settings.Path);
        Assert.Same(player, Running("A")); // same kind: the player just opens the next file
    }

    [Fact]
    public async Task In_video_end_mode_pictures_stay_for_a_minute()
    {
        await _engine.SetAsync("A", PlaylistOf(Playlist.WhenVideoEnds, false, A, V1));

        await TickAsync(T0.AddSeconds(59));
        Assert.Equal(A, Running("A").Settings.Path);

        await TickAsync(T0.AddSeconds(60));
        Assert.Equal(V1, Running("A").Settings.Path);
    }

    [Fact]
    public async Task A_playlist_with_one_video_just_loops_it()
    {
        await _engine.SetAsync("A", PlaylistOf(Playlist.WhenVideoEnds, false, V1));
        var player = Running("A");

        player.RaiseEnded();
        await TickAsync(T0.AddHours(1));

        Assert.True(player.Settings.Loop);
        Assert.Empty(player.Applied);
        Assert.Single(_moves);
    }

    [Fact]
    public async Task A_paused_video_playlist_waits_and_moves_on_once_it_can_be_seen_again()
    {
        await _engine.SetAsync("A", PlaylistOf(60, false, V1, V2));
        Running("A").RaiseStarted();
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0]));

        await TickAsync(T0);
        await TickAsync(T0.AddMinutes(5));
        Assert.Equal(V1, Running("A").Settings.Path);

        _host.Covering.Clear();
        await TickAsync(T0.AddMinutes(5).AddSeconds(1));
        Assert.Equal(V2, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Pause_all_holds_playlists_too()
    {
        await _engine.SetAsync("A", PlaylistOf(10, false, A, C));
        _engine.SetPaused(true);

        await TickAsync(T0.AddMinutes(10));
        Assert.Equal(A, Running("A").Settings.Path);

        _engine.SetPaused(false);
        await TickAsync(T0.AddMinutes(10).AddSeconds(1));
        Assert.Equal(C, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Picture_playlists_look_at_windows_only_when_its_time_and_wait_under_a_fullscreen_app()
    {
        await _engine.SetAsync("A", PlaylistOf(60, false, A, C));
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0]));

        await TickAsync(T0.AddSeconds(30));
        Assert.Equal(0, _host.CoveringQueries); // pictures alone: no window scans

        await TickAsync(T0.AddSeconds(60));
        Assert.Equal(1, _host.CoveringQueries);
        Assert.Equal(A, Running("A").Settings.Path); // hidden: keep it for when it can be seen

        _host.Covering.Clear();
        await TickAsync(T0.AddSeconds(61));
        Assert.Equal(C, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Files_that_cant_be_shown_are_skipped()
    {
        await _engine.SetAsync("A", PlaylistOf(600, false, V1, V2, V3));

        Running("A").RaiseFailed("damaged");
        await _engine.ReconcileAsync();

        Assert.Equal(V2, Running("A").Settings.Path);
        Assert.NotEqual(WallpaperStatus.Error, LastStatus("A").Status);
    }

    [Fact]
    public async Task A_playlist_where_nothing_can_be_shown_says_so()
    {
        await _engine.SetAsync("A", PlaylistOf(600, false, V1, V2));

        Running("A").RaiseFailed("damaged");
        await _engine.ReconcileAsync();
        Running("A").RaiseFailed("damaged");
        await _engine.ReconcileAsync();

        var (status, detail) = LastStatus("A");
        Assert.Equal(WallpaperStatus.Error, status);
        Assert.StartsWith("None of the files in this playlist can be shown", detail);
    }

    [Fact]
    public async Task A_folder_with_nothing_to_show_says_so()
    {
        await _engine.SetAsync("A", PlaylistOf(600, false, Folder("notes.txt")));

        Assert.Empty(_host.Started);
        Assert.Equal((WallpaperStatus.Error, "No videos or pictures found in this playlist's files and folders"), LastStatus("A"));
    }

    [Fact]
    public async Task Folders_in_a_playlist_bring_their_videos_and_pictures()
    {
        var folder = Folder("10.jpg", "2.jpg", "notes.txt", @"sub\1.mp4");
        await _engine.SetAsync("A", PlaylistOf(10, false, folder, C));

        Assert.Equal(Path.Combine(folder, "2.jpg"), Running("A").Settings.Path);
        Assert.Equal(4, _moves.Last().Position.Count);
    }

    [Fact]
    public async Task Same_on_all_displays_shows_one_playlist_everywhere_and_moves_once_per_video()
    {
        await _engine.SetLayoutAsync(WallpaperLayout.Duplicate, PlaylistOf(Playlist.WhenVideoEnds, false, V1, V2, V3));
        Assert.All(new[] { Running("A"), Running("B") }, w => Assert.Equal(V1, w.Settings.Path));

        Running("A").RaiseEnded();
        Running("B").RaiseEnded(); // the other copy ends a moment later: not another move
        await _engine.ReconcileAsync();

        Assert.All(new[] { Running("A"), Running("B") }, w => Assert.Equal(V2, w.Settings.Path));
        Assert.Equal([V1, V2], _moves.Where(m => m.Id == WallpaperEngine.SharedId).Select(m => m.Position.File));
    }

    [Fact]
    public async Task After_a_restart_a_playlist_carries_on_where_it_was()
    {
        _engine.ResumePlaylist("A", C, T0.AddMinutes(-4));
        await _engine.SetAsync("A", PlaylistOf(300, false, A, B, C));

        Assert.Equal(C, Running("A").Settings.Path);

        await TickAsync(T0.AddMinutes(1)); // it had been showing for 5 minutes by now
        Assert.Equal(A, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Changing_the_timing_keeps_the_current_file()
    {
        await _engine.SetAsync("A", PlaylistOf(3600, false, A, C));
        await TickAsync(T0.AddMinutes(5));

        _engine.UpdateLive("A", PlaylistOf(60, false, A, C));
        Assert.Equal(A, Running("A").Settings.Path);

        await TickAsync(T0.AddMinutes(6)); // the new timing counts from when it was first shown
        Assert.Equal(C, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Switching_to_video_end_mode_live_stops_the_looping()
    {
        await _engine.SetAsync("A", PlaylistOf(600, false, V1, V2));
        Assert.True(Running("A").Settings.Loop);

        _engine.UpdateLive("A", PlaylistOf(Playlist.WhenVideoEnds, false, V1, V2));

        Assert.False(Running("A").Settings.Loop);
        Assert.Equal(V1, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Next_moves_on_right_away()
    {
        await _engine.SetAsync("A", PlaylistOf(3600, false, A, C));

        _engine.NextInPlaylist("A");
        await _engine.ReconcileAsync();

        Assert.Equal(C, Running("A").Settings.Path);
    }

    [Fact]
    public async Task Applying_the_same_files_again_keeps_the_place()
    {
        await _engine.SetAsync("A", PlaylistOf(10, false, A, B, C));
        await TickAsync(T0.AddSeconds(10));

        await _engine.SetAsync("A", PlaylistOf(10, false, A, B, C) with { Fit = FitMode.Fit });

        Assert.Equal(B, Running("A").Settings.Path);
        Assert.Equal(FitMode.Fit, Running("A").Settings.Fit);
    }

    [Fact]
    public void Folders_list_their_files_in_natural_order()
    {
        var folder = Folder("10.jpg", "2.jpg", "1.png", "notes.txt", @"sub\3.mp4");

        var files = MediaFiles.Expand([folder, @"C:\missing.jpg"], MediaFiles.IsSupported);

        Assert.Equal(["1.png", "2.jpg", "10.jpg", @"sub\3.mp4"], files.Take(4).Select(f => Path.GetRelativePath(folder, f)));
        Assert.Equal(@"C:\missing.jpg", files[4]); // kept: showing it will say what's wrong
    }

    // ---- Music ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Music_plays_a_folders_songs_in_order_and_reports_each_song()
    {
        var folder = Folder("b.mp3", "a.flac", "cover.jpg");
        await _engine.SetMusicAsync(new MusicSettings([folder]));

        var music = Assert.Single(_host.Music);
        Assert.Equal(["a.flac", "b.mp3"], music.Files.Select(Path.GetFileName));
        Assert.Equal(0, music.Start);
        Assert.True(_engine.IsMusicOn);

        music.RaiseTrack(1);
        var state = _music.Last();
        Assert.Equal((WallpaperStatus.Playing, Path.Combine(folder, "b.mp3"), 2, 2), (state.Status, state.Song, state.Number, state.Count));
    }

    [Fact]
    public async Task Music_starts_with_the_saved_song()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2, Song3]), startWith: Song3);

        Assert.Equal(2, Assert.Single(_host.Music).Start);
    }

    [Fact]
    public async Task Volume_and_shuffle_change_without_interrupting_the_song()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2]));

        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2], Shuffle: true, Volume: 20));

        var music = Assert.Single(_host.Music);
        Assert.Equal((20, true), (music.Settings.Volume, music.Settings.Shuffle));
        Assert.False(music.Disposed);
    }

    [Fact]
    public async Task A_new_list_carries_on_with_the_current_song_if_its_in_it()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2]));
        _host.Music[0].RaiseTrack(1);

        await _engine.SetMusicAsync(new MusicSettings([Song3, Song2]));

        Assert.True(_host.Music[0].Disposed);
        Assert.Equal(1, _host.Music[1].Start);
    }

    [Fact]
    public async Task Music_pauses_for_pause_all_a_lock_the_screen_going_off_and_fullscreen_apps()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1]));
        var music = _host.Music[0];
        music.RaiseTrack(0);

        _engine.SetPaused(true);
        Assert.True(music.IsPaused);
        _engine.SetPaused(false);
        Assert.False(music.IsPaused);

        _engine.SessionLocked = true;
        _engine.CheckNow(T0);
        Assert.Equal("Paused while the PC is locked", music.AutoPauseReason);
        _engine.SessionLocked = false;

        _engine.DisplayOff = true;
        _engine.CheckNow(T0);
        Assert.Equal("Paused while the screen is off", music.AutoPauseReason);
        _engine.DisplayOff = false;

        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[1], name: "Game"));
        _engine.CheckNow(T0);
        Assert.True(music.IsPaused);
        Assert.Equal((WallpaperStatus.Paused, "Game is fullscreen"), (_music.Last().Status, _music.Last().Detail));

        _host.Covering.Clear();
        _engine.CheckNow(T0);
        Assert.False(music.IsPaused);
        Assert.Equal(WallpaperStatus.Playing, _music.Last().Status);
    }

    [Fact]
    public async Task Music_keeps_playing_with_a_maximized_window_or_on_battery()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1]));
        _host.Covering.Add(FakeHost.WindowOn(_host.Monitors[0], maximized: true));
        _engine.OnBattery = true;
        _engine.EnergySaver = true;

        _engine.CheckNow(T0);

        Assert.False(_host.Music[0].IsPaused);
    }

    [Fact]
    public async Task Music_starts_paused_while_the_PC_is_locked()
    {
        _engine.SessionLocked = true;

        await _engine.SetMusicAsync(new MusicSettings([Song1]));

        Assert.True(_host.Music[0].IsPaused);
    }

    [Fact]
    public async Task Stop_all_stops_the_music_too()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1]));

        await _engine.StopAllAsync();

        Assert.True(_host.Music[0].Disposed);
        Assert.False(_engine.IsMusicOn);
        Assert.Equal(WallpaperStatus.Stopped, _music.Last().Status);
    }

    [Fact]
    public async Task Music_that_cant_be_played_stops_with_an_error()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2]));

        _host.Music[0].RaiseFailed("None of the songs could be played (unrecognized file format)");
        for (int i = 0; i < 200 && _music.Last().Status != WallpaperStatus.Error; i++)
            await Task.Delay(10); // mpv can't be shut down from its own thread: that happens in the background

        Assert.Equal(WallpaperStatus.Error, _music.Last().Status);
        Assert.True(_host.Music[0].Disposed);
        Assert.False(_engine.IsMusicOn);
    }

    [Fact]
    public async Task A_music_folder_without_songs_says_so()
    {
        await _engine.SetMusicAsync(new MusicSettings([Folder("cover.jpg")]));

        Assert.Empty(_host.Music);
        Assert.Equal(WallpaperStatus.Error, _music.Last().Status);
        Assert.StartsWith("No music found", _music.Last().Detail);
    }

    [Fact]
    public async Task Next_song_skips()
    {
        await _engine.SetMusicAsync(new MusicSettings([Song1, Song2]));

        _engine.NextSong();

        Assert.Equal(1, _host.Music[0].Skips);
    }
}
