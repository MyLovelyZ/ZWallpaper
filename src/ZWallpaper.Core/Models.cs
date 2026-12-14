using System.IO;
using System.Text.Json.Serialization;

namespace ZWallpaper.Core;

public enum FitMode
{
    /// <summary>Cover the whole screen, cropping the edges if the aspect ratio differs.</summary>
    Fill,
    /// <summary>Show the whole picture, with black bars if the aspect ratio differs.</summary>
    Fit,
    /// <summary>Stretch to the screen, distorting if the aspect ratio differs.</summary>
    Stretch,
    /// <summary>Original size in the middle of the screen: black around it, or cropped if bigger.</summary>
    Center,
    /// <summary>Repeat at original size from the top-left corner. Images only (videos use <see cref="Fill"/>).</summary>
    Tile,
}

/// <summary>How wallpapers are arranged when there are several displays.</summary>
public enum WallpaperLayout
{
    /// <summary>Each display has its own wallpaper (or none).</summary>
    PerDisplay,
    /// <summary>The same wallpaper on every display, fitted to each one separately.</summary>
    Duplicate,
    /// <summary>One wallpaper across all displays, as if they were one big screen.</summary>
    Span,
}

/// <summary>What to show: a video or an image. Value equality, so changes are easy to detect.</summary>
/// <param name="Speed">Playback speed: 1 = normal, 0.5 = half speed, 2 = double speed. Videos only.</param>
public sealed record WallpaperSettings(string Path, FitMode Fit = FitMode.Fill, bool Audio = false, int Volume = 50, double Speed = 1.0)
{
    /// <summary>A still image (drawn once), not a video (played by mpv).</summary>
    public bool IsImage => MediaFiles.IsImage(Path);

    /// <summary>
    /// Several videos and pictures shown one after another, or null for just <see cref="Path"/>.
    /// With a playlist, the engine decides which file is <see cref="Path"/> at any moment.
    /// </summary>
    public Playlist? Playlist { get; init; }

    /// <summary>Loop the video. Off when a playlist moves on as each video ends.</summary>
    public bool Loop { get; init; } = true;
}

/// <summary>
/// Videos and pictures shown one after another, in order or shuffled, starting over after the last one.
/// <see cref="Items"/> are files or folders; a folder stands for every video and picture in it (subfolders
/// included), read again each time the list comes round, so new files join in.
/// </summary>
/// <param name="ChangeSeconds">How long each one stays, or <see cref="WhenVideoEnds"/>.</param>
public sealed record Playlist(IReadOnlyList<string> Items, int ChangeSeconds = Playlist.DefaultChangeSeconds, bool Shuffle = false)
{
    /// <summary>Move on when the video has played once (pictures stay for <see cref="PictureTimeWhenVideoEnds"/>).</summary>
    public const int WhenVideoEnds = 0;
    public const int DefaultChangeSeconds = 600;

    /// <summary>A picture has no end: in <see cref="WhenVideoEnds"/> mode it stays this long.</summary>
    public static readonly TimeSpan PictureTimeWhenVideoEnds = TimeSpan.FromMinutes(1);

    public bool SameItems(Playlist other) => Items.SequenceEqual(other.Items, StringComparer.OrdinalIgnoreCase);

    public bool Equals(Playlist? other) =>
        other is not null && ChangeSeconds == other.ChangeSeconds && Shuffle == other.Shuffle && SameItems(other);

    public override int GetHashCode() => HashCode.Combine(Items.Count, ChangeSeconds, Shuffle);
}

/// <summary>
/// Background music: songs and folders of songs, played one after another and started over at the end.
/// A song always plays to its end before the next one starts.
/// </summary>
public sealed record MusicSettings(IReadOnlyList<string> Items, bool Shuffle = false, int Volume = 50)
{
    public bool SameItems(MusicSettings other) => Items.SequenceEqual(other.Items, StringComparer.OrdinalIgnoreCase);

