using System;
using System.IO;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace PocketPlayer;

internal sealed class FaceEmbeddingModel(string path) : IDisposable
{
    private static readonly Point2d[] Template =
    [
        new(38.2946, 51.6963), new(73.5318, 51.5014), new(56.0252, 71.7366),
        new(41.5493, 92.3655), new(70.7299, 92.2041)
    ];
    private readonly Net network = CvDnn.ReadNetFromOnnx(path);

    internal (float[] Feature, BitmapSource Thumbnail) Read(Mat image, Mat landmarks, int row, Func<float[], bool> include = null)
    {
        Span<Point2d> points = stackalloc Point2d[5];
        double x = 0, y = 0, u = 0, v = 0;
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new Point2d(landmarks.At<float>(row, 4 + i * 2), landmarks.At<float>(row, 5 + i * 2));
            x += points[i].X / points.Length;
            y += points[i].Y / points.Length;
            u += Template[i].X / points.Length;
            v += Template[i].Y / points.Length;
        }

        // Fit a similarity transform between the five YuNet landmarks and SFace's template.
        double a = 0, b = 0, variance = 0;
        for (int i = 0; i < points.Length; i++)
        {
            double dx = points[i].X - x, dy = points[i].Y - y;
            double du = Template[i].X - u, dv = Template[i].Y - v;
            a += dx * du + dy * dv;
            b += dx * dv - dy * du;
            variance += dx * dx + dy * dy;
        }

        if (!double.IsFinite(variance) || variance <= 0)
            return default;
        a /= variance;
        b /= variance;

        using var transform = new Mat(2, 3, MatType.CV_64FC1);
        transform.Set(0, 0, a);
        transform.Set(0, 1, -b);
        transform.Set(0, 2, u - a * x + b * y);
        transform.Set(1, 0, b);
        transform.Set(1, 1, a);
        transform.Set(1, 2, v - b * x - a * y);
        var size = new Size(112, 112);
        using var aligned = new Mat();
        Cv2.WarpAffine(image, aligned, transform, size);
        using var blob = CvDnn.BlobFromImage(aligned, 1, size, Scalar.All(0), swapRB: true);
        network.SetInput(blob);
        using var output = network.Forward();
        using var vector = output.Reshape(1, 1);
        double norm = Cv2.Norm(vector);
        if (!double.IsFinite(norm) || norm <= 0)
            return default;

        float[] feature = new float[vector.Cols];
        for (int i = 0; i < feature.Length; i++)
            feature[i] = (float)(vector.At<float>(0, i) / norm);

        if (include != null && !include(feature))
            return default;

        Cv2.ImEncode(".png", aligned, out byte[] png);
        using var stream = new MemoryStream(png);
        var thumbnail = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        thumbnail.Freeze();
        return (feature, thumbnail);
    }

    internal static double Similarity(float[] left, float[] right)
    {
        double score = 0;
        for (int i = 0; i < left.Length; i++)
            score += left[i] * right[i];
        return Math.Clamp(score, -1, 1);
    }

    public void Dispose() => network.Dispose();
}
