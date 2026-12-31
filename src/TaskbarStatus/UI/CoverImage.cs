using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace TaskbarStatus.UI;

/// <summary>Album art as a square: black bars baked into the picture are cut off, then the middle is kept.</summary>
internal static class CoverImage
{
    private const int Side = 96;        // decoded size, enough for the 36 px box at 250 % scaling
    private const int BlackLevel = 24;  // JPEG bars are not exactly 0

    public static async Task<WriteableBitmap> LoadSquareAsync(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
        int width = (int)decoder.PixelWidth, height = (int)decoder.PixelHeight;
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = data.DetachPixelData();

        bool Black(int x, int y)
        {
            int i = (y * width + x) * 4;
            return pixels[i] < BlackLevel && pixels[i + 1] < BlackLevel && pixels[i + 2] < BlackLevel;
        }
        int barY = Bar(height, y => Enumerable.Range(0, width).All(x => Black(x, y)));
        int barX = Bar(width, x => Enumerable.Range(barY, height - 2 * barY).All(y => Black(x, y)));

        int crop = Math.Min(width - 2 * barX, height - 2 * barY);
        double scale = Math.Min(1.0, (double)Side / crop);
        uint side = (uint)Math.Max(1, (int)(crop * scale));
        var transform = new BitmapTransform
        {
            InterpolationMode = BitmapInterpolationMode.Fant,
            ScaledWidth = (uint)Math.Max(side, Math.Round(width * scale)),
            ScaledHeight = (uint)Math.Max(side, Math.Round(height * scale)),
        };
        // Bounds are measured in the scaled picture
        transform.Bounds = new BitmapBounds
        {
            X = (transform.ScaledWidth - side) / 2, Y = (transform.ScaledHeight - side) / 2, Width = side, Height = side,
        };
        var cropped = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        // WriteableBitmap keeps its own copy of the pixels, so nothing has to outlive this method
        var image = new WriteableBitmap((int)side, (int)side);
        cropped.DetachPixelData().CopyTo(image.PixelBuffer);
        return image;
    }

    /// <summary>
    /// Width of the black bar found on both sides, so art that is dark on one side only is not cut.
    /// A run of a quarter or more is a dark picture, not a bar.
    /// </summary>
    private static int Bar(int length, Func<int, bool> isBlack)
    {
        int limit = length / 4, bar = 0;
        while (bar < limit && isBlack(bar) && isBlack(length - 1 - bar)) bar++;
        return bar < limit ? bar : 0;
    }
}
