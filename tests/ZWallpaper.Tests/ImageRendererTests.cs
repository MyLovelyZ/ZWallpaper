using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZWallpaper.Core;
using ZWallpaper.Players;

namespace ZWallpaper.Tests;

/// <summary>Image wallpapers: the fit math, and real decoding + drawing checked pixel by pixel.</summary>
public sealed class ImageRendererTests : IDisposable
{
    private const uint Black = 0xFF000000, Red = 0xFFFF0000, Blue = 0xFF0000FF;
    private readonly string _folder = Directory.CreateTempSubdirectory("zwallpaper-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // ---- Where the image goes ---------------------------------------------------------------------------

    [Theory]
    [InlineData(FitMode.Fill, 0, -180, 1920, 1440)]     // wider screen: top and bottom cropped
    [InlineData(FitMode.Fit, 240, 0, 1440, 1080)]       // bars left and right
    [InlineData(FitMode.Stretch, 0, 0, 1920, 1080)]
    [InlineData(FitMode.Center, -1040, -960, 4000, 3000)] // bigger than the screen: cropped around the middle
    [InlineData(FitMode.Tile, 0, 0, 4000, 3000)]        // first tile
    public void Placement_for_a_4_by_3_photo_on_a_16_by_9_screen(FitMode fit, double x, double y, double w, double h) =>
        Assert.Equal(new Rect(x, y, w, h), ImageLayout.Place(4000, 3000, 1920, 1080, fit));

    [Fact]
    public void Small_image_is_centered_at_its_own_size() =>
        Assert.Equal(new Rect(560, 240, 800, 600), ImageLayout.Place(800, 600, 1920, 1080, FitMode.Center));

    [Theory]
    [InlineData(FitMode.Fill, 0.48)]
    [InlineData(FitMode.Fit, 0.36)]
    [InlineData(FitMode.Stretch, 0.48)]
    [InlineData(FitMode.Center, 1)]
    [InlineData(FitMode.Tile, 1)]
    public void Big_photos_are_decoded_only_as_big_as_the_screen_needs(FitMode fit, double scale) =>
        Assert.Equal(scale, ImageLayout.DecodeScale(4000, 3000, 1920, 1080, fit), precision: 3);

    [Fact]
    public void Small_images_are_never_decoded_bigger() =>
        Assert.Equal(1, ImageLayout.DecodeScale(800, 600, 1920, 1080, FitMode.Fill));

    // ---- Real drawing (a 20×10 picture: left half red, right half blue) -----------------------------------

    [Fact]
    public async Task Fit_adds_bars_with_crisp_edges()
    {
        using var image = await RenderAsync(RedBlue(20, 10), 40, 40, FitMode.Fit); // drawn 40×20 at y = 10

        AssertColor(Black, image.Bitmap.GetPixel(5, 9));
        AssertColor(Red, image.Bitmap.GetPixel(5, 10));
        AssertColor(Blue, image.Bitmap.GetPixel(35, 29));
        AssertColor(Black, image.Bitmap.GetPixel(35, 30));
    }

    [Fact]
    public async Task Fill_crops_the_sides()
    {
        using var image = await RenderAsync(RedBlue(20, 10), 20, 20, FitMode.Fill); // drawn 40×20 at x = -10

        AssertColor(Red, image.Bitmap.GetPixel(2, 10));
        AssertColor(Blue, image.Bitmap.GetPixel(17, 10));
        AssertColor(Red, image.Bitmap.GetPixel(2, 0)); // no bars
    }

    [Fact]
    public async Task Center_keeps_the_original_size()
    {
        using var image = await RenderAsync(RedBlue(20, 10), 40, 40, FitMode.Center); // at (10, 15)

        AssertColor(Black, image.Bitmap.GetPixel(9, 20));
        AssertColor(Red, image.Bitmap.GetPixel(10, 15));
        AssertColor(Blue, image.Bitmap.GetPixel(29, 24));
        AssertColor(Black, image.Bitmap.GetPixel(30, 20));
    }

    [Fact]
    public async Task Tile_repeats_from_the_top_left()
    {
        using var image = await RenderAsync(RedBlue(20, 10), 50, 25, FitMode.Tile);

        AssertColor(Red, image.Bitmap.GetPixel(5, 5));
        AssertColor(Blue, image.Bitmap.GetPixel(15, 5));
        AssertColor(Red, image.Bitmap.GetPixel(25, 5));  // second tile
        AssertColor(Blue, image.Bitmap.GetPixel(35, 15)); // second row
    }

    [Fact]
    public async Task Big_image_drawn_small_keeps_its_colors()
    {
        using var image = await RenderAsync(RedBlue(400, 200), 40, 20, FitMode.Fill);

        AssertColor(Red, image.Bitmap.GetPixel(5, 10));
        AssertColor(Blue, image.Bitmap.GetPixel(35, 10));
        Assert.Equal("400×200 · BMP", image.Summary);
    }

    [Fact]
    public async Task Phone_photos_are_turned_the_right_way_up()
    {
        // Stored landscape (red left, blue right) with EXIF "rotate 90° clockwise to view": shown portrait,
        // red on top.
        var path = Path.Combine(_folder, "phone.jpg");
        await Sta(() => SaveJpeg(path, RedBluePixels(64, 32), 64, 32, orientation: 6));

        using var image = await RenderAsync(path, 32, 64, FitMode.Stretch);

        Assert.Equal("32×64 · JPG", image.Summary);
        AssertColor(Red, image.Bitmap.GetPixel(16, 8), tolerance: 48);
        AssertColor(Blue, image.Bitmap.GetPixel(16, 56), tolerance: 48);
    }

    [Fact]
    public async Task A_file_that_is_not_an_image_gets_a_clear_error()
    {
        var path = Path.Combine(_folder, "fake.png");
        await File.WriteAllTextAsync(path, "not a picture");

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RenderAsync(path, 40, 40, FitMode.Fill));
        Assert.Contains("Windows can't read this kind of image", error.Message);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------

    private static async Task<RenderedImageScope> RenderAsync(string path, int width, int height, FitMode fit) =>
        new(await ImageRenderer.RenderAsync(path, width, height, fit));

    private sealed class RenderedImageScope(RenderedImage image) : IDisposable
    {
        public Desktop.GdiBitmap Bitmap => image.Bitmap;
        public string Summary => image.Summary;
        public void Dispose() => image.Bitmap.Dispose();
    }

    private static void AssertColor(uint expected, uint actual, int tolerance = 8)
    {
        for (int shift = 0; shift < 32; shift += 8)
        {
            int e = (int)(expected >> shift) & 0xFF, a = (int)(actual >> shift) & 0xFF;
            Assert.True(Math.Abs(e - a) <= tolerance, $"expected {expected:X8}, got {actual:X8}");
        }
    }

    /// <summary>Pixels (BGRA) of a picture whose left half is red and right half blue.</summary>
    private static byte[] RedBluePixels(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                bool left = x < width / 2;
                pixels[i] = left ? (byte)0 : (byte)255; // B
                pixels[i + 2] = left ? (byte)255 : (byte)0; // R
                pixels[i + 3] = 255;
            }
        return pixels;
    }

    /// <summary>The red/blue picture as a 24-bit BMP, written by hand (no encoder needed).</summary>
    private string RedBlue(int width, int height)
    {
        var path = Path.Combine(_folder, $"redblue-{width}x{height}.bmp");
        var pixels = RedBluePixels(width, height);
        int rowSize = (width * 3 + 3) & ~3;
        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)'B'); w.Write((byte)'M');
        w.Write(54 + rowSize * height); w.Write(0); w.Write(54);
        w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24);
        w.Write(0); w.Write(rowSize * height); w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
        for (int y = height - 1; y >= 0; y--) // bottom-up
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                w.Write(pixels[i]); w.Write(pixels[i + 1]); w.Write(pixels[i + 2]);
            }
            for (int pad = width * 3; pad < rowSize; pad++)
                w.Write((byte)0);
        }
        return path;
    }

    private static void SaveJpeg(string path, byte[] pixels, int width, int height, ushort orientation)
    {
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", orientation);
        var encoder = new JpegBitmapEncoder { QualityLevel = 100 };
        encoder.Frames.Add(BitmapFrame.Create(source, null, metadata, null));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static Task Sta(Action action)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
