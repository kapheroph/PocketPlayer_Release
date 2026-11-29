using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PocketPlayer;

internal sealed partial class LiveStreamWindow
{
    private readonly CheckBox replayEnabled = new() { Content = "Enable replay buffer", IsEnabled = false };
    private readonly Button saveReplay = new() { Content = "Save last 30 seconds", IsEnabled = false };
    private readonly TextBlock replayStatus = new() { TextWrapping = System.Windows.TextWrapping.Wrap };
    private CancellationTokenSource replayCancellation;
    private Task replayBufferTask;
    private Task replaySaveTask;
    private string replayDirectory;
    private bool savingReplay;

    private async Task BufferReplayAsync()
    {
        if (closing || input == null || replayCancellation != null)
            return;

        using var cancellation = new CancellationTokenSource();
        replayCancellation = cancellation;
        string directory = Path.Combine(Path.GetTempPath(), $"PocketPlayer-replay-{Guid.NewGuid():N}");
        replayStatus.Text = "Buffering replay…";
        try
        {
            Directory.CreateDirectory(directory);
            var start = StreamCapture();
            start.WorkingDirectory = directory;
            foreach (string argument in new[] { "-f", "segment", "-segment_format", "matroska",
                         "-segment_time", "2", "-reset_timestamps", "1", "-segment_list", "segments.csv", "-segment_list_size", "24",
                         "-segment_wrap", "48", "segment-%02d.mkv" })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            var errors = process.StandardError.ReadToEndAsync();
            replayDirectory = directory;
            try
            {
                await process.WaitForExitAsync(cancellation.Token);
                await errors;
                replayStatus.Text = "Replay buffer ended with the stream.";
                if (process.ExitCode != 0)
                    replayStatus.Text = "FFmpeg could not buffer this stream.";
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                await errors;
                if (!closing)
                    replayStatus.Text = "Replay buffer off.";
            }
        }
        catch (Win32Exception)
        {
            replayStatus.Text = "Put ffmpeg.exe beside PocketPlayer.exe or on PATH.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            replayStatus.Text = error.Message;
        }
        finally
        {
            replayDirectory = null;
            replayCancellation = null;
            replayEnabled.IsChecked = false;
            RefreshReplayControls();
            RemoveReplayDirectory(directory);
        }
    }

    private void RefreshReplayControls()
    {
        replayEnabled.IsEnabled = !closing && input != null && !savingReplay &&
            (replayCancellation == null || !replayCancellation.IsCancellationRequested);
        saveReplay.IsEnabled = !closing && !savingReplay && replayEnabled.IsChecked == true &&
            replayDirectory != null && File.Exists(Path.Combine(replayDirectory, "segments.csv"));
    }

    private async Task SaveReplayAsync()
    {
        string source = replayDirectory;
        if (closing || savingReplay || source == null)
            return;

        savingReplay = true;
        RefreshReplayControls();
        string snapshot = Path.Combine(Path.GetTempPath(), $"PocketPlayer-clip-{Guid.NewGuid():N}");
        string temporary = null;
        try
        {
            await Task.Run(() => SnapshotReplay(source, snapshot));
            if (closing)
                return;

            var dialog = new SaveFileDialog
            {
                Filter = "Matroska video (*.mkv)|*.mkv", DefaultExt = ".mkv", AddExtension = true,
                FileName = $"Live replay {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mkv"
            };
            try
            {
                Directory.CreateDirectory(folder);
                dialog.InitialDirectory = folder;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

            if (dialog.ShowDialog(this) != true)
                return;

            replayStatus.Text = "Saving replay…";
            temporary = Path.Combine(Path.GetDirectoryName(dialog.FileName), $"PocketPlayer-replay-{Guid.NewGuid():N}.mkv");
            var start = Tool("ffmpeg.exe", "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                "-f", "concat", "-safe", "1", "-i", Path.Combine(snapshot, "clip.ffconcat"),
                "-c", "copy", "-f", "matroska", temporary);
            using var process = Process.Start(start);
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await errors;
            if (process.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new IOException("FFmpeg could not save the replay clip.");

            File.Move(temporary, dialog.FileName, overwrite: true);
            replayStatus.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
            saved = dialog.FileName;
            open.IsEnabled = !closing;
        }
        catch (Win32Exception)
        {
            replayStatus.Text = "Put ffmpeg.exe beside PocketPlayer.exe or on PATH.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            replayStatus.Text = error.Message;
        }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            RemoveReplayDirectory(snapshot);
            savingReplay = false;
            RefreshReplayControls();
        }
    }

    private static void SnapshotReplay(string source, string snapshot)
    {
        // FFmpeg lists completed segments in timestamp order and reuses older filenames.
        var segments = new List<string>();
        double seconds = 0;
        string manifest = Path.Combine(source, "segments.csv");
        foreach (string line in File.ReadAllLines(manifest).Reverse())
        {
            string[] fields = line.Split(',');
            if (fields.Length != 3 || !fields[0].StartsWith("segment-", StringComparison.Ordinal) ||
                fields[0] != Path.GetFileName(fields[0]) ||
                !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double start) ||
                !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double end) ||
                !double.IsFinite(start) || !double.IsFinite(end) || end <= start)
                continue;

            segments.Add(fields[0]);
            seconds += end - start;
            if (seconds >= 30)
                break;
        }
        if (segments.Count == 0)
            throw new IOException("The replay buffer is warming up. Try again in a few seconds.");

        Directory.CreateDirectory(snapshot);
        segments.Reverse();
        var list = new List<string> { "ffconcat version 1.0" };
        for (int i = 0; i < segments.Count; i++)
        {
            string part = $"part-{i:00}.mkv";
            File.Copy(Path.Combine(source, segments[i]), Path.Combine(snapshot, part));
            list.Add($"file '{part}'");
        }
        File.WriteAllLines(Path.Combine(snapshot, "clip.ffconcat"), list);
    }

    private static void RemoveReplayDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
