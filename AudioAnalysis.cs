using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PocketPlayer;

internal static class AudioAnalysis
{
    internal enum Opening { Normal, Loud, Clipping, Unchecked }

    public static async Task<Opening> CheckOpeningAsync(string path, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var result = await Ffmpeg.RunAsync(timeout.Token, "-v", "info", "-i", path, "-map", "0:a:0",
                "-af", "aformat=sample_fmts=flt,atrim=end=5,astats", "-t", "5", "-f", "null", "-")
                .ConfigureAwait(false);
            if (result.ExitCode != 0)
                return Opening.Unchecked;

            double peak = MaxLevel(result.Log, "Peak level dB");
            double rms = MaxLevel(result.Log, "RMS peak dB");
            if (peak >= -0.01)
                return Opening.Clipping;
            if (rms >= -12)
                return Opening.Loud;
            return peak == double.NegativeInfinity && !result.Log.Contains("Peak level dB: -inf")
                ? Opening.Unchecked : Opening.Normal;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return Opening.Unchecked;
        }
        catch (Win32Exception)
        {
            return Opening.Unchecked;
        }
    }

    private static double MaxLevel(string log, string label)
    {
        double max = double.NegativeInfinity;
        foreach (Match match in Regex.Matches(log, @"\]\s+" + Regex.Escape(label) + @":\s+([^\s]+)"))
        {
            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double level))
                max = Math.Max(max, level);
        }
        return max;
    }

    public static async Task<byte[]> ReadWaveformAsync(string path, TimeSpan duration, CancellationToken cancellation)
    {
        var file = new FileInfo(path);
        string seconds = duration.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);
        string identity = $"v1\n{file.FullName}\n{file.Length}\n{file.LastWriteTimeUtc.Ticks}\n{seconds}";
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PocketPlayer", "Waveforms");
        Directory.CreateDirectory(directory);
        string png = Path.Combine(directory, key + ".png");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;

        using var cacheLock = await LockCacheAsync(png + ".lock", token).ConfigureAwait(false);
        if (!File.Exists(png))
        {
            string temporary = png + ".tmp";
            try
            {
                var result = await Ffmpeg.RunAsync(token, "-v", "error", "-y", "-i", path,
                    "-filter_complex",
                    $"[0:a:0]aresample=4000,apad,atrim=duration={seconds},showwavespic=s=800x40:colors=0x66C8FF:filter=peak[out]",
                    "-map", "[out]", "-frames:v", "1", "-c:v", "png", "-f", "image2", "-update", "1", temporary)
                    .ConfigureAwait(false);
                if (result.ExitCode != 0 || !File.Exists(temporary))
                    throw new IOException("No waveform could be generated.");
                File.Move(temporary, png);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return await File.ReadAllBytesAsync(png, token).ConfigureAwait(false);
    }

    private static async Task<FileStream> LockCacheAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(150, token).ConfigureAwait(false);
            }
        }
    }
}
