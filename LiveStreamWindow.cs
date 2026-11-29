using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PocketPlayer;

internal sealed partial class LiveStreamWindow : Window
{
    private readonly LibVlcPlayback video = new() { IsMuted = true };
    private readonly TextBlock status = new() { Text = "Opening stream…", TextWrapping = TextWrapping.Wrap };
    private readonly Button record = new() { Content = "Record", IsEnabled = false };
    private readonly Button stop = new() { Content = "Stop recording", IsEnabled = false };
    private readonly Button open = new() { Content = "Open recording", IsEnabled = false };
    private readonly CancellationTokenSource resolveCancellation = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly string folder;
    private Task resolving;
    private Task recording;
    private Process capture;
    private StreamInput input;
    private string saved;
    private bool closing;
    private bool closed;

    internal string RecordingToOpen { get; private set; }

    private sealed record StreamInput(Uri Url, Dictionary<string, string> Headers)
    {
        internal string Header(string name) => Headers.TryGetValue(name, out string value) ? value : null;
    }

    internal LiveStreamWindow(string link, string folder)
    {
        this.folder = folder;
        Title = "Watch Live";
        Width = 820;
        Height = 500;
        MinWidth = 500;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var mute = new CheckBox { Content = "Mute", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        mute.Checked += (_, _) => video.IsMuted = true;
        mute.Unchecked += (_, _) => video.IsMuted = false;
        foreach (var button in new[] { record, stop, open })
        {
            button.Padding = new Thickness(8, 4, 8, 4);
            button.Margin = new Thickness(0, 0, 8, 6);
            buttons.Children.Add(button);
        }
        buttons.Children.Add(mute);
        var replayControls = new StackPanel { Orientation = Orientation.Horizontal };
        replayEnabled.Margin = new Thickness(0, 0, 8, 0);
        replayEnabled.VerticalAlignment = VerticalAlignment.Center;
        replayControls.Children.Add(replayEnabled);
        replayControls.Children.Add(saveReplay);
        replayEnabled.Checked += (_, _) => replayBufferTask = BufferReplayAsync();
        replayEnabled.Unchecked += (_, _) => replayCancellation?.Cancel();
        saveReplay.Click += (_, _) => replaySaveTask = SaveReplayAsync();
        var controls = new StackPanel { Margin = new Thickness(10) };
        controls.Children.Add(buttons);
        controls.Children.Add(replayControls);
        controls.Children.Add(replayStatus);
        controls.Children.Add(status);
        var layout = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        layout.Children.Add(controls);
        layout.Children.Add(video);
        Content = layout;

        record.Click += (_, _) => ChooseRecording();
        stop.Click += async (_, _) => await StopRecordingAsync();
        open.Click += (_, _) =>
        {
            RecordingToOpen = saved;
            Close();
        };
        Loaded += (_, _) =>
        {
            if (resolving == null)
                resolving = OpenStreamAsync(link);
        };
        timer.Tick += (_, _) =>
        {
            RefreshReplayControls();
            switch (video.Poll())
            {
                case PlaybackNotice.Ready:
                    if (capture == null) status.Text = "Playing stream.";
                    break;
                case PlaybackNotice.Ended:
                case PlaybackNotice.Error:
                    status.Text = capture == null
                        ? "Playback ended or the stream could not be played."
                        : "Playback stopped. Recording is still active.";
                    break;
            }
        };
    }

    private async Task OpenStreamAsync(string link)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(resolveCancellation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            input = await ResolveStreamAsync(new Uri(link), timeout.Token);
            if (closing)
                return;
            video.OpenStream(input.Url, input.Header("User-Agent"), input.Header("Referer"));
            video.Play();
            record.IsEnabled = true;
            replayEnabled.IsEnabled = true;
            timer.Start();
        }
        catch (OperationCanceledException)
        {
            if (!closing) status.Text = "Opening the stream timed out.";
        }
        catch (Win32Exception)
        {
            if (!closing) status.Text = "Put yt-dlp.exe beside PocketPlayer.exe or on PATH.";
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            if (!closing) status.Text = "Could not resolve a playable stream from this link.";
        }
    }

    private static async Task<StreamInput> ResolveStreamAsync(Uri uri, CancellationToken token)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mpd")
            return new StreamInput(uri, headers);

        var start = Tool("yt-dlp.exe", "--ignore-config", "--no-playlist", "--playlist-items", "1",
            "--js-runtimes", "node", "--socket-timeout", "15", "-f", "best", "--dump-json", "--", uri.AbsoluteUri);
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        await errors;
        string json = (await output).Trim();
        if (process.ExitCode != 0 || json.Length == 0)
            throw new IOException();

