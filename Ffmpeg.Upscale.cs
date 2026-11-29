using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PocketPlayer;

internal static partial class Ffmpeg
{
    internal const string UpscalerExecutable = "realesrgan-ncnn-vulkan.exe";

    internal enum UpscaleSize { Fit1080, Double, Quadruple }
    internal enum UpscaleModel { GeneralFootage, Animation }

    internal sealed record UpscaleOptions(UpscaleSize Size, UpscaleModel Model, bool Sharpen)
    {
        internal string ModelName => Model == UpscaleModel.GeneralFootage
            ? "realesrgan-x4plus" : "realesr-animevideov3";
        internal int ModelScale => Model == UpscaleModel.GeneralFootage || Size == UpscaleSize.Quadruple ? 4 : 2;
        internal string ModelFile => Model == UpscaleModel.GeneralFootage ? ModelName : $"{ModelName}-x{ModelScale}";
        internal string SizeLabel => Size switch { UpscaleSize.Fit1080 => "1080p", UpscaleSize.Double => "2x", _ => "4x" };
    }

    internal static bool HasUpscaleModel(string executable, UpscaleOptions options)
    {
        if (!File.Exists(executable))
            return false;
        string model = Path.Combine(Path.GetDirectoryName(executable), "models", options.ModelFile);
        return File.Exists(model + ".param") && File.Exists(model + ".bin");
    }