    public bool Equals(MusicSettings? other) =>
        other is not null && Shuffle == other.Shuffle && Volume == other.Volume && SameItems(other);

    public override int GetHashCode() => HashCode.Combine(Items.Count, Shuffle, Volume);
}

/// <summary>Which files can be wallpapers or music, by extension.</summary>
public static class MediaFiles
{
    /// <summary>Played by mpv. GIFs count as videos: they're usually animated.</summary>
    public static readonly IReadOnlyList<string> VideoExtensions =
        [".mp4", ".webm", ".mkv", ".mov", ".avi", ".wmv", ".m4v", ".gif", ".mpg", ".mpeg", ".ts", ".flv"];

    /// <summary>Decoded by Windows (WIC). HEIC and AVIF need Microsoft's free/paid codec extensions.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions =
        [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".webp", ".tif", ".tiff", ".jxr", ".heic", ".heif", ".avif"];

    /// <summary>Music, played by mpv without a window.</summary>
    public static readonly IReadOnlyList<string> AudioExtensions =
        [".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".oga", ".opus", ".wma", ".aif", ".aiff"];

    /// <summary>More files than this in a playlist's folders are ignored (someone picked a whole drive).</summary>
    public const int MaxFilesPerPlaylist = 5000;

    public static bool IsImage(string? path) => HasExtension(path, ImageExtensions);

    public static bool IsVideo(string? path) => HasExtension(path, VideoExtensions);

    public static bool IsAudio(string? path) => HasExtension(path, AudioExtensions);

    /// <summary>Can be a wallpaper.</summary>
    public static bool IsSupported(string? path) => IsImage(path) || IsVideo(path);

    /// <summary>
    /// Turns a playlist's files and folders into files: each folder becomes the files in it and its
    /// subfolders that <paramref name="include"/> accepts, in natural name order ("2" before "10").
    /// Everything else is kept as it is, even if it's missing: playing it reports the problem.
    /// </summary>
    public static List<string> Expand(IEnumerable<string> items, Func<string, bool> include, int max = MaxFilesPerPlaylist)
    {
        var files = new List<string>();
        foreach (var item in items)
        {
            if (files.Count >= max)
                break;
            if (!Directory.Exists(item))
            {
                files.Add(item);
                continue;
            }
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                };
                files.AddRange(Directory.EnumerateFiles(item, "*", options).Where(include)
                    .Take(max * 2).Order(NaturalComparer.Instance).Take(max - files.Count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that went away or can't be read adds nothing.
            }
        }
        return files;
    }

    private static bool HasExtension(string? path, IReadOnlyList<string> extensions)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        var ext = System.IO.Path.GetExtension(path);
        return extensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Compares names the way Explorer sorts them: "Track 2" before "Track 10", case ignored.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
            return x is null ? (y is null ? 0 : -1) : 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                int c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
                if (c != 0)
                    return c;
                continue;
            }
            int d = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
            if (d != 0)
                return d;
            i++;
            j++;
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}

/// <summary>Saved configuration of one wallpaper: a display's own, or the one shared by all displays.</summary>
public sealed class MonitorSettings
{
    /// <summary>The video or image (the first one of a playlist). Stored as "videoPath" because that's what older versions wrote.</summary>
    [JsonPropertyName("videoPath")]
    public string? FilePath { get; set; }

    /// <summary>A playlist's files and folders; null when there's just <see cref="FilePath"/>.</summary>
    public List<string>? Items { get; set; }

    /// <summary>Playlist: seconds each file stays, or <see cref="Playlist.WhenVideoEnds"/>.</summary>
    public int ChangeSeconds { get; set; } = Playlist.DefaultChangeSeconds;
    public bool Shuffle { get; set; }

    /// <summary>Playlist: the file on screen when the app last saved, and since when, to carry on from there.</summary>
    public string? NowShowing { get; set; }
    public DateTime? ShownSince { get; set; }

