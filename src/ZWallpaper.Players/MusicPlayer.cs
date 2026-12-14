using System.Globalization;
using ZWallpaper.Core;
using ZWallpaper.Mpv;

namespace ZWallpaper.Players;

/// <summary>
/// Background music: one mpv instance with no window, playing a list of songs one after another and
/// round again after the last (mpv's own playlist, so each song plays to its end and the gap between
/// songs is as short as mpv makes it). A single song just loops.
/// </summary>
internal sealed class MusicPlayer : IMusicPlayer
{
    private readonly MpvPlayer _player;
    private readonly int _start;
    private int _failuresInARow;
    private int _failed;
    private volatile string? _nowPlaying;
    private volatile int _number;

    public MusicSettings Settings { get; private set; }
    public IReadOnlyList<string> Files { get; }
    public string? NowPlaying => _nowPlaying;
    public int Number => _number;
    public bool IsPaused { get; private set; }
    public string? AutoPauseReason { get; set; }

    public event Action<IMusicPlayer>? TrackChanged;
    public event Action<IMusicPlayer, string>? Failed;

    private MusicPlayer(MpvPlayer player, IReadOnlyList<string> files, int start, MusicSettings settings, bool paused)
    {
        _player = player;
        _start = start;
        Files = files;
        Settings = settings;
        IsPaused = paused;
    }

    /// <param name="files">Local files, in name order.</param>
    /// <param name="start">The one to start with.</param>
    public static MusicPlayer Start(IReadOnlyList<string> files, int start, MusicSettings settings, bool paused,
        Action<IMusicPlayer> beforeLoad, Action<string>? log)
    {
        foreach (var file in files)
            VideoWallpaper.EnsureLocalFile(file);

        bool single = files.Count == 1;
        var options = new Dictionary<string, string>
        {
            ["vid"] = "no",              // sound only: no video decoding and no window, even for files with cover art
            ["vo"] = "null",
            ["audio-display"] = "no",
            ["force-window"] = "no",
            ["hwdec"] = "no",
            ["volume"] = Math.Clamp(settings.Volume, 0, 100).ToString(CultureInfo.InvariantCulture),
            ["loop-file"] = single ? "inf" : "no",
            ["loop-playlist"] = single ? "no" : "inf", // stops by itself if no song in the list can be played
            ["keep-open"] = "no",
            ["pause"] = paused ? "yes" : "no",
            ["audio-client-name"] = "ZWallpaper",
        };
        var player = new MpvPlayer(IntPtr.Zero, options, log, logLevel: "error");
        var music = new MusicPlayer(player, files, start, settings, paused);
        try
        {
            player.FileStarted += music.OnFileStarted;
            player.PlaybackStarted += _ => Interlocked.Exchange(ref music._failuresInARow, 0);
            player.PlaybackFailed += music.OnPlaybackFailed;
            beforeLoad(music);

            // mpv's playlist is the list turned round so the chosen song comes first; "append-play" starts
            // it straight away. (Not "append" everything and then set playlist-pos: mpv, still starting
            // up, may already have made the first entry current without playing it, and writing the
            // same position again does nothing, so nothing would play.) Shuffling keeps the current
            // song current, and "unshuffle" puts the order back later.
            player.Command("loadfile", files[start], "append-play");
            for (int i = 1; i < files.Count; i++)
                player.Command("loadfile", files[(start + i) % files.Count], "append");
            if (settings.Shuffle && !single)
                player.Command("playlist-shuffle");
        }
        catch
        {
            player.Dispose();
            throw;
        }
        return music;
    }

    private void OnFileStarted(MpvFileStarted file)
    {
        _nowPlaying = file.Path;
        // In order: the song's place in the list (mpv's playlist starts at the song we started with).
        // Shuffled: its place in this round.
        _number = Settings.Shuffle || file.PlaylistIndex < 0
            ? file.PlaylistIndex + 1
            : (file.PlaylistIndex + _start) % Files.Count + 1;
        TrackChanged?.Invoke(this);
    }

    private void OnPlaybackFailed(string error)
    {
        // mpv moves on to the next song by itself. Only when none of them plays is it over.
        if (Interlocked.Increment(ref _failuresInARow) >= Files.Count && Interlocked.Exchange(ref _failed, 1) == 0)
            Failed?.Invoke(this, Files.Count == 1 ? $"Can't play this file ({error})" : $"None of the songs could be played ({error})");
    }

    public void SetVolume(int volume)
    {
        _player.SetProperty("volume", Math.Clamp(volume, 0, 100).ToString(CultureInfo.InvariantCulture));
        Settings = Settings with { Volume = volume };
    }

    public void SetPaused(bool paused)
    {
        _player.SetProperty("pause", paused ? "yes" : "no");
        IsPaused = paused;
    }

    public void SetShuffle(bool shuffle)
    {
        if (shuffle == Settings.Shuffle)
            return;
        if (Files.Count > 1)
            _player.Command(shuffle ? "playlist-shuffle" : "playlist-unshuffle");
        Settings = Settings with { Shuffle = shuffle };
    }

    public void Next()
    {
        if (Files.Count == 1)
            _player.Command("seek", "0", "absolute"); // a single song: start it over
        else
            _player.Command("playlist-next", "force");
    }

    public void Dispose() => _player.Dispose();
}