    internal static async Task ExportUpscaledAsync(string source, long startMs, long endMs, string destination,
        Int32Rect crop, string aiExecutable, UpscaleOptions options, IProgress<string> progress, CancellationToken token)
    {
        string start = FormattableString.Invariant($"{startMs / 1000m:0.000}");
        string duration = FormattableString.Invariant($"{(endMs - startMs) / 1000m:0.000}");
        string temporary = Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.mp4");
        bool useAi = aiExecutable != null;
        string folder = useAi ? Path.Combine(Path.GetTempPath(), $"PocketPlayer-upscale-{Guid.NewGuid():N}") : null;
        string cropFilter = crop.IsEmpty ? "" :
            FormattableString.Invariant($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1,");
        string[] input = crop.IsEmpty ? ["-ss", start, "-i", source] : ["-ss", start, "-noautorotate", "-i", source];
        string[] output = ["-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-metadata", $"{UpscaleAlignmentTag}={new UpscaleAlignment(startMs, endMs, crop).TagValue}",
            "-movflags", "+faststart+use_metadata_tags", "-f", "mp4", temporary];

        try
        {
            if (!useAi)
            {
                await RunUpscaleFfmpegAsync("Resizing video", endMs - startMs, progress, token,
                    [..input, "-t", duration, "-map", "0:V:0", "-map", "0:a:0?", "-vf",
                    cropFilter + UpscaleFilter(options, 1), "-fps_mode", "passthrough", ..output]).ConfigureAwait(false);
            }
            else
            {
                if (!HasUpscaleModel(aiExecutable, options))
                    throw new IOException($"Real-ESRGAN needs the {options.ModelFile} files in its models folder.");
                progress?.Report("Reading the source frame rate…");
                string rate = await ReadUpscaleFrameRateAsync(source, token).ConfigureAwait(false);
                string frames = Directory.CreateDirectory(Path.Combine(folder, "frames")).FullName;
                string enhanced = Directory.CreateDirectory(Path.Combine(folder, "enhanced")).FullName;
                const string pattern = "frame-%08d.png";
                await RunUpscaleFfmpegAsync("Extracting frames", endMs - startMs, progress, token,
                    [..input, "-t", duration, "-map", "0:V:0", "-vf", $"{cropFilter}fps={rate}:start_time=0:round=up",
                    "-pix_fmt", "rgb24", "-c:v", "png", "-compression_level", "1", Path.Combine(frames, pattern)])
                    .ConfigureAwait(false);
                int count = Directory.GetFiles(frames, "*.png").Length;
                if (count == 0)
                    throw new IOException("The selected range contains no frames.");

                await EnhanceFramesAsync(aiExecutable, frames, enhanced, count, options, progress, token).ConfigureAwait(false);
                await RunUpscaleFfmpegAsync("Encoding MP4", endMs - startMs, progress, token,
                    ["-framerate", rate, "-start_number", "1", "-i", Path.Combine(enhanced, pattern),
                    "-ss", start, "-i", source, "-t", duration, "-map", "0:v:0", "-map", "1:a:0?",
                    "-vf", UpscaleFilter(options, options.ModelScale), ..output])
                    .ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            if (!File.Exists(temporary))
                throw new IOException("FFmpeg did not produce an MP4.");
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (folder != null && Directory.Exists(folder))
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string UpscaleFilter(UpscaleOptions options, int inputScale)
    {
        string scale;
        if (options.Size == UpscaleSize.Fit1080)
        {
            scale = "scale=w='if(gte(iw,ih),1920,1080)':h='if(gte(iw,ih),1080,1920)'" +
                ":force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos";
        }
        else
        {
            int targetScale = options.Size == UpscaleSize.Double ? 2 : 4;
            scale = targetScale == inputScale
                ? "null" : FormattableString.Invariant($"scale=iw*{targetScale}/{inputScale}:ih*{targetScale}/{inputScale}:flags=lanczos");
        }
        return options.Sharpen ? $"{scale},unsharp=5:5:0.35" : scale;
    }

    private static async Task<string> ReadUpscaleFrameRateAsync(string source, CancellationToken token)
    {
        var result = await RunToolAsync("ffprobe.exe", true, token, "-v", "error", "-select_streams", "V:0",
            "-show_entries", "stream=avg_frame_rate", "-of", "default=nw=1:nk=1", source).ConfigureAwait(false);
        string[] rate = result.Output.Trim().Split('/');
        if (result.ExitCode != 0 || rate.Length != 2 ||
            !int.TryParse(rate[0], NumberStyles.None, CultureInfo.InvariantCulture, out int numerator) ||
            !int.TryParse(rate[1], NumberStyles.None, CultureInfo.InvariantCulture, out int denominator) ||
            numerator <= 0 || denominator <= 0)
            throw new IOException("Could not determine the frame rate for AI export.");
        return result.Output.Trim();
    }

    private static async Task EnhanceFramesAsync(string executable, string frames, string enhanced, int count,
        UpscaleOptions options, IProgress<string> progress, CancellationToken token)
    {
        progress?.Report($"AI upscaling 0 of {count} frames…");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-i", frames, "-o", enhanced, "-s",
            options.ModelScale.ToString(CultureInfo.InvariantCulture), "-n", options.ModelName,
            "-m", Path.Combine(start.WorkingDirectory, "models"), "-f", "png" })
            start.ArgumentList.Add(arg);

        // The CLI writes per-image diagnostics to stderr. Count completed PNGs while it works.
        start.RedirectStandardOutput = true;
        var result = await RunProcessAsync(start, token, async process =>
        {
            var drain = process.StandardOutput.ReadToEndAsync();
            var completion = process.WaitForExitAsync();
            while (await Task.WhenAny(completion, Task.Delay(750)).ConfigureAwait(false) != completion &&
                !token.IsCancellationRequested)
            {
                int done = Directory.GetFiles(enhanced, "*.png").Length;
                progress?.Report($"AI upscaling {done} of {count} frames…");
            }
            return await drain.ConfigureAwait(false);
        }, "").ConfigureAwait(false);

        if (result.ExitCode != 0 || Directory.GetFiles(enhanced, "*.png").Length != count)
            throw new IOException("Real-ESRGAN did not upscale every frame. Check the Vulkan driver, model files, and free disk space.");
    }

    private static async Task RunUpscaleFfmpegAsync(string stage, long durationMs, IProgress<string> progress,
        CancellationToken token, string[] arguments)
    {
        progress?.Report(stage + "…");
        var result = await RunToolAsync("ffmpeg.exe", token, async process =>
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                const string prefix = "out_time_us=";
                if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
                {
                    int percent = (int)Math.Clamp(time / (10.0 * durationMs), 0, 100);
                    progress?.Report($"{stage} {percent}%");
                }
            }
            return "";
        }, ["-nostdin", "-v", "error", "-progress", "pipe:1", "-nostats", ..arguments], "").ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new IOException($"{stage} failed. {result.Log.Trim()}");
    }
}
