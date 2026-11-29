using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

internal static class FrameImage
{
    internal static BitmapSource Crop(BitmapSource image, Rect region)
    {
        int left = Math.Clamp((int)Math.Floor(region.Left * image.PixelWidth), 0, image.PixelWidth - 1);
        int top = Math.Clamp((int)Math.Floor(region.Top * image.PixelHeight), 0, image.PixelHeight - 1);
        int right = Math.Clamp((int)Math.Ceiling(region.Right * image.PixelWidth), left + 1, image.PixelWidth);
        int bottom = Math.Clamp((int)Math.Ceiling(region.Bottom * image.PixelHeight), top + 1, image.PixelHeight);
        if (left == 0 && top == 0 && right == image.PixelWidth && bottom == image.PixelHeight)
            return image;

        var cropped = new CroppedBitmap(image, new Int32Rect(left, top, right - left, bottom - top));
        cropped.Freeze();
        return cropped;
    }

    internal static void WritePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        encoder.Save(output);
    }
}
