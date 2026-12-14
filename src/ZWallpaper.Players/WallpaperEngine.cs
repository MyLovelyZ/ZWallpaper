using System.Collections.Concurrent;
using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.Players;

public enum WallpaperStatus { Stopped, Starting, Playing, Paused, Error }

/// <summary>What the background music is doing: the song playing (or paused), its place in the list, or the problem.</summary>
public sealed record MusicState(WallpaperStatus Status, string? Detail, string? Song = null, int Number = 0, int Count = 0);

/// <summary>
/// Runs wallpapers on monitors, and the background music. Callers say what they <em>want</em>: one
/// wallpaper per monitor (<see cref="SetAsync"/>), or one for all of them, duplicated or spanned
/// (<see cref="SetLayoutAsync"/>); a wallpaper can be a playlist. The engine makes reality match, now and
/// whenever monitors change (<see cref="ReconcileAsync"/>) or explorer.exe restarts.
/// All public members are safe to call from any thread. Events are raised on background threads.
/// </summary>
public sealed class WallpaperEngine : IAsyncDisposable
{
    /// <summary>The id of the one wallpaper spanning all monitors (<see cref="WallpaperLayout.Span"/>), as reported by <see cref="StatusChanged"/>.</summary>
    public const string SpanId = "*span*";

    /// <summary>The playlist id of the shared wallpaper (<see cref="WallpaperLayout.Duplicate"/> and <see cref="WallpaperLayout.Span"/>).
    /// A display's own playlist has the display's id.</summary>
    public const string SharedId = "*all*";

    private readonly IWallpaperHost _system;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _musicGate = new(1, 1);
    private readonly ConcurrentDictionary<string, WallpaperSettings> _wanted = new();
    private readonly ConcurrentDictionary<string, IWallpaper> _active = new();
    private readonly ConcurrentDictionary<string, PlaylistRun> _runs = new();
    private readonly ConcurrentDictionary<string, (string File, DateTime Since)> _resume = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _watch;
    private volatile WallpaperLayout _layout = WallpaperLayout.PerDisplay;
    private volatile WallpaperSettings? _shared;
    private volatile ScreenRect[] _monitorAreas = []; // every connected monitor, as of the last reconcile
    private volatile string? _mainMonitorId;          // the primary one, as of the last reconcile
    private IMusicPlayer? _music;
    private volatile bool _paused;
    private volatile bool _pauseWhenFullscreen = true;
    private volatile bool _pauseWhenMaximized = true;
    private volatile bool _pauseOnBattery = true;
    private volatile bool _pauseInEnergySaver = true;
    private volatile bool _sessionLocked;
    private volatile bool _displayOff;
    private volatile bool _onBattery;
    private volatile bool _energySaver;
    private volatile string? _sleepingFor;
    private volatile bool _disposed;

    public WallpaperEngine() : this(new DesktopWallpaperHost(), watch: true) { }

    /// <param name="watch">Check covering windows, pause rules and playlists every 750 ms. Tests call <see cref="CheckNow"/> instead.</param>
    internal WallpaperEngine(IWallpaperHost system, bool watch)
    {
        _system = system;
        _watch = watch ? Task.Run(() => WatchAsync(_stop.Token)) : Task.CompletedTask;
    }

    /// <summary>(monitorId, status, detail). Detail is the video info when playing, or the error message.</summary>
    public event Action<string, WallpaperStatus, string?>? StatusChanged;

    /// <summary>A playlist moved to another file (or started): (playlist id, where it is now). See <see cref="SharedId"/>.</summary>
    public event Action<string, PlaylistPosition>? PlaylistMoved;

    /// <summary>The background music started, moved to the next song, paused, stopped or failed.</summary>
    public event Action<MusicState>? MusicChanged;

    /// <summary>Paused by the user ("Pause all").</summary>
    public bool IsPaused => _paused;

    /// <summary>Pause a monitor's wallpaper while a fullscreen app covers that monitor (and the music while one is open anywhere).</summary>
    public bool PauseWhenFullscreen { get => _pauseWhenFullscreen; set => _pauseWhenFullscreen = value; }

    /// <summary>Pause a monitor's wallpaper while an app is maximized on that monitor.</summary>
    public bool PauseWhenMaximized { get => _pauseWhenMaximized; set => _pauseWhenMaximized = value; }

    /// <summary>Pause every wallpaper while the PC runs on battery (see <see cref="OnBattery"/>). Not the music.</summary>
    public bool PauseOnBattery { get => _pauseOnBattery; set => _pauseOnBattery = value; }

    /// <summary>Pause every wallpaper while Windows' Energy Saver (Battery Saver) is on. Not the music.</summary>
    public bool PauseInEnergySaver { get => _pauseInEnergySaver; set => _pauseInEnergySaver = value; }

    /// <summary>The Windows session is locked: nobody can see or hear the desktop, so everything pauses.</summary>
    public bool SessionLocked { get => _sessionLocked; set => _sessionLocked = value; }

    /// <summary>The screen is off (display sleep): nobody is there, so everything pauses.</summary>
    public bool DisplayOff { get => _displayOff; set => _displayOff = value; }

    /// <summary>The PC runs on battery (unplugged laptop).</summary>
    public bool OnBattery { get => _onBattery; set => _onBattery = value; }