    public FitMode Fit { get; set; } = FitMode.Fill;
    public bool Audio { get; set; }
    public int Volume { get; set; } = 50;
    public double Speed { get; set; } = 1.0;

    /// <summary>Was playing when the app last saved; restored at startup.</summary>
    public bool Active { get; set; }

    /// <summary>Every file and folder chosen, in order.</summary>
    public IReadOnlyList<string> GetItems() =>
        Items is { Count: > 0 } items ? items : FilePath is null ? [] : [FilePath];

    public WallpaperSettings? ToWallpaperSettings()
    {
        var items = GetItems();
        if (items.Count == 0)
            return null;
        var settings = new WallpaperSettings(items[0], Fit, Audio, Volume, Speed);
        return Items is { Count: > 0 } ? settings with { Playlist = new Playlist(items.ToList(), ChangeSeconds, Shuffle) } : settings;
    }
}

/// <summary>Saved background music.</summary>
public sealed class MusicChoice
{
    public List<string> Items { get; set; } = [];
    public bool Shuffle { get; set; }
    public int Volume { get; set; } = 50;

    /// <summary>Was playing when the app last saved; restored at startup.</summary>
    public bool Active { get; set; }

    /// <summary>The song playing when the app last saved, to carry on from there.</summary>
    public string? NowPlaying { get; set; }

    public MusicSettings? ToMusicSettings() =>
        Items.Count == 0 ? null : new MusicSettings(Items.ToList(), Shuffle, Math.Clamp(Volume, 0, 100));
}

/// <summary>An app ZWallpaper sleeps for while it's open (see <c>WallpaperEngine.SleepingFor</c>).</summary>
public sealed class SleepApp
{
    /// <summary>The program file name, like "blender.exe": any running copy of it counts, wherever it's installed.</summary>
    public string Program { get; set; } = "";

    /// <summary>The name people know it by, like "Blender".</summary>
    public string Name { get; set; } = "";

    /// <summary>Where it was found, for its icon.</summary>
    public string? Path { get; set; }
}

public sealed class AppSettings
{
    /// <summary>Keyed by <c>MonitorInfo.Id</c> (stable per physical monitor). Used in the <see cref="WallpaperLayout.PerDisplay"/> layout.</summary>
    public Dictionary<string, MonitorSettings> Monitors { get; set; } = new();

    /// <summary>One wallpaper per display, the same on all, or one across all.</summary>
    public WallpaperLayout Layout { get; set; } = WallpaperLayout.PerDisplay;

    /// <summary>The wallpaper of the <see cref="WallpaperLayout.Duplicate"/> and <see cref="WallpaperLayout.Span"/> layouts.</summary>
    public MonitorSettings AllDisplays { get; set; } = new();

    /// <summary>Background music, played whatever the wallpapers are.</summary>
    public MusicChoice Music { get; set; } = new();

    public string? LastFolder { get; set; }

    /// <summary>Pause a display's wallpaper while a fullscreen app (game, video…) covers it.</summary>
    public bool PauseWhenFullscreen { get; set; } = true;

    /// <summary>Pause a display's wallpaper while an app is maximized on it (the wallpaper is hidden anyway).</summary>
    public bool PauseWhenMaximized { get; set; } = true;

    /// <summary>Pause all wallpapers while the PC runs on battery (they show a still frame).</summary>
    public bool PauseOnBattery { get; set; } = true;

    /// <summary>Pause all wallpapers while Windows' Energy Saver (Battery Saver) is on.</summary>
    public bool PauseInEnergySaver { get; set; } = true;

    /// <summary>Apps that should have the whole PC: while one of them is open, ZWallpaper sleeps.</summary>
    public List<SleepApp> SleepApps { get; set; } = [];

    /// <summary>Look for a new version on GitHub at startup and twice a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    public MonitorSettings For(string monitorId)
    {
        if (!Monitors.TryGetValue(monitorId, out var s))
            Monitors[monitorId] = s = new MonitorSettings();
        return s;
    }
}
