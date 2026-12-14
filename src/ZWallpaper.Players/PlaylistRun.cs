using ZWallpaper.Core;

namespace ZWallpaper.Players;

/// <summary>Where a playlist is: the file showing (<see cref="Number"/> of <see cref="Count"/> this round) and since when.</summary>
public sealed record PlaylistPosition(string File, int Number, int Count, DateTime ShownSinceUtc);

/// <summary>
/// One playlist going round: its files (folders already expanded), the order they come in (shuffled
/// anew each round), which one is showing and since when. Not thread-safe: the engine locks it.
/// </summary>
internal sealed class PlaylistRun
{
    private List<string> _files;
    private int[] _order = [];
    private int _position;

    /// <param name="files">The playlist's files, folders expanded (<see cref="MediaFiles.Expand"/>).</param>
    /// <param name="resume">Carry on with this file, shown since then (after an app restart), if it's still in the list.</param>
    public PlaylistRun(Playlist playlist, List<string> files, DateTime now, (string File, DateTime Since)? resume = null)
    {
        Playlist = playlist;
        _files = files;
        int current = resume is { } r ? files.FindIndex(f => Same(f, r.File)) : -1;
        Arrange(current);
        ShownSince = current >= 0 && resume!.Value.Since <= now ? resume.Value.Since : now;
    }

    public Playlist Playlist { get; private set; }
    public IReadOnlyList<string> Files => _files;
    public int Count => _files.Count;

    /// <summary>The file to show now; null when the playlist found nothing to show.</summary>
    public string? Current => _files.Count == 0 ? null : _files[_order[_position]];

    /// <summary>1-based place of <see cref="Current"/> in this round's order.</summary>
    public int Number => _position + 1;

    public DateTime ShownSince { get; private set; }

    /// <summary>Files in a row that couldn't be shown; reset when one works.</summary>
    public int FailuresInARow { get; set; }

    public PlaylistPosition? Position => Current is { } file ? new PlaylistPosition(file, Number, Count, ShownSince) : null;

    /// <summary>Videos stop looping when the playlist moves on as each one ends.</summary>
    public bool LoopVideos => Playlist.ChangeSeconds != Playlist.WhenVideoEnds || _files.Count < 2;

    /// <summary>Time to move on (by the clock; the end of a video is reported separately).</summary>
    public bool IsDue(DateTime now)
    {
        if (_files.Count < 2)
            return false;
        TimeSpan? stay = Playlist.ChangeSeconds > 0 ? TimeSpan.FromSeconds(Playlist.ChangeSeconds)
            : MediaFiles.IsImage(Current) ? Playlist.PictureTimeWhenVideoEnds
            : null; // a video: when it ends
        return stay is { } s && now - ShownSince >= s;
    }

    /// <summary>
    /// New timing or shuffle for the same files. The current file stays; with shuffle switched, the rest
    /// of this round is put in the new order.
    /// </summary>
    public void Update(Playlist playlist)
    {
        bool reshuffle = playlist.Shuffle != Playlist.Shuffle;
        Playlist = playlist;
        if (reshuffle && _files.Count > 0)
            Arrange(_order[_position]);
    }

    /// <summary>
    /// Moves to the next file. After the last one, the folders are read again (<paramref name="reread"/>:
    /// files may have been added or deleted) and a new round starts, freshly shuffled.
    /// </summary>
    public void MoveNext(DateTime now, Func<List<string>>? reread = null)
    {
        ShownSince = now;
        if (_files.Count == 0)
            return;
        if (_position + 1 < _order.Length)
        {
            _position++;
            return;
        }

        var previous = Current;
        if (reread?.Invoke() is { Count: > 0 } files)
            _files = files;
        Arrange(-1);
        if (_files.Count > 1 && Same(Current, previous))
            (_order[0], _order[1]) = (_order[1], _order[0]); // a new round doesn't start with the one just shown
    }

    /// <summary>The play order: by name, or shuffled. <paramref name="current"/> (an index into the files, or -1) comes now.</summary>
    private void Arrange(int current)
    {
        int n = _files.Count;
        if (!Playlist.Shuffle)
        {
            _order = Enumerable.Range(0, n).ToArray();
            _position = Math.Max(current, 0);
            return;
        }
        var rest = Enumerable.Range(0, n).Where(i => i != current).ToArray();
        Random.Shared.Shuffle(rest);
        _order = current >= 0 ? [current, .. rest] : rest;
        _position = 0;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
