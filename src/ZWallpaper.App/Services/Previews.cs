using System.IO;
using ZWallpaper.Core;
using ZWallpaper.Players;

namespace ZWallpaper.App.Services;

/// <summary>
/// Thumbnails for the displays map: each file is done once (again if it changes on disk), and only the
/// last few are kept. Used from the UI thread only.
/// </summary>
public sealed class Previews
{
    private const int Keep = 12;
    private readonly Dictionary<string, Task<Thumbnail?>> _made = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();

    public Task<Thumbnail?> GetAsync(string path)
    {
        var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";
        if (_made.TryGetValue(key, out var made))
            return made;
        made = Thumbnails.CreateAsync(path, Log.Info);
        _made[key] = made;
        _order.Enqueue(key);
        while (_order.Count > Keep)
            _made.Remove(_order.Dequeue());
        return made;
    }

    /// <summary>Lets the thumbnails go (the window closed).</summary>
    public void Clear()
    {
        _made.Clear();
        _order.Clear();
    }
}
