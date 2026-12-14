using System.IO;
using System.Windows.Input;
using ZWallpaper.App.Services;
using ZWallpaper.Core;
using ZWallpaper.Players;

namespace ZWallpaper.App.ViewModels;

/// <summary>
/// The Music card: songs and folders of songs playing in the background, one after another, round
/// again at the end. The list takes effect on Play; shuffle and volume apply right away.
/// </summary>
public sealed class MusicViewModel : ObservableObject
{
    private readonly WallpaperEngine _engine;
    private readonly MusicChoice _saved;
    private readonly Action _save;
    private bool _shuffle;
    private int _volume;
    private MusicState _state = new(WallpaperStatus.Stopped, null);

    /// <param name="save">Saves the settings soon (debounced).</param>
    public MusicViewModel(WallpaperEngine engine, MusicChoice saved, IFileDialogs dialogs, Action save)
    {
        _engine = engine;
        _saved = saved;
        _save = save;
        _shuffle = saved.Shuffle;
        _volume = Math.Clamp(saved.Volume, 0, 100);
        Songs = new PlaylistEditor(PlaylistKind.Music, dialogs, () => "for the music");
        Songs.Set(saved.Items);
        Songs.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSongs));
            OnPropertyChanged(nameof(StatusText));
            CommandManager.InvalidateRequerySuggested();
            Save();
        };
        PlayCommand = new RelayCommand(PlayAsync, () => HasSongs);
        StopCommand = new RelayCommand(StopAsync, () => IsOn || Status == WallpaperStatus.Error);
        NextCommand = new RelayCommand(_engine.NextSong, () => IsOn && _state.Count > 0);
    }

    public PlaylistEditor Songs { get; }
    public bool HasSongs => !Songs.IsEmpty;

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (SetProperty(ref _shuffle, value))
                OnLiveChanged();
        }
    }

    public int Volume
    {
        get => _volume;
        set
        {
            if (SetProperty(ref _volume, Math.Clamp(value, 0, 100)))
                OnLiveChanged();
        }
    }

    public RelayCommand PlayCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand NextCommand { get; }

    // ---- Status -------------------------------------------------------------------------------------
    public WallpaperStatus Status => _state.Status;
    public bool IsOn => _state.Status is WallpaperStatus.Playing or WallpaperStatus.Paused or WallpaperStatus.Starting;

    public string StatusText
    {
        get
        {
            var song = _state.Song is { } path
                ? Path.GetFileNameWithoutExtension(path) + (_state.Count > 1 ? $"  ({_state.Number} of {_state.Count})" : "")
                : null;
            return _state.Status switch
            {
                WallpaperStatus.Playing => song is null ? "Playing" : $"Playing  ·  {song}",
                WallpaperStatus.Paused => (_state.Detail is { } why ? $"Paused  ·  {why}" : "Paused") + (song is null ? "" : $"\n{song}"),
                WallpaperStatus.Starting => "Starting…",
                WallpaperStatus.Error => _state.Detail ?? "Something went wrong",
                _ => HasSongs
                    ? "Not playing. Click Play to start."
                    : "Songs play one after another and start over at the end. A song always plays to its end before the next one.",
            };
        }
    }

    /// <summary>From the engine (on the UI thread).</summary>
    public void SetState(MusicState state)
    {
        _state = state;
        if (state.Song is { } song && !string.Equals(_saved.NowPlaying, song, StringComparison.OrdinalIgnoreCase))
        {
            _saved.NowPlaying = song;
            _save();
        }
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(StatusText));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- Commands ----------------------------------------------------------------------------------
    private async Task PlayAsync()
    {
        _saved.Items = Songs.Paths.ToList();
        _saved.Active = true;
        Save();
        if (_saved.ToMusicSettings() is { } music)
            await _engine.SetMusicAsync(music, startWith: _engine.IsMusicOn ? null : _saved.NowPlaying);
    }

    private async Task StopAsync()
    {
        _saved.Active = false;
        Save();
        await _engine.SetMusicAsync(null);
    }

    /// <summary>At startup: plays again if it was playing, from the song it was on.</summary>
    public Task RestoreAsync() =>
        _saved.Active && _saved.ToMusicSettings() is { } music
            ? _engine.SetMusicAsync(music, startWith: _saved.NowPlaying)
            : Task.CompletedTask;

    /// <summary>"Stop all": off, and stays off at the next start.</summary>
    public void MarkStopped()
    {
        _saved.Active = false;
        Save();
    }

    private void OnLiveChanged()
    {
        Save();
        // The songs playing now, with the new shuffle and volume (a changed list waits for Play).
        if (_saved.Active && _engine.IsMusicOn && _saved.Items.Count > 0)
            _ = _engine.SetMusicAsync(new MusicSettings(_saved.Items.ToList(), _shuffle, _volume));
    }

    /// <summary>
    /// Shuffle and volume are saved right away. While the music is on, the saved list is the one playing;
    /// otherwise it's the one shown.
    /// </summary>
    private void Save()
    {
        _saved.Shuffle = _shuffle;
        _saved.Volume = _volume;
        if (!_saved.Active || !_engine.IsMusicOn)
            _saved.Items = Songs.Paths.ToList();
        _save();
    }
}
