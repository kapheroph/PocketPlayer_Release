using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using Box = System.Windows.Rect;

namespace PocketPlayer;

internal static class SpanFaceDetector
{
    internal static Box[][] Detect(BitmapSource[] frames, string model, float scoreThreshold, CancellationToken token,
        Action<int, Mat, Mat, int> onDetection = null)
    {
        double scale = Math.Min(1, 640.0 / Math.Max(frames[0].PixelWidth, frames[0].PixelHeight));
        var first = scale < 1
            ? new TransformedBitmap(frames[0], new ScaleTransform(scale, scale))
            : frames[0];
        int width = first.PixelWidth;
        int height = first.PixelHeight;
        int stride = width * 3;
        var pixels = new byte[stride * height];
        using var image = new Mat(height, width, MatType.CV_8UC3);
        using var detector = FaceDetectorYN.Create(model, "", new Size(width, height), scoreThreshold);
        var results = new Box[frames.Length][];

        for (int index = 0; index < frames.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            BitmapSource frame = frames[index];
            if (frame.PixelWidth != width || frame.PixelHeight != height)
                frame = new TransformedBitmap(frame,
                    new ScaleTransform((double)width / frame.PixelWidth, (double)height / frame.PixelHeight));
            if (frame.Format != PixelFormats.Bgr24)
                frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);

            frame.CopyPixels(pixels, stride, 0);
            Marshal.Copy(pixels, 0, image.Data, pixels.Length);
            using var detections = new Mat();
            detector.Detect(image, detections);

            int count = detections.Rows;
            var boxes = new List<Box>(count);
            for (int row = 0; row < count; row++)
            {
                double x = detections.At<float>(row, 0);
                double y = detections.At<float>(row, 1);
                double right = Math.Min(width, x + detections.At<float>(row, 2));
                double bottom = Math.Min(height, y + detections.At<float>(row, 3));
                x = Math.Max(0, x);
                y = Math.Max(0, y);
                if (right <= x || bottom <= y)
                    continue;

                boxes.Add(new Box(x / width, y / height, (right - x) / width, (bottom - y) / height));
                onDetection?.Invoke(index, image, detections, row);
            }
            results[index] = boxes.ToArray();
        }

        return results;
    }
}
