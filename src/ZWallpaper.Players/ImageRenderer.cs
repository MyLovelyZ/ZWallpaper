using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZWallpaper.Core;
using ZWallpaper.Desktop;

namespace ZWallpaper.Players;

/// <summary>Where an image goes on the screen for each <see cref="FitMode"/>, in pixels.</summary>
public static class ImageLayout
{
    /// <summary>
    /// The rectangle the whole image is drawn into on a <paramref name="screenWidth"/>×<paramref name="screenHeight"/>
    /// screen, on whole pixels. It can reach past the screen's edges (those parts are cropped).
    /// For <see cref="FitMode.Tile"/> it is the first tile, in the top-left corner.
    /// </summary>
    public static Rect Place(int imageWidth, int imageHeight, int screenWidth, int screenHeight, FitMode fit)
    {
        switch (fit)
        {
            case FitMode.Stretch:
                return new Rect(0, 0, screenWidth, screenHeight);
            case FitMode.Tile:
                return new Rect(0, 0, imageWidth, imageHeight);
            case FitMode.Center:
                return new Rect((screenWidth - imageWidth) / 2, (screenHeight - imageHeight) / 2, imageWidth, imageHeight);
            default:
                double sx = (double)screenWidth / imageWidth, sy = (double)screenHeight / imageHeight;
                double scale = fit == FitMode.Fit ? Math.Min(sx, sy) : Math.Max(sx, sy);
                double w = imageWidth * scale, h = imageHeight * scale;
                double x = (screenWidth - w) / 2, y = (screenHeight - h) / 2;
                // Round the edges, not the size: crisp borders, and Fill still covers every pixel.
                double left = Math.Round(x), top = Math.Round(y);
                return new Rect(left, top, Math.Round(x + w) - left, Math.Round(y + h) - top);
        }
    }

    /// <summary>
    /// How far the decoder may shrink the image (at most 1): the screen never shows more pixels than this.
    /// Decoding a 24-megapixel photo straight to screen size takes a fraction of the memory and time.
    /// </summary>
    public static double DecodeScale(int imageWidth, int imageHeight, int screenWidth, int screenHeight, FitMode fit)
    {
        if (fit is FitMode.Center or FitMode.Tile)
            return 1; // shown at original size
        var place = Place(imageWidth, imageHeight, screenWidth, screenHeight, fit);
        // Stretch can scale the two directions differently: keep enough pixels for the larger one.
        return Math.Min(1, Math.Max(place.Width / imageWidth, place.Height / imageHeight));
    }
}

/// <summary>A still image drawn at screen size, ready for <see cref="WallpaperWindow.SetPicture"/>.</summary>
/// <param name="Summary">For the status line, e.g. "3840×2160 · JPG".</param>
internal sealed record RenderedImage(GdiBitmap Bitmap, string Summary);

/// <summary>
/// Decodes an image with Windows' own codecs (WIC, through WPF) and draws it once, with the chosen fit,
/// onto a screen-sized bitmap. Runs on a short-lived thread of its own: a big photo takes a moment to
/// decode, and the desktop thread must never stall.
/// </summary>
internal static class ImageRenderer
{
    public static Task<RenderedImage> RenderAsync(string path, int width, int height, FitMode fit)
    {
        var done = new TaskCompletionSource<RenderedImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            RenderedImage? result = null;
            Exception? error = null;
            try { result = Render(path, width, height, fit); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); } // WPF made one for this thread

            // The decoded photo and the drawing surface are large unmanaged buffers that finalizers free:
            // give them back now rather than whenever the GC next runs.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            if (error is null)
                done.SetResult(result!);
            else
                done.SetException(error);
        })
        { IsBackground = true, Name = "ZWallpaper.Image" };
        thread.SetApartmentState(ApartmentState.STA); // WPF imaging wants STA
        thread.Start();
        return done.Task;
    }

    private static RenderedImage Render(string path, int width, int height, FitMode fit)
    {
        BitmapSource image;
        int shownWidth, shownHeight;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            try
            {
                // Read only the size and rotation first, to decide how big to decode it.
                var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                int orientation = OrientationOf(frame);
                bool sideways = orientation >= 5; // turned by 90° or 270°
                shownWidth = sideways ? frame.PixelHeight : frame.PixelWidth;
                shownHeight = sideways ? frame.PixelWidth : frame.PixelHeight;
                double scale = ImageLayout.DecodeScale(shownWidth, shownHeight, width, height, fit);

                file.Position = 0;
                var decoded = new BitmapImage();
                decoded.BeginInit();
                decoded.StreamSource = file;
                decoded.CacheOption = BitmapCacheOption.OnLoad; // decode now, before the file closes
                if (scale < 1)
                    decoded.DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(frame.PixelWidth * scale));
                decoded.EndInit();
                decoded.Freeze();
                image = Orient(decoded, orientation);
            }
            catch (NotSupportedException ex)
            {
                var hint = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".heic" or ".heif" => " Install \"HEIF Image Extensions\" from the Microsoft Store.",
                    ".avif" => " Install \"AV1 Video Extension\" from the Microsoft Store.",
                    ".webp" => " Install \"Webp Image Extensions\" from the Microsoft Store.",
                    _ => "",
                };
                throw new InvalidDataException("Windows can't read this kind of image." + hint, ex);
            }
            catch (Exception ex) when (ex is FileFormatException or COMException or ArgumentException or OverflowException)
            {
                throw new InvalidDataException("The image file is damaged, or isn't really an image.", ex);
            }
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        var place = ImageLayout.Place(shownWidth, shownHeight, width, height, fit);
        using (var dc = visual.RenderOpen())
        {
            var screen = new Rect(0, 0, width, height);
            dc.DrawRectangle(Brushes.Black, null, screen);
            if (fit == FitMode.Tile)
            {
                var tiles = new ImageBrush(image)
                {
                    TileMode = TileMode.Tile,
                    Stretch = Stretch.Fill,
                    ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = place,
                };
                dc.DrawRectangle(tiles, null, screen);
            }
            else
            {
                dc.DrawImage(image, place);
            }
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var bitmap = GdiBitmap.Create(width, height);
        try
        {
            target.CopyPixels(new Int32Rect(0, 0, width, height), bitmap.Bits, bitmap.Stride * height, bitmap.Stride);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }

        var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        return new RenderedImage(bitmap, $"{shownWidth}×{shownHeight} · {format}");
    }

    /// <summary>The EXIF orientation (1-8) phones and cameras store instead of rotating the pixels; 1 if none.</summary>
    internal static int OrientationOf(BitmapFrame frame)
    {
        try
        {
            return frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o && o is >= 1 and <= 8
                ? o
                : 1;
        }
        catch
        {
            return 1; // formats without EXIF metadata throw here
        }
    }

    /// <summary>Turns the pixels the way the EXIF orientation says the picture should be shown.</summary>
    internal static BitmapSource Orient(BitmapSource source, int orientation)
    {
        Transform? turn = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } },
            8 => new RotateTransform(270),
            _ => null,
        };
        if (turn is null)
            return source;
        var turned = new TransformedBitmap(source, turn);
        turned.Freeze();
        return turned;
    }
}