    /// <summary>Windows' Energy Saver (Battery Saver) is on.</summary>
    public bool EnergySaver { get => _energySaver; set => _energySaver = value; }

    /// <summary>
    /// The name of an app that should have the whole PC (like "Blender") while it's open, else null. While it's
    /// set, ZWallpaper sleeps: every video is paused and unloaded at once (its last frame stays on the desktop),
    /// the music pauses, playlists wait, and no windows are looked at. Back to null, everything carries on.
    /// </summary>
    public string? SleepingFor { get => _sleepingFor; set => _sleepingFor = value; }

    private string? SleepReason => _sleepingFor is { } app ? $"Sleeping while {app} is open" : null;

    /// <summary>
    /// How long a wallpaper must stay out of sight (fullscreen app, PC locked, screen off) before its
    /// player is unloaded to free memory. It loads again, at the same spot, once it's visible.
    /// Not done for maximized windows: those come and go all the time, and reloading shows black for a moment.
    /// </summary>
    public TimeSpan UnloadWhenHiddenAfter { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>After explorer.exe restarts: how long to wait between attempts to re-attach.</summary>
    internal TimeSpan RecoverRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The time, for playlists. Tests set their own.</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public bool IsActive(string monitorId) => _active.ContainsKey(monitorId);

    /// <summary>The background music is on (playing or paused).</summary>
    public bool IsMusicOn => Volatile.Read(ref _music) is not null;

    /// <summary>One wallpaper per monitor (<see cref="SetAsync"/>), the same on all, or one across all.</summary>
    public WallpaperLayout Layout => _layout;

    /// <summary>
    /// Plays <paramref name="settings"/> on the monitor, or stops it when null. Only shown in the
    /// <see cref="WallpaperLayout.PerDisplay"/> layout; in the others it's kept for when the layout switches back.
    /// </summary>
    public async Task SetAsync(string monitorId, WallpaperSettings? settings)
    {
        if (settings is null)
            _wanted.TryRemove(monitorId, out _);
        else
            _wanted[monitorId] = settings;
        GiveAnotherChance(monitorId);
        await ReconcileAsync();
    }

    /// <summary>
    /// Switches the layout. <paramref name="shared"/> is what <see cref="WallpaperLayout.Duplicate"/> shows on
    /// every monitor and <see cref="WallpaperLayout.Span"/> shows across all of them (null: nothing).
    /// Switching back to <see cref="WallpaperLayout.PerDisplay"/> brings back each monitor's own wallpaper.
    /// </summary>
    public async Task SetLayoutAsync(WallpaperLayout layout, WallpaperSettings? shared)
    {
        _layout = layout;
        _shared = shared;
        GiveAnotherChance(SharedId);
        await ReconcileAsync();
    }

    /// <summary>
    /// After an app restart: carry on with this file of the playlist, shown since then. Call before the
    /// playlist is set (<see cref="SetAsync"/>, <see cref="SetLayoutAsync"/>); ignored if the file isn't in it anymore.
    /// </summary>
    public void ResumePlaylist(string playlistId, string file, DateTime shownSinceUtc) =>
        _resume[playlistId] = (file, shownSinceUtc);

    /// <summary>Moves a playlist that's on screen to its next file now ("Next").</summary>
    public void NextInPlaylist(string playlistId)
    {
        if (_runs.TryGetValue(playlistId, out var run) && WallpapersOf(playlistId).Length > 0)
            Move(playlistId, run, Clock(), from: null);
    }

    /// <summary>
    /// Fast path for live tweaks (volume slider, fit mode, playlist timing): updates a running wallpaper in place.
    /// Does nothing if that monitor isn't playing its own wallpaper.
    /// </summary>
    public void UpdateLive(string monitorId, WallpaperSettings settings)
    {
        if (_layout != WallpaperLayout.PerDisplay || !_active.TryGetValue(monitorId, out var wp))
            return;
        _wanted[monitorId] = settings;
        if (!UpdateRun(monitorId, settings))
            ReconcileSoon();
        else if (Resolve(monitorId, settings) is { } now)
            ApplyLive(wp, now);
    }

    /// <summary>Live tweaks to the shared wallpaper of the Duplicate and Span layouts. Does nothing if it isn't running.</summary>
    public void UpdateSharedLive(WallpaperSettings settings)
    {
        if (_layout == WallpaperLayout.PerDisplay || _shared is null)
            return;
        _shared = settings;
        if (!UpdateRun(SharedId, settings))
        {
            ReconcileSoon();
            return;
        }
        if (Resolve(SharedId, settings) is not { } now)
            return;
        foreach (var wp in _active.Values)
            ApplyLive(wp, _layout == WallpaperLayout.Duplicate ? CopyFor(wp.MonitorId, now) : now);
    }

    private void ApplyLive(IWallpaper wp, WallpaperSettings settings)
    {
        try
        {
            double oldSpeed = wp.Settings.Speed;
            lock (wp)
            {
                wp.Apply(settings);
                RaiseStatus(wp); // refresh the "· 0.5× speed" part of the status
            }
            if (oldSpeed != settings.Speed && !wp.IsStatic)
                Log.Info($"Speed on {wp.MonitorId}: {settings.Speed:0.##}x requested, mpv reports {wp.ReadSpeed():0.##}x");
        }
        catch (Exception ex) { Log.Error($"Live update failed on {wp.MonitorId}", ex); }
    }

    /// <summary>Stops every wallpaper and the music ("Stop all").</summary>
    public async Task StopAllAsync()
    {
        _wanted.Clear();
        _shared = null;
        await ReconcileAsync();
        await SetMusicAsync(null);
    }

    /// <summary>"Pause all" / "Resume all", music included. Automatic pauses (fullscreen, battery…) still apply on top.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        foreach (var wp in _active.Values)
            UpdatePause(wp, wp.AutoPauseReason, forceStatus: true);
        if (Volatile.Read(ref _music) is { } music)
            UpdateMusicPause(music, music.AutoPauseReason, forceStatus: true);
    }

