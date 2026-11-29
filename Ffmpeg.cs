using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;

namespace PocketPlayer;

internal static partial class Ffmpeg
{
    public static Task SaveFrameAsync(string source, TimeSpan position, string destination,
        CancellationToken cancellation, Int32Rect crop = default)
    {
        string filter = crop.IsEmpty ? null :
            FormattableString.Invariant($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1");
        return SavePngFrameAsync(source, position, destination, cancellation, filter, autorotate: false);
    }

    internal static async Task<TimeSpan?> SavePngFrameAsync(string source, TimeSpan position, string destination,
        CancellationToken cancellation, string filter = null, bool autorotate = true, long? endBeforeMs = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        string timestamp = position.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);
        string temporary = Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.png");

        try
        {
            string[] args = ["-v", endBeforeMs.HasValue ? "info" : "error", "-ss", timestamp];
            if (endBeforeMs is long end)
            {
                args = [..args, "-copyts", "-start_at_zero"];
                string trim = FormattableString.Invariant($"trim=end={end / 1000m:0.000}");
                filter = $"{trim},{(filter == null ? "" : filter + ",")}showinfo";
            }
            if (!autorotate)
                args = [..args, "-noautorotate"];
            args = [..args, "-i", source, "-map", "0:V:0"];
            if (filter != null)
                args = [..args, "-vf", filter];

            var result = await RunAsync(token, [..args, "-frames:v", "1", "-c:v", "png",
                "-f", "image2", "-update", "1", temporary]).ConfigureAwait(false);

            if (result.ExitCode != 0 || !File.Exists(temporary))
                throw new IOException("FFmpeg could not extract a video frame at this position.");

            TimeSpan? frameTime = null;
            if (endBeforeMs.HasValue)
            {
                var match = Regex.Match(result.Log, @"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:(\S+)");
                if (!decimal.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                    seconds < 0 || seconds * 1000 >= endBeforeMs.Value)
                    throw new IOException("FFmpeg could not find a frame inside the span at this position.");
                frameTime = TimeSpan.FromSeconds((double)seconds);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            return frameTime;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static async Task<byte[]> ReadPreviewAsync(string source, double seconds, CancellationToken cancellation,
        bool indexedFrame = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        // FFprobe prints rounded microseconds. Seek just before the indexed frame to include it.
        string timestamp = indexedFrame
            ? Math.Max(0, seconds - 0.000002).ToString("0.000000", CultureInfo.InvariantCulture)
            : seconds.ToString("0.###", CultureInfo.InvariantCulture);
        var result = await RunToolAsync("ffmpeg.exe", token, ReadPreviewOutputAsync,
            ["-nostdin", "-v", "error", "-ss", timestamp, "-i", source,
            "-map", "0:V:0", "-frames:v", "1", "-vf", "scale=200:112:force_original_aspect_ratio=decrease",
            "-c:v", "png", "-compression_level", "1", "-f", "image2pipe", "pipe:1"], Array.Empty<byte>())
            .ConfigureAwait(false);
        if (result.ExitCode != 0 || result.Output.Length == 0)
            throw new IOException("No preview frame could be extracted.");

        return result.Output;
    }

    private static async Task<byte[]> ReadPreviewOutputAsync(Process process)
    {
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output).ConfigureAwait(false);
        return output.ToArray();
    }

    public static async Task<double[]> ReadFrameTimesAsync(string source, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var result = await RunToolAsync("ffprobe.exe", true, timeout.Token, "-v", "error",
            "-select_streams", "V:0", "-show_entries", "format=start_time:frame=best_effort_timestamp_time",
            "-of", "json", "-i", source).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new IOException("Could not read video frame timestamps.");

        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        if (!root.TryGetProperty("frames", out var frames))
            throw new IOException("No video frames found.");

        double origin = root.TryGetProperty("format", out var format) &&
            format.TryGetProperty("start_time", out var start) &&
            double.TryParse(start.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed : 0;

        var timestamps = new System.Collections.Generic.List<double>();
        foreach (var frame in frames.EnumerateArray())
        {
            cancellation.ThrowIfCancellationRequested();
            if (frame.TryGetProperty("best_effort_timestamp_time", out var timestamp) &&
                double.TryParse(timestamp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                double.IsFinite(seconds))
                timestamps.Add(Math.Max(0, seconds - origin));
        }
        if (timestamps.Count == 0)
            throw new IOException("No video frame timestamps found.");

        return timestamps.Distinct().OrderBy(seconds => seconds).ToArray();
    }

    internal const int MaxBufferedSpanMs = 10000;

    internal static async Task<(double[] Times, BitmapSource[] Frames)> BufferSpanAsync(
        string source, long startMs, long endMs, CancellationToken cancellation, bool sampleForDetection = false, bool allowEmpty = false)
    {
        const int maxFrames = 360;
        const long decodedBudget = 384L * 1024 * 1024;
        string folder = Path.Combine(Path.GetTempPath(), $"PocketPlayer-span-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;

        try
        {
            string start = FormattableString.Invariant($"{startMs / 1000m:0.000}");
            string duration = FormattableString.Invariant($"{(endMs - startMs) / 1000m:0.000}");
            string filters = sampleForDetection
                ? "select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.095)',scale=w='min(iw,640)':h='min(ih,640)':force_original_aspect_ratio=decrease"
                : "scale=w='min(iw,if(gte(iw,ih),1920,1080))':h='min(ih,if(gte(iw,ih),1080,1920))'" +
                  ":force_original_aspect_ratio=decrease";
            var result = await RunAsync(token, "-v", "info", "-ss", start, "-i", source,
                "-map", "0:V:0", "-an", "-vf",
                $"trim=end={duration},{filters},format=rgb24,showinfo",
                "-fps_mode", "passthrough", "-frames:v", (maxFrames + 1).ToString(CultureInfo.InvariantCulture),
                "-c:v", "png", Path.Combine(folder, "%04d.png")).ConfigureAwait(false);

            string[] files = Directory.GetFiles(folder, "*.png");
            Array.Sort(files, StringComparer.Ordinal);
            if (allowEmpty && result.ExitCode == 0 && files.Length == 0)
                return ([], []);
            if (result.ExitCode != 0 || files.Length == 0 || files.Length > maxFrames)
                throw new IOException("Could not buffer this span.");

            var matches = Regex.Matches(result.Log, @"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:(\S+)");
            if (matches.Count < files.Length)
                throw new IOException("Buffered frames have missing timestamps.");

            int width;
            int height;
            using (var first = File.OpenRead(files[0]))
            {
                var headers = BitmapDecoder.Create(first, BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.OnDemand).Frames[0];
                width = headers.PixelWidth;
                height = headers.PixelHeight;
            }

            // Budget for four bytes per pixel even when FFmpeg writes 24-bit PNGs.
            long decodedBytes = (long)width * height * 4 * files.Length;
            int decodeWidth = decodedBytes > decodedBudget
                ? Math.Max(1, (int)Math.Floor(width * Math.Sqrt((double)decodedBudget / decodedBytes)))
                : 0;

            var times = new double[files.Length];
            var frames = new BitmapSource[files.Length];
            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!double.TryParse(matches[i].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ||
                    !double.IsFinite(seconds) || seconds < 0 || seconds * 1000 >= endMs - startMs ||
                    (i > 0 && seconds * 1000 < times[i - 1]))
                    throw new IOException("Buffered frames have invalid timestamps.");

                times[i] = seconds * 1000;
                using var stream = File.OpenRead(files[i]);
                var frame = new BitmapImage();
                frame.BeginInit();
                frame.CacheOption = BitmapCacheOption.OnLoad;
                frame.StreamSource = stream;
                frame.DecodePixelWidth = decodeWidth;
                frame.EndInit();
                frame.Freeze();
                frames[i] = frame;
            }

            return (times, frames);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    internal static async Task ExportSpanAsync(string source, long startMs, long endMs,
        string destination, bool video, Int32Rect crop, CancellationToken token)
    {
        string start = FormattableString.Invariant($"{startMs / 1000m:0.000}");
        string duration = FormattableString.Invariant($"{(endMs - startMs) / 1000m:0.000}");
        string temporary = Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.export");
        string folder = video ? null : Path.Combine(Path.GetTempPath(), $"PocketPlayer-export-{Guid.NewGuid():N}");
        string[] input = crop.IsEmpty
            ? ["-ss", start, "-i", source]
            : ["-ss", start, "-noautorotate", "-i", source];
        string filter = crop.IsEmpty ? "" :
            FormattableString.Invariant($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1,");
        try
        {
            if (video)
            {
                // H.264 4:2:0 needs even dimensions. Pad rather than rescale.
                var result = await RunAsync(token, ["-v", "error", ..input, "-t", duration,
                    "-map", "0:V:0", "-map", "0:a:0?", "-vf", $"{filter}pad=ceil(iw/2)*2:ceil(ih/2)*2",
                    "-fps_mode", "passthrough", "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-movflags", "+faststart", "-f", "mp4", temporary]).ConfigureAwait(false);
                if (result.ExitCode != 0 || !File.Exists(temporary))
                    throw new IOException("FFmpeg could not export this span as an MP4.");
            }
            else
            {
                Directory.CreateDirectory(folder);
                var result = await RunAsync(token, ["-v", "info", ..input, "-map", "0:V:0", "-an",
                    "-vf", $"trim=end={duration},{filter}showinfo", "-fps_mode", "passthrough",
                    "-c:v", "png", Path.Combine(folder, "frame-%06d.png")]).ConfigureAwait(false);
                string[] files = Directory.GetFiles(folder, "frame-*.png");
                Array.Sort(files, StringComparer.Ordinal);
                var times = Regex.Matches(result.Log, @"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:(\S+)");
                if (result.ExitCode != 0 || files.Length == 0 || times.Count != files.Length)
                    throw new IOException("FFmpeg could not export this span as timed PNG frames.");

                using var archive = ZipFile.Open(temporary, ZipArchiveMode.Create);
                var frames = new object[files.Length];
                for (int i = 0; i < files.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!decimal.TryParse(times[i].Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out decimal seconds))
                        throw new IOException("FFmpeg returned an invalid frame timestamp.");

                    string file = Path.GetFileName(files[i]);
                    archive.CreateEntryFromFile(files[i], file, CompressionLevel.NoCompression);
                    frames[i] = new { file, timestampMs = startMs + 1000 * seconds };
                }

                using var manifest = archive.CreateEntry("frames.json").Open();
                await JsonSerializer.SerializeAsync(manifest,
                    new { source = Path.GetFileName(source), startMs, endMs, frames },
                    new JsonSerializerOptions { WriteIndented = true }, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
            if (folder != null && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    internal static async Task ExportContactSheetAsync(string source, long startMs, long endMs,
        string destination, Int32Rect crop, CancellationToken token)
    {
        const int columns = 3;
        const int samples = 9;
        const int tileWidth = 480;
        const int tileHeight = 270;
        const int captionHeight = 30;
        const int gap = 8;
        var frames = new List<(BitmapSource Image, decimal Seconds)>(samples);
        string temporaryFrame = Path.Combine(Path.GetTempPath(), $"PocketPlayer-sheet-{Guid.NewGuid():N}.png");
        string temporarySheet = Path.Combine(Path.GetDirectoryName(destination), $"PocketPlayer-sheet-{Guid.NewGuid():N}.tmp");
        string filter = crop.IsEmpty ? "" :
            FormattableString.Invariant($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1,");
        string end = FormattableString.Invariant($"{endMs / 1000m:0.000}");
        var uniqueTimes = new HashSet<decimal>();
        try
        {
            for (int index = 0; index < samples; index++)
            {
                token.ThrowIfCancellationRequested();
                decimal target = (startMs + (endMs - startMs) * index / (decimal)samples) / 1000m;
                string[] seek = ["-ss", FormattableString.Invariant($"{target:0.######}"), "-copyts", "-start_at_zero"];
                if (!crop.IsEmpty)
                    seek = [..seek, "-noautorotate"];

                var result = await RunAsync(token, ["-v", "info", ..seek, "-i", source,
                    "-map", "0:V:0", "-an", "-vf",
                    $"trim=end={end},{filter}scale={tileWidth}:{tileHeight}:force_original_aspect_ratio=decrease,showinfo",
                    "-frames:v", "1", "-c:v", "png", "-f", "image2", "-update", "1", "-y", temporaryFrame]);

                if (result.ExitCode != 0)
                    throw new IOException("FFmpeg could not extract a frame for the contact sheet.");

                var match = Regex.Match(result.Log, @"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:(\S+)");
                if (!File.Exists(temporaryFrame) || !match.Success)
                    continue;
                if (decimal.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out decimal seconds) && uniqueTimes.Add(seconds))
                {
                    using var input = File.OpenRead(temporaryFrame);
                    var image = BitmapDecoder.Create(input, BitmapCreateOptions.None,
                        BitmapCacheOption.OnLoad).Frames[0];
                    frames.Add((image, seconds));
                }
                File.Delete(temporaryFrame);
            }

            if (frames.Count == 0)
                throw new IOException("The selected span contains no frames for the contact sheet.");

            int rows = (frames.Count + columns - 1) / columns;
            int width = columns * tileWidth + (columns + 1) * gap;
            int height = rows * (tileHeight + captionHeight) + (rows + 1) * gap;
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
                for (int i = 0; i < frames.Count; i++)
                {
                    var (image, seconds) = frames[i];
                    int left = gap + i % columns * (tileWidth + gap);
                    int top = gap + i / columns * (tileHeight + captionHeight + gap);
                    double scale = Math.Min((double)tileWidth / image.PixelWidth, (double)tileHeight / image.PixelHeight);
                    double imageWidth = image.PixelWidth * scale;
                    double imageHeight = image.PixelHeight * scale;
                    context.DrawImage(image, new Rect(left + (tileWidth - imageWidth) / 2,
                        top + (tileHeight - imageHeight) / 2, imageWidth, imageHeight));
                    var time = TimeSpan.FromSeconds((double)seconds);
                    string label = FormattableString.Invariant(
                        $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}");
                    var caption = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Consolas"), 18, Brushes.White, 1);
                    context.DrawText(caption, new Point(left + (tileWidth - caption.Width) / 2, top + tileHeight + 4));
                }
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(temporarySheet))
                encoder.Save(output);

            token.ThrowIfCancellationRequested();
            File.Move(temporarySheet, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryFrame);
            File.Delete(temporarySheet);
        }
    }

    internal static Task<(int ExitCode, string Log, string Output)> RunAsync(
        CancellationToken token, params string[] args) => RunToolAsync("ffmpeg.exe", false, token, args);

    private static Task<(int ExitCode, string Log, string Output)> RunToolAsync(
        string executable, bool readOutput, CancellationToken token, params string[] args) =>
        RunToolAsync(executable, token, readOutput ? process => process.StandardOutput.ReadToEndAsync() : null, args, "");

    private static async Task<(int ExitCode, string Log, T Output)> RunToolAsync<T>(
        string executable, CancellationToken token, Func<Process, Task<T>> readOutput, string[] args, T emptyOutput)
    {
        token.ThrowIfCancellationRequested();
        string bundled = Path.Combine(AppContext.BaseDirectory, executable);
        var start = new ProcessStartInfo(File.Exists(bundled) ? bundled : executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = readOutput != null
        };
        if (readOutput == null)
            start.ArgumentList.Add("-nostdin");
        start.ArgumentList.Add("-hide_banner");
        foreach (string arg in args)
            start.ArgumentList.Add(arg);

        return await RunProcessAsync(start, token, readOutput, emptyOutput).ConfigureAwait(false);
    }

    private static async Task<(int ExitCode, string Log, T Output)> RunProcessAsync<T>(
        ProcessStartInfo start, CancellationToken token, Func<Process, Task<T>> readOutput, T emptyOutput)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start);
        var log = process.StandardError.ReadToEndAsync();
        var output = readOutput != null ? readOutput(process) : Task.FromResult(emptyOutput);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(output, log).ConfigureAwait(false);
            throw;
        }

        return (process.ExitCode, await log.ConfigureAwait(false), await output.ConfigureAwait(false));
    }
}

