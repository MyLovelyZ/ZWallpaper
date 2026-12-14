using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZWallpaper.Core;
using ZWallpaper.Mpv;

namespace ZWallpaper.Players;

/// <summary>A small picture of a wallpaper file, for previews.</summary>
/// <param name="Image">At most <see cref="Thumbnails.MaxSize"/> pixels on its longer side. Frozen.</param>
/// <param name="Width">The full width of the picture or video (as shown, so after EXIF rotation).</param>
/// <param name="Height">The full height.</param>
public sealed record Thumbnail(BitmapSource Image, int Width, int Height);

/// <summary>
/// Thumbnails of pictures (decoded small by Windows' own codecs, EXIF rotation applied) and videos
/// (one frame grabbed by mpv, so every format a video wallpaper plays works here too).
/// </summary>
public static class Thumbnails
{
    public const int MaxSize = 640;
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The thumbnail, or null if the file can't be read (the reason goes to <paramref name="log"/>).</summary>
    public static Task<Thumbnail?> CreateAsync(string path, Action<string>? log = null) =>
        Task.Run(async () =>
        {
            try
            {
                return MediaFiles.IsImage(path)
                    ? await OnOwnThread(() => FromPicture(path)).ConfigureAwait(false)
                    : await FromVideoAsync(path, log).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log?.Invoke($"No preview for {path}: {ex.Message}");
                return null;
            }
        });

    private static Thumbnail FromPicture(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int orientation = ImageRenderer.OrientationOf(frame);
        bool sideways = orientation >= 5;

        file.Position = 0;
        var decoded = new BitmapImage();
        decoded.BeginInit();
        decoded.StreamSource = file;
        decoded.CacheOption = BitmapCacheOption.OnLoad;
        double scale = (double)MaxSize / Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (scale < 1)
            decoded.DecodePixelWidth = Math.Max(1, (int)Math.Round(frame.PixelWidth * scale));
        decoded.EndInit();
        decoded.Freeze();
        return new Thumbnail(ImageRenderer.Orient(decoded, orientation),
            sideways ? frame.PixelHeight : frame.PixelWidth, sideways ? frame.PixelWidth : frame.PixelHeight);
    }

    /// <summary>mpv plays the video for one frame and writes it as a JPEG into a folder of its own.</summary>
    private static async Task<Thumbnail?> FromVideoAsync(string path, Action<string>? log)
    {
        VideoWallpaper.EnsureLocalFile(path);
        var folder = Path.Combine(Path.GetTempPath(), "ZWallpaper", "frames", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var options = new Dictionary<string, string>
            {
                ["vo"] = "image",
                ["vo-image-format"] = "jpg",
                ["vo-image-jpeg-quality"] = "92",
                ["vo-image-outdir"] = folder,
                ["frames"] = "1",
                ["start"] = "10%",   // past a fade in from black
                ["hr-seek"] = "no",  // from the keyframe before it: one frame to decode, not hundreds
                ["aid"] = "no",
                ["sid"] = "no",
                ["hwdec"] = "no",    // for one frame, setting up the GPU decoder costs more than it saves
                ["loop-file"] = "no",
                ["keep-open"] = "no",
            };
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new MpvPlayer(IntPtr.Zero, options, log, logLevel: "error");
            try
            {
                player.FileEnded += () => ended.TrySetResult();
                player.Load(path);
                await Task.WhenAny(ended.Task, Task.Delay(FrameTimeout)).ConfigureAwait(false);
            }
            finally
            {
                player.Dispose(); // also finishes writing the frame
            }

            var frame = Directory.EnumerateFiles(folder).FirstOrDefault();
            if (frame is null)
            {
                log?.Invoke($"No preview for {path}: mpv wrote no frame");
                return null;
            }
            return await OnOwnThread(() => FromPicture(frame)).ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>WPF imaging on a short-lived STA thread of its own, whose dispatcher is shut down after.</summary>
    private static Task<T> OnOwnThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
            finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        })
        { IsBackground = true, Name = "ZWallpaper.Thumbnail" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