    /// <summary>
    /// Every 750 ms: is a fullscreen (or maximized) app hiding a monitor with a wallpaper, is the PC
    /// locked, the screen off, or on battery? Then pause, and unload the hidden ones if that lasts (see
    /// <see cref="UnloadWhenHiddenAfter"/>). Also moves playlists on when it's time. Polling is simple and
    /// cheap (one EnumWindows), and catches every way of going fullscreen. Option changes take effect on the next tick.
    /// </summary>
    private async Task WatchAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(750));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { CheckNow(Clock()); }
                catch (Exception ex) { Log.Error("Pause check failed", ex); }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One round of the pause rules for every running wallpaper and the music, then the playlists.</summary>
    internal void CheckNow(DateTime now)
    {
        var all = _active.Values.ToArray();
        foreach (var wp in all)
            wp.CheckAlive(); // explorer restarted under us? (backstop for WM_DESTROY)

        // Images cost nothing once drawn: no pausing, no unloading, and no window scan just for them.
        var active = all.Where(w => !w.IsStatic).ToArray();
        var music = Volatile.Read(ref _music);

        if (SleepReason is { } sleeping)
        {
            Sleep(sleeping, active, music, now);
            return;
        }

        bool locked = _sessionLocked, off = _displayOff, fs = _pauseWhenFullscreen, max = _pauseWhenMaximized;
        string? powerReason =
            _pauseOnBattery && _onBattery ? "Paused while on battery"
            : _pauseInEnergySaver && _energySaver ? "Paused while Energy Saver is on"
            : null;

        // One window scan for whatever needs it: videos (their monitors) and music (fullscreen apps anywhere).
        var monitors = _monitorAreas;
        bool watchMusic = music is not null && fs;
        var areas = active.SelectMany(AreasOf).Concat(watchMusic ? monitors : []).Distinct().ToArray();
        IReadOnlyList<FullscreenWindow>? covering = !locked && !off && (fs || max) && areas.Length > 0
            ? _system.FindCovering(areas, includeMaximized: max)
            : null;

        foreach (var wp in active)
        {
            // Hidden: nobody can see this wallpaper. Visible but paused (battery): it shows a still frame.
            string? hiddenReason;
            bool canUnload = true;
            if (locked)
                hiddenReason = "Paused while the PC is locked";
            else if (off)
                hiddenReason = "Paused while the screen is off";
            else
                (hiddenReason, canUnload) = Hidden(AreasOf(wp), covering ?? [], fs, max);
            var reason = hiddenReason ?? powerReason;

            UpdateLoaded(wp, hidden: hiddenReason is not null, canUnload, pausedWhenShown: _paused || reason is not null, now);
            UpdatePause(wp, reason); // no-op unless something changed
        }

        if (music is not null)
        {
            // Music goes on while you work (maximized windows, battery), but not over a game or a film,
            // and not when nobody's there.
            var game = fs ? covering?.FirstOrDefault(w => !w.IsMaximized && monitors.Any(w.Covers)) : null;
            string? musicReason = locked ? "Paused while the PC is locked"
                : off ? "Paused while the screen is off"
                : game is not null ? $"{game.AppName} is fullscreen"
                : null;
            UpdateMusicPause(music, musicReason);
        }

        AdvancePlaylists(now, locked || off, fs, max, covering);
    }

    /// <summary>
    /// Sleeping for an app (<see cref="SleepingFor"/>): every video is paused and unloaded right away, and the
    /// music paused. Nothing else: no window scan, and playlists wait.
    /// </summary>
    private void Sleep(string reason, IWallpaper[] videos, IMusicPlayer? music, DateTime now)
    {
        foreach (var wp in videos)
        {
            UpdatePause(wp, reason);
            UpdateLoaded(wp, hidden: true, canUnload: true, pausedWhenShown: true, now, unloadAfter: TimeSpan.Zero);
        }
        if (music is not null)
            UpdateMusicPause(music, reason);
    }

    /// <summary>The monitors a wallpaper shows on: its own, or all of them when it spans.</summary>
    private IReadOnlyList<ScreenRect> AreasOf(IWallpaper wp) =>
        wp.MonitorId == SpanId && _monitorAreas is { Length: > 0 } areas ? areas : [wp.Bounds];

    /// <summary>
    /// Hidden when apps cover every one of <paramref name="areas"/>: a spanned wallpaper keeps playing while
    /// any part of it can be seen. Unloading is only allowed when none of the covers is a maximized window.
    /// </summary>
    private static (string? Reason, bool CanUnload) Hidden(IReadOnlyList<ScreenRect> areas,
        IReadOnlyList<FullscreenWindow> covering, bool fullscreen, bool maximized)
    {
        var covers = new List<FullscreenWindow>(areas.Count);
        foreach (var area in areas)
        {
            var cover = covering.FirstOrDefault(w => w.Covers(area) && (w.IsMaximized ? maximized : fullscreen));
            if (cover is null)
                return (null, true);
            covers.Add(cover);
        }
        bool canUnload = covers.All(c => !c.IsMaximized);
        if (covers.Count == 1)
            return (covers[0].Describe(), canUnload);
        var names = covers.Select(c => c.AppName).Distinct().ToList();
        var who = names.Count == 1 ? $"{names[0]} covers" : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]} cover";
        return ($"{who} every display", canUnload);
    }

    /// <summary>
    /// Unloads the player of a wallpaper that has been out of sight for <see cref="UnloadWhenHiddenAfter"/>
    /// (or <paramref name="unloadAfter"/>), and loads it again as soon as it can be seen.
    /// </summary>
    private void UpdateLoaded(IWallpaper wp, bool hidden, bool canUnload, bool pausedWhenShown, DateTime now,
        TimeSpan? unloadAfter = null)
    {
        lock (wp)
        {
            if (hidden && canUnload)
            {
                wp.HiddenSince ??= now;
                if (wp.IsSuspended || now - wp.HiddenSince < (unloadAfter ?? UnloadWhenHiddenAfter))
                    return;
                try
                {
                    wp.Suspend();
                    Log.Info($"Unloaded the player on {wp.MonitorId} to free memory");
                }
                catch (Exception ex) { Log.Error($"Unloading the player on {wp.MonitorId} failed", ex); }
                return;
            }

            wp.HiddenSince = null;
            if (hidden || !wp.IsSuspended)
                return; // still hidden (e.g. now by a maximized window): stay unloaded until visible
            if (wp.ReloadFailedAt is { } failed && now - failed < TimeSpan.FromSeconds(30))
                return;
            try
            {
                wp.Resume(paused: pausedWhenShown); // paused: shows a still frame (e.g. on battery)
                wp.ReloadFailedAt = null;
                Log.Info($"Reloaded the player on {wp.MonitorId}");
            }
            catch (Exception ex)
            {
                wp.ReloadFailedAt = now;
                Log.Error($"Reloading the player on {wp.MonitorId} failed", ex);
                Raise(wp.MonitorId, WallpaperStatus.Error, $"Couldn't restart the video: {ex.Message}");
            }
        }
    }

    /// <summary>Applies "paused = user paused OR auto-paused" to one wallpaper, and reports changes.</summary>
    private void UpdatePause(IWallpaper wp, string? autoReason, bool forceStatus = false)
    {
        if (wp.IsStatic)
            return; // an image has nothing to pause
        lock (wp)
        {
            bool reasonChanged = wp.AutoPauseReason != autoReason;
            wp.AutoPauseReason = autoReason;
            bool shouldPause = _paused || autoReason is not null;
            bool stateChanged = wp.IsPaused != shouldPause;
            if (!reasonChanged && !stateChanged && !forceStatus)
                return;

            if (stateChanged)
            {
                try { wp.SetPaused(shouldPause); }
                catch (ObjectDisposedException) { return; } // stopped meanwhile
                catch (Exception ex) { Log.Error("Pause failed", ex); return; }
            }
            if (reasonChanged)
                Log.Info(autoReason is null ? $"Auto-pause ended on {wp.MonitorId}" : $"Auto-paused {wp.MonitorId}: {autoReason}");
            RaiseStatus(wp);
        }
    }

    private void RaiseStatus(IWallpaper wp)
    {
        if (wp.IsSuspended && wp.ReloadFailedAt is not null)
            return; // reloading failed and was reported as an error; keep showing that
        if (wp.IsPaused)
            Raise(wp.MonitorId, WallpaperStatus.Paused, _paused ? null : wp.AutoPauseReason);
        else if (wp.Summary is { } summary) // otherwise it hasn't started yet; Started will report it
        {
            double speed = wp.Settings.Speed;
            var detail = wp.IsStatic || Math.Abs(speed - 1.0) < 0.001 ? summary : $"{summary} · {speed:0.##}× speed";
            Raise(wp.MonitorId, WallpaperStatus.Playing, detail);
        }
    }

    // ---- Playlists -------------------------------------------------------------------------------

    /// <summary>A display's own playlist has its id; in the shared layouts every wallpaper shows the shared one.</summary>
    private string PlaylistIdOf(string wallpaperId) => _layout == WallpaperLayout.PerDisplay ? wallpaperId : SharedId;

    private IWallpaper[] WallpapersOf(string playlistId) =>
        _active.Values.Where(w => PlaylistIdOf(w.MonitorId) == playlistId).ToArray();

    /// <summary>
    /// What a player gets: the settings themselves, or for a playlist its current file
    /// (null when the playlist found nothing to show).
    /// </summary>
    private WallpaperSettings? Resolve(string playlistId, WallpaperSettings wanted)
    {
        if (wanted.Playlist is null)
            return wanted;
        if (!_runs.TryGetValue(playlistId, out var run))
            return null;
        lock (run)
            return run.Current is { } file ? wanted with { Path = file, Playlist = null, Loop = run.LoopVideos } : null;
    }

    /// <summary>
    /// Creates the playlists that are wanted (reading their folders) and drops the ones that aren't.
    /// The same files as before keep their place; only timing and shuffle are taken over.
    /// </summary>
    private async Task PrepareRunsAsync()
    {
        var wanted = new Dictionary<string, Playlist>();
        foreach (var (id, settings) in _wanted)
            if (settings.Playlist is { } p)
                wanted[id] = p;
        if (_shared?.Playlist is { } shared)
            wanted[SharedId] = shared;

        foreach (var id in _runs.Keys)
            if (!wanted.ContainsKey(id))
                _runs.TryRemove(id, out _);

        foreach (var (id, playlist) in wanted)
        {
            if (_runs.TryGetValue(id, out var existing) && UpdateRun(existing, playlist))
                continue;
            var files = await Task.Run(() => ExpandWallpapers(playlist.Items));
            var run = new PlaylistRun(playlist, files, Clock(), _resume.TryRemove(id, out var resume) ? resume : null);
            _runs[id] = run;
            if (run.Position is { } position)
            {
                Log.Info($"Playlist {id}: {files.Count} file(s), starting with {position.File}");
                RaisePlaylistMoved(id, position);
            }
        }
    }

    private static List<string> ExpandWallpapers(IEnumerable<string> items) => MediaFiles.Expand(items, MediaFiles.IsSupported);

    /// <summary>Same files: takes over timing and shuffle. False when the files differ (it needs a new run).</summary>
    private static bool UpdateRun(PlaylistRun run, Playlist playlist)
    {
        lock (run)
        {
            if (!run.Playlist.SameItems(playlist))
                return false;
            if (!run.Playlist.Equals(playlist))
                run.Update(playlist);
            return true;
        }
    }

    /// <summary>Live tweak: false if the files changed, which needs a reconcile.</summary>
    private bool UpdateRun(string playlistId, WallpaperSettings settings) =>
        settings.Playlist is not { } p
            ? !_runs.ContainsKey(playlistId)
            : _runs.TryGetValue(playlistId, out var run) && UpdateRun(run, p);

    /// <summary>The user picked files or clicked Start: a playlist whose files all failed may try them again.</summary>
    private void GiveAnotherChance(string playlistId)
    {
        if (_runs.TryGetValue(playlistId, out var run))
            lock (run)
                run.FailuresInARow = 0;
    }

    /// <summary>Moves playlists on whose time is up, while someone can see them.</summary>
    private void AdvancePlaylists(DateTime now, bool nobodyThere, bool fs, bool max, IReadOnlyList<FullscreenWindow>? covering)
    {
        if (_paused || nobodyThere || _runs.IsEmpty)
            return;
        foreach (var (id, run) in _runs)
        {
            string? current;
            lock (run)
            {
                if (!run.IsDue(now))
                    continue;
                current = run.Current;
            }
            var shown = WallpapersOf(id);
            if (shown.Length == 0)
                continue; // not on screen in this layout

            // Only while it can be seen: a paused or unloaded video waits, and so does a picture under a
            // fullscreen or maximized app. Then it moves on as soon as it shows again.
            bool visible = shown.Any(w =>
            {
                if (!w.IsStatic)
                    return !w.IsPaused && !w.IsSuspended;
                if (!fs && !max)
                    return true;
                covering ??= _system.FindCovering(_monitorAreas, includeMaximized: max);
                return Hidden(AreasOf(w), covering, fs, max).Reason is null;
            });
            if (visible)
                Move(id, run, now, from: current);
        }
    }

    /// <summary>A video of a playlist that moves on "when each video ends" has ended.</summary>
    private void OnEnded(IWallpaper wp)
    {
        var id = PlaylistIdOf(wp.MonitorId);
        if (_runs.TryGetValue(id, out var run) && !run.LoopVideos)
            Move(id, run, Clock(), from: wp.Settings.Path);
    }

    /// <summary>
    /// Next file. <paramref name="from"/>: only if that's still the current one (two displays of
    /// "same on all" end their video at about the same time; the playlist moves once).
    /// </summary>
    private void Move(string playlistId, PlaylistRun run, DateTime now, string? from)
    {
        PlaylistPosition? position;
        lock (run)
        {
            if (from is not null && !SamePath(from, run.Current))
                return;
            run.MoveNext(now, () => ExpandWallpapers(run.Playlist.Items));
            position = run.Position;
        }
        if (position is null)
            return;
        Log.Info($"Playlist {playlistId}: {position.Number} of {position.Count}, {position.File}");
        RaisePlaylistMoved(playlistId, position);
        ReconcileSoon();
    }

    /// <summary>
    /// A playlist's file couldn't be shown: skip to the next one. False when the error should be reported
    /// as it is (not a playlist), or with <paramref name="error"/> reworded (nothing in it can be shown).
    /// </summary>
    private bool SkipBroken(string wallpaperId, string path, ref string error)
    {
        var id = PlaylistIdOf(wallpaperId);
        if (!_runs.TryGetValue(id, out var run))
            return false;
        lock (run)
        {
            if (!SamePath(path, run.Current))
                return true; // an older file: the playlist has moved on already
            if (run.Count < 2)
                return false;
            if (++run.FailuresInARow >= run.Count)
            {
                error = $"None of the files in this playlist can be shown ({error})";
                return false;
            }
        }
        Log.Info($"Playlist {id}: skipping {path} ({error})");
        Move(id, run, Clock(), from: path);
        return true;
    }

    private void OnStarted(IWallpaper wp)
    {
        if (_runs.TryGetValue(PlaylistIdOf(wp.MonitorId), out var run))
            lock (run)
                if (SamePath(wp.Settings.Path, run.Current))
                    run.FailuresInARow = 0;
        RaiseStatus(wp);
    }

    private void OnFailed(IWallpaper wp, string error)
    {
        var message = wp.IsStatic ? $"Can't show this image ({error})" : $"Can't play this file ({error})";
        if (!SkipBroken(wp.MonitorId, wp.Settings.Path, ref message))
            Raise(wp.MonitorId, WallpaperStatus.Error, message);
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- Targets and reconciling ------------------------------------------------------------------

    /// <summary>
    /// What should be running, by id, given the layout and the monitors connected right now: each monitor's
    /// own wallpaper, the shared one on every monitor, or the shared one once across all of them.
    /// Playlists that found nothing to show go to <paramref name="empty"/> instead.
    /// </summary>
    private Dictionary<string, (MonitorInfo Monitor, WallpaperSettings Settings)> Targets(
        IReadOnlyList<MonitorInfo> monitors, List<string> empty)
    {
        var targets = new Dictionary<string, (MonitorInfo, WallpaperSettings)>();
        var shared = _shared is { } s ? Resolve(SharedId, s) : null;
        switch (_layout)
        {
            case WallpaperLayout.PerDisplay:
                foreach (var m in monitors)
                {
                    if (!_wanted.TryGetValue(m.Id, out var own))
                        continue; // monitors that aren't connected right now start when they come back
                    if (Resolve(m.Id, own) is { } now)
                        targets[m.Id] = (m, now);
                    else
                        empty.Add(m.Id);
                }
                break;
            case WallpaperLayout.Duplicate when _shared is not null:
                foreach (var m in monitors)
                    if (shared is not null)
                        targets[m.Id] = (m, CopyFor(m.Id, shared));
                    else
                        empty.Add(m.Id);
                break;
            case WallpaperLayout.Span when _shared is not null && monitors.Count > 0:
                if (shared is not null)
                    targets[SpanId] = (SpanMonitor(monitors), shared);
                else
                    empty.Add(SpanId);
                break;
        }
        return targets;
    }

    /// <summary>The shared wallpaper as one monitor shows it when duplicated: one soundtrack (the main display's) is enough.</summary>
    private WallpaperSettings CopyFor(string monitorId, WallpaperSettings shared) =>
        shared.Audio && monitorId != _mainMonitorId ? shared with { Audio = false } : shared;

    /// <summary>
    /// All monitors as one: the rectangle around them (gaps and uneven edges included; those parts are just
    /// never seen). It renders on the main display's GPU.
    /// </summary>
    internal static MonitorInfo SpanMonitor(IReadOnlyList<MonitorInfo> monitors)
    {
        var main = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        var all = new ScreenRect(monitors.Min(m => m.Bounds.Left), monitors.Min(m => m.Bounds.Top),
            monitors.Max(m => m.Bounds.Right), monitors.Max(m => m.Bounds.Bottom));
        return main with { Index = -1, Id = SpanId, Bounds = all, WorkArea = all };
    }

    /// <summary>Still wanted on that id (monitor or <see cref="SpanId"/>), if its monitor is connected?</summary>
    private bool IsWanted(string id) => _layout switch
    {
        WallpaperLayout.PerDisplay => _wanted.ContainsKey(id),
        WallpaperLayout.Duplicate => _shared is not null && id != SpanId,
        _ => _shared is not null && id == SpanId,
    };

    /// <summary>Makes the running wallpapers match the wanted ones on the monitors connected right now.</summary>
    public async Task ReconcileAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
                return;

            var connected = _system.GetMonitors();
            _monitorAreas = connected.Select(m => m.Bounds).ToArray();
            _mainMonitorId = (connected.FirstOrDefault(m => m.IsPrimary) ?? connected.FirstOrDefault())?.Id;
            await PrepareRunsAsync();
            var empty = new List<string>();
            var targets = Targets(connected, empty);
            var replaced = new List<IWallpaper>();
            bool stoppedAny = false;

            // 1. Stop what is no longer wanted or whose monitor was unplugged. One that switches between
            //    video and image needs a different kind of player: it's replaced once the new one is up,
            //    so the desktop doesn't flash in between (a playlist going from a video to a picture).
            foreach (var (id, wp) in _active.ToArray())
            {
                if (targets.TryGetValue(id, out var target))
                {
                    if (target.Settings.IsImage == wp.Settings.IsImage)
                        continue;
                    _active.TryRemove(id, out _);
                    replaced.Add(wp);
                    continue;
                }
                _active.TryRemove(id, out _);
                await wp.DisposeAsync();
                stoppedAny = true;
                Raise(id, WallpaperStatus.Stopped, null);
            }

            foreach (var id in empty)
                Raise(id, WallpaperStatus.Error, "No videos or pictures found in this playlist's files and folders");

            // 2. Start or update what is wanted.
            foreach (var (id, (monitor, settings)) in targets)
            {
                try
                {
                    if (_active.TryGetValue(id, out var wp))
                    {
                        if (wp.Bounds != monitor.Bounds)
                            await wp.MoveAsync(monitor.Bounds);
                        if (wp.Settings != settings)
                            lock (wp)
                                wp.Apply(settings);
                        continue;
                    }

                    Raise(id, WallpaperStatus.Starting, null);
                    wp = await _system.StartAsync(monitor, settings, beforeLoad: w =>
                    {
                        w.Started += OnStarted;
                        w.Failed += OnFailed;
                        w.Lost += OnLost;
                        w.Ended += OnEnded;
                        // Sleeping: it opens paused, and the next check unloads it, leaving its first frame.
                        if (_paused || SleepReason is not null)
                            UpdatePause(w, autoReason: SleepReason);
                    });
                    _active[id] = wp;
                }
                catch (DllNotFoundException)
                {
                    Raise(id, WallpaperStatus.Error, "libmpv-2.dll is missing next to ZWallpaper.exe");
                }
                catch (Exception ex)
                {
                    Log.Error($"Could not start wallpaper on {monitor.DeviceName}", ex);
                    var message = ex.Message;
                    if (!SkipBroken(id, settings.Path, ref message))
                        Raise(id, WallpaperStatus.Error, message);
                }
            }

            // 3. The replaced ones, now that their successors are on screen.
            foreach (var wp in replaced)
                await wp.DisposeAsync();

            if (stoppedAny)
                await _system.AfterStoppedAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reconciles in the background (a playlist moved, a live change needs more than a tweak).</summary>
    private void ReconcileSoon() => _ = Task.Run(async () =>
    {
        try { await ReconcileAsync(); }
        catch (Exception ex) { Log.Error("Updating the wallpapers failed", ex); }
    });

    /// <summary>Our window vanished (explorer restarted): drop it and re-attach once the desktop is back.</summary>
    private void OnLost(IWallpaper lost) => _ = Task.Run(async () =>
    {
        try { await RecoverAsync(lost); }
        catch (Exception ex) { Log.Error($"Re-attaching on {lost.MonitorId} failed", ex); }
    });

    private async Task RecoverAsync(IWallpaper lost)
    {
        Log.Info($"Wallpaper window on {lost.MonitorId} was destroyed; re-attaching");
        Raise(lost.MonitorId, WallpaperStatus.Starting, "Desktop was reset, re-attaching…");

        await _gate.WaitAsync();
        try
        {
            if (_active.TryGetValue(lost.MonitorId, out var current) && current == lost)
                _active.TryRemove(lost.MonitorId, out _);
            _system.ResetDesktop();
        }
        finally
        {
            _gate.Release();
        }
        await lost.DisposeAsync();

        for (int attempt = 0; attempt < 10 && !_disposed; attempt++)
        {
            await Task.Delay(RecoverRetryDelay);
            if (!IsWanted(lost.MonitorId))
                return; // the user stopped it meanwhile
            if (!_system.IsShellReady())
                continue;
            await ReconcileAsync();
            if (_active.ContainsKey(lost.MonitorId))
                return;
        }

        if (!_disposed && IsWanted(lost.MonitorId) && !_active.ContainsKey(lost.MonitorId))
        {
            Log.Info($"Gave up re-attaching on {lost.MonitorId}");
            Raise(lost.MonitorId, WallpaperStatus.Error, "Couldn't reattach to the desktop. Click Start to try again.");
        }
    }

    // ---- Music --------------------------------------------------------------------------------------

    /// <summary>
    /// Plays <paramref name="music"/> in the background, or stops it when null. With the same songs as now,
    /// only the volume and shuffle change and the song carries on. A different list carries on with the
    /// current song if it's still in it; <paramref name="startWith"/> picks the first song (after a restart).
    /// </summary>
    public async Task SetMusicAsync(MusicSettings? music, string? startWith = null)
    {
        await _musicGate.WaitAsync();
        try
        {
            if (_disposed)
                return;
            var current = Volatile.Read(ref _music);
            if (music is not null && current is not null && current.Settings.SameItems(music))
            {
                lock (current)
                {
                    if (current.Settings.Volume != music.Volume)
                        current.SetVolume(music.Volume);
                    if (current.Settings.Shuffle != music.Shuffle)
                        current.SetShuffle(music.Shuffle);
                }
                return;
            }

            if (current is not null)
            {
                startWith ??= current.NowPlaying;
                Volatile.Write(ref _music, null);
                await Task.Run(current.Dispose);
                Log.Info("Music stopped");
            }
            if (music is null)
            {
                RaiseMusic(new MusicState(WallpaperStatus.Stopped, null));
                return;
            }

            RaiseMusic(new MusicState(WallpaperStatus.Starting, null));
            var files = await Task.Run(() => MediaFiles.Expand(music.Items, MediaFiles.IsAudio).Where(VideoWallpaper.IsLocalFile).ToList());
            if (files.Count == 0)
            {
                RaiseMusic(new MusicState(WallpaperStatus.Error,
                    "No music found. Pick MP3, M4A, FLAC, WAV, OGG or Opus files, or a folder with some in it."));
                return;
            }
            int found = startWith is null ? -1 : files.FindIndex(f => SamePath(f, startWith));
            int start = found >= 0 ? found : music.Shuffle ? Random.Shared.Next(files.Count) : 0;

            if (_monitorAreas.Length == 0) // music without wallpapers: it still needs the screens to spot fullscreen apps
                _monitorAreas = _system.GetMonitors().Select(m => m.Bounds).ToArray();
            string? reason = SleepReason
                ?? (_sessionLocked ? "Paused while the PC is locked" : _displayOff ? "Paused while the screen is off" : null);
            bool paused = _paused || reason is not null;
            var player = await Task.Run(() => _system.StartMusic(files, start, music, paused, beforeLoad: m =>
            {
                m.AutoPauseReason = reason;
                m.TrackChanged += OnTrackChanged;
                m.Failed += OnMusicFailed;
            }));
            Volatile.Write(ref _music, player);
            RaiseMusic(player);
        }
        catch (DllNotFoundException)
        {
            RaiseMusic(new MusicState(WallpaperStatus.Error, "libmpv-2.dll is missing next to ZWallpaper.exe"));
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the music", ex);
            RaiseMusic(new MusicState(WallpaperStatus.Error, ex.Message));
        }
        finally
        {
            _musicGate.Release();
        }
    }

    /// <summary>Skips to the next song now.</summary>
    public void NextSong()
    {
        if (Volatile.Read(ref _music) is not { } music)
            return;
        try
        {
            lock (music)
                music.Next();
        }
        catch (Exception ex) { Log.Error("Skipping to the next song failed", ex); }
    }

    private void UpdateMusicPause(IMusicPlayer music, string? autoReason, bool forceStatus = false)
    {
        lock (music)
        {
            bool reasonChanged = music.AutoPauseReason != autoReason;
            music.AutoPauseReason = autoReason;
            bool shouldPause = _paused || autoReason is not null;
            bool stateChanged = music.IsPaused != shouldPause;
            if (!reasonChanged && !stateChanged && !forceStatus)
                return;
            if (stateChanged)
            {
                try { music.SetPaused(shouldPause); }
                catch (ObjectDisposedException) { return; } // stopped meanwhile
                catch (Exception ex) { Log.Error("Pausing the music failed", ex); return; }
            }
            if (reasonChanged)
                Log.Info(autoReason is null ? "Music: auto-pause ended" : $"Music auto-paused: {autoReason}");
        }
        RaiseMusic(music);
    }

    private void OnTrackChanged(IMusicPlayer music)
    {
        Log.Info($"Music: {music.Number} of {music.Files.Count}, {music.NowPlaying}");
        RaiseMusic(music);
    }

    private void OnMusicFailed(IMusicPlayer music, string error)
    {
        Log.Info($"Music failed: {error}");
        // On mpv's own thread: it can't shut mpv down, so that happens elsewhere.
        _ = Task.Run(async () =>
        {
            await _musicGate.WaitAsync();
            try
            {
                if (Interlocked.CompareExchange(ref _music, null, music) != music)
                    return;
                music.Dispose();
            }
            finally
            {
                _musicGate.Release();
            }
            RaiseMusic(new MusicState(WallpaperStatus.Error, error));
        });
    }

    private void RaiseMusic(IMusicPlayer music)
    {
        if (Volatile.Read(ref _music) != music)
            return; // replaced or stopped meanwhile
        var status = music.IsPaused ? WallpaperStatus.Paused
            : music.NowPlaying is null ? WallpaperStatus.Starting
            : WallpaperStatus.Playing;
        var detail = music.IsPaused && !_paused ? music.AutoPauseReason : null;
        RaiseMusic(new MusicState(status, detail, music.NowPlaying, music.Number, music.Files.Count));
    }

    private void RaiseMusic(MusicState state)
    {
        try { MusicChanged?.Invoke(state); }
        catch (Exception ex) { Log.Error("MusicChanged handler failed", ex); }
    }

    // ---- Events ---------------------------------------------------------------------------------------

    private void Raise(string monitorId, WallpaperStatus status, string? detail)
    {
        try { StatusChanged?.Invoke(monitorId, status, detail); }
        catch (Exception ex) { Log.Error("StatusChanged handler failed", ex); }
    }

    private void RaisePlaylistMoved(string playlistId, PlaylistPosition position)
    {
        try { PlaylistMoved?.Invoke(playlistId, position); }
        catch (Exception ex) { Log.Error("PlaylistMoved handler failed", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _stop.Cancel();
        await _watch;
        _wanted.Clear();
        _shared = null;
        await ReconcileAsync(); // stops everything
        await SetMusicAsync(null);
        _disposed = true;
        _system.Dispose();
    }
}
