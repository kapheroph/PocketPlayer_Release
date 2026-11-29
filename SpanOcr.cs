using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

internal static class SpanOcr
{
    internal sealed record Reading(TimeSpan Position, BitmapSource Crop, string Text, double Confidence)
    {
        public string Timestamp => FormattableString.Invariant(
            $"{(long)Position.TotalHours:00}:{Position.Minutes:00}:{Position.Seconds:00}.{Position.Milliseconds:000}");
    }

    public static string FindEngine()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] directories =
        [
            Path.Combine(AppContext.BaseDirectory, "ocr"), AppContext.BaseDirectory,
            Path.Combine(programFiles, "Tesseract-OCR"),
            ..(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        ];
        return directories.Select(directory => directory.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, "tesseract.exe"))
            .FirstOrDefault(File.Exists);
    }

    public static async Task<BitmapSource> PreviewAsync(string source, long position, long end, CancellationToken token)
    {
        string path = TemporaryPng();
        try
        {
            await Ffmpeg.SavePngFrameAsync(source, TimeSpan.FromMilliseconds(position), path, token,
                "scale=w='min(iw,1400)':h=-1:flags=lanczos", endBeforeMs: end).ConfigureAwait(false);
            return LoadImage(path);
        }
        finally
        {
            DeleteTemporaryImage(path);
        }
    }

    public static async Task<Reading[]> ScanAsync(string engine, string source, long start, long end, Rect region,
        string language, IProgress<(int Current, int Total)> progress, CancellationToken token)
    {
        const int maximumSamples = 8;
        long duration = end - start;
        int count = (int)Math.Clamp(Math.Ceiling(duration / 350.0), 1, maximumSamples);
        string cropX = FormattableString.Invariant($"floor(iw*{region.X:0.########})");
        string cropY = FormattableString.Invariant($"floor(ih*{region.Y:0.########})");
        string width = FormattableString.Invariant($"max(1,ceil(iw*{region.Right:0.########})-{cropX})");
        string height = FormattableString.Invariant($"max(1,ceil(ih*{region.Bottom:0.########})-{cropY})");
        string filter = $"crop=w='{width}':h='{height}':x='{cropX}':y='{cropY}':exact=1," +
            "scale=w='max(iw,min(2*iw,900))':h=-1:flags=lanczos";
        string path = TemporaryPng();
        var readings = new List<Reading>();
        var timestamps = new HashSet<TimeSpan>();
        try
        {
            for (int index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                long position = start + duration * index / count;
                progress?.Report((index + 1, count));
                TimeSpan? frameTime;
                try
                {
                    frameTime = await Ffmpeg.SavePngFrameAsync(source, TimeSpan.FromMilliseconds(position), path,
                        token, filter, endBeforeMs: end).ConfigureAwait(false);
                }
                catch (IOException) when (index > 0)
                {
                    continue;
                }

                if (frameTime is not TimeSpan timestamp || !timestamps.Add(timestamp))
                    continue;
                var (text, confidence) = await ReadAsync(engine, path, language, token).ConfigureAwait(false);
                readings.Add(new Reading(timestamp, LoadImage(path, 420), text, confidence));
            }

            return readings.OrderByDescending(reading => reading.Confidence).ToArray();
        }
        finally
        {
            DeleteTemporaryImage(path);
        }
    }

    internal static async Task<Reading> ReadFrameAsync(string engine, BitmapSource frame, Rect region,
        TimeSpan position, string language, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var crop = FrameImage.Crop(frame, region);
        string path = TemporaryPng();
        try
        {
            double scale = Math.Clamp(900d / crop.PixelWidth, 1, 2);
            var input = scale == 1 ? crop : new TransformedBitmap(crop, new ScaleTransform(scale, scale));
            FrameImage.WritePng(input, path);
            var (text, confidence) = await ReadAsync(engine, path, language, token).ConfigureAwait(false);
            return new Reading(position, crop, text, confidence);
        }
        finally
        {
            DeleteTemporaryImage(path);
        }
    }

    private static async Task<(string Text, double Confidence)> ReadAsync(
        string engine, string path, string language, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var start = new ProcessStartInfo(engine)
        {
            WorkingDirectory = Path.GetDirectoryName(engine),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in new[] { path, "stdout", "-l", language, "--psm", "11", "tsv" })
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);
            var output = process.StandardOutput.ReadToEndAsync();
            var log = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(output, log).ConfigureAwait(false);
                throw;
            }

            await Task.WhenAll(output, log).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new IOException($"Tesseract could not read this crop. Check language data for {language}.\n{(await log.ConfigureAwait(false)).Trim()}");

            return ParseTsv(await output.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Tesseract timed out while reading a crop.");
        }
        catch (Win32Exception error)
        {
            throw new IOException("Could not start Tesseract. Check that it is installed.", error);
        }
    }

    private static (string Text, double Confidence) ParseTsv(string data)
    {
        var text = new StringBuilder();
        (string Block, string Paragraph, string Line) line = default;
        double confidence = 0;
        int words = 0;
        using var reader = new StringReader(data);
        while (reader.ReadLine() is string row)
        {
            string[] fields = row.Split('\t', 12);
            if (fields.Length != 12 || fields[0] != "5" || string.IsNullOrWhiteSpace(fields[11]) ||
                !double.TryParse(fields[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var score))
                continue;

            var current = (fields[2], fields[3], fields[4]);
            if (words > 0)
                text.Append(current == line ? " " : Environment.NewLine);
            text.Append(fields[11].Trim());
            line = current;
            confidence += score;
            words++;
        }

        return (text.ToString(), words == 0 ? -1 : confidence / words);
    }

    private static BitmapSource LoadImage(string path, int width = 0)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width > 0)
            image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static string TemporaryPng() =>
        Path.Combine(Path.GetTempPath(), $"PocketPlayer-ocr-{Guid.NewGuid():N}.png");

    private static void DeleteTemporaryImage(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
