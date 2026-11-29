using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

internal static partial class Ffmpeg
{
    private const string UpscaleAlignmentTag = "pocketplayer_upscale_alignment";

    internal sealed record UpscaleAlignment(long StartMs, long? EndMs, Int32Rect Crop)
    {
        internal string TagValue => FormattableString.Invariant(
            $"1,{StartMs},{EndMs},{Crop.X},{Crop.Y},{Crop.Width},{Crop.Height}");

        internal static UpscaleAlignment Parse(string value)
        {
            var fields = value.Trim().Split(',');
            if (fields.Length != 7 || fields[0] != "1" ||
                !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long start) ||
                !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long end) ||
                end <= start || end > TimeSpan.MaxValue.TotalMilliseconds)
                return null;
            var coordinates = new int[4];
            for (int i = 0; i < coordinates.Length; i++)
            {
                if (!int.TryParse(fields[i + 3], NumberStyles.None, CultureInfo.InvariantCulture, out coordinates[i]))
                    return null;
            }
            if ((coordinates[2] == 0) != (coordinates[3] == 0))
                return null;
            return new UpscaleAlignment(start, end,
                new Int32Rect(coordinates[0], coordinates[1], coordinates[2], coordinates[3]));
        }
    }

    internal static async Task<UpscaleAlignment> ReadUpscaleAlignmentAsync(string file, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var result = await RunToolAsync("ffprobe.exe", true, timeout.Token, "-v", "error", "-show_entries",
            $"format_tags={UpscaleAlignmentTag}", "-of", "default=nw=1:nk=1", file).ConfigureAwait(false);
        return result.ExitCode == 0 ? UpscaleAlignment.Parse(result.Output) : null;
    }

    internal static async Task<(BitmapSource Image, TimeSpan Position)> ReadComparisonFrameAsync(
        string file, TimeSpan target, CancellationToken cancellation, Int32Rect crop = default, bool atOrBefore = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        double cutoff = Math.Round(target.TotalSeconds * 1_000_000) / 1_000_000 + 0.000001;
        double seek = atOrBefore ? Math.Max(0, target.TotalSeconds - 2) : target.TotalSeconds;
        string seconds = seek.ToString("0.######", CultureInfo.InvariantCulture);
        string filter = crop.IsEmpty ? "showinfo" :
            FormattableString.Invariant($"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y}:exact=1,showinfo");
        // An output tick at the paused time selects the frame still on screen between input timestamps.
        if (atOrBefore)
            filter += FormattableString.Invariant($",fps=fps=1000000:start_time={cutoff:0.000000}:round=up");
        string[] rotation = crop.IsEmpty ? [] : ["-noautorotate"];
        var result = await RunToolAsync("ffmpeg.exe", timeout.Token, ReadPreviewOutputAsync,
            ["-nostdin", "-v", "info", "-ss", seconds, "-copyts", "-start_at_zero", ..rotation, "-i", file,
                "-map", "0:V:0", "-vf", filter, "-frames:v", "1", "-c:v", "png", "-threads", "1",
                "-compression_level", "1", "-f", "image2pipe", "pipe:1"], Array.Empty<byte>()).ConfigureAwait(false);
        double? position = ReadComparisonPosition(result.Log, atOrBefore ? cutoff : null);
        if (result.ExitCode != 0 || result.Output.Length == 0 || !position.HasValue)
            throw new IOException("No video frame could be read at this position. Check the alignment and the clip length.");

        using var bytes = new MemoryStream(result.Output, writable: false);
        var image = BitmapFrame.Create(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze();
        return (image, TimeSpan.FromSeconds(position.Value));
    }

    private static double? ReadComparisonPosition(string log, double? cutoff)
    {
        var timeBase = Regex.Match(log, @"config in time_base: (\d+)/(\d+)");
        if (!int.TryParse(timeBase.Groups[1].Value, out int numerator) ||
            !int.TryParse(timeBase.Groups[2].Value, out int denominator) || numerator <= 0 || denominator <= 0)
            return null;

        double? selected = null;
        foreach (Match frame in Regex.Matches(log, @"\bn:\s*\d+\s+pts:\s*(-?\d+)\s+pts_time:"))
        {
            if (!long.TryParse(frame.Groups[1].Value, out long pts))
                continue;
            double seconds = pts * (double)numerator / denominator;
            if (seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
                continue;
            if (!cutoff.HasValue || seconds > cutoff.Value)
                return selected ?? seconds;
            selected = seconds;
        }
        return selected;
    }
}