        using var document = JsonDocument.Parse(json);
        var data = document.RootElement;
        if (!data.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var stream) ||
            stream.Scheme is not ("http" or "https") || stream.UserInfo.Length != 0)
            throw new IOException();

        if (data.TryGetProperty("http_headers", out var values) && values.ValueKind == JsonValueKind.Object)
        {
            foreach (var header in values.EnumerateObject())
            {
                if (header.Value.ValueKind == JsonValueKind.String &&
                    header.Name.Length > 0 && header.Name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') &&
                    header.Value.GetString() is string value && value.All(ch => !char.IsControl(ch)))
                    headers[header.Name] = value;
            }
        }
        return new StreamInput(stream, headers);
    }

    private static ProcessStartInfo Tool(string filename, params string[] arguments)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, filename);
        var start = new ProcessStartInfo(File.Exists(bundled) ? bundled : filename)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    private ProcessStartInfo StreamCapture()
    {
        var start = Tool("ffmpeg.exe", "-hide_banner", "-loglevel", "error", "-n", "-rw_timeout", "10000000");
        if (input.Headers.Count > 0)
        {
            start.ArgumentList.Add("-headers");
            start.ArgumentList.Add(string.Concat(input.Headers.Select(pair => $"{pair.Key}: {pair.Value}\r\n")));
        }
        foreach (string argument in new[] { "-i", input.Url.AbsoluteUri, "-map", "0:v:0?", "-map", "0:a:0?", "-c", "copy" })
            start.ArgumentList.Add(argument);
        return start;
    }

    private void ChooseRecording()
    {
        if (closing || input == null || capture != null)
            return;

        var dialog = new SaveFileDialog
        {
            Filter = "Matroska video (*.mkv)|*.mkv", DefaultExt = ".mkv", AddExtension = true,
            FileName = $"Live recording {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mkv"
        };
        try
        {
            Directory.CreateDirectory(folder);
            dialog.InitialDirectory = folder;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        if (dialog.ShowDialog(this) == true)
            recording = RecordAsync(dialog.FileName);
    }

    private async Task RecordAsync(string destination)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(destination), $"PocketPlayer-recording-{Guid.NewGuid():N}.mkv");
        record.IsEnabled = false;
        open.IsEnabled = false;
        saved = null;
        try
        {
            var start = StreamCapture();
            start.RedirectStandardInput = true;
            foreach (string argument in new[] { "-f", "matroska", temporary })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            capture = process;
            stop.IsEnabled = true;
            status.Text = "Recording live stream…";
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await errors;
            if (process.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new IOException("Recording ended before FFmpeg could finish the file.");

            File.Move(temporary, destination, overwrite: true);
            saved = destination;
            status.Text = $"Saved {Path.GetFileName(destination)}";
        }
        catch (Win32Exception)
        {
            status.Text = "Put ffmpeg.exe beside PocketPlayer.exe or on PATH.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = File.Exists(temporary)
                ? $"{error.Message} Capture left at {temporary}"
                : error.Message;
        }
        finally
        {
            capture = null;
            record.IsEnabled = !closing;
            stop.IsEnabled = false;
            open.IsEnabled = !closing && saved != null;
        }
    }

    private async Task StopRecordingAsync()
    {
        var process = capture;
        if (process == null || !stop.IsEnabled)
            return;

        stop.IsEnabled = false;
        status.Text = "Finishing recording…";
        try
        {
            await process.StandardInput.WriteLineAsync("q");
            await process.StandardInput.FlushAsync();
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }

        if (await Task.WhenAny(recording, Task.Delay(TimeSpan.FromSeconds(15))) != recording)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
        await recording;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || closed)
            return;
        e.Cancel = true;
        if (closing)
            return;

        closing = true;
        IsEnabled = false;
        timer.Stop();
        resolveCancellation.Cancel();
        replayCancellation?.Cancel();
        // Let the first Closing event unwind before calling Close again.
        await Task.Yield();
        await StopRecordingAsync();
        if (replayBufferTask != null)
            await replayBufferTask;
        if (replaySaveTask != null)
            await replaySaveTask;
        if (recording != null)
            await recording;
        if (resolving != null)
            await resolving;
        await video.StopForCloseAsync();
        video.Dispose();
        resolveCancellation.Dispose();
        closed = true;
        Close();
    }
}
