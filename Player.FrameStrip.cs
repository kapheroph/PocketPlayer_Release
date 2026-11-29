using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

public partial class Player
{
    private bool CanShowFrameStrip => !closing && ready && Seek.IsEnabled && Video.HasVideo && mediaAnalysis != null;

    private void ShowFrameStripClick(object sender, RoutedEventArgs e) => ShowFrameStrip();

    private void ShowFrameStrip()
    {
        if (!CanShowFrameStrip)
            return;

        SetPlaying(false);
        HideSeekPreview();
        var position = DisplayPosition;
        var source = mediaPath;
        var mediaToken = mediaAnalysis.Token;
        var timestamps = frameTimes;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        var token = lifetime.Token;

        var message = new TextBlock { Text = "Reading frame timestamps…", Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        var frames = new WrapPanel();
        var scroll = new ScrollViewer
        {
            Content = frames, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(message, Dock.Top);
        panel.Children.Add(message);
        panel.Children.Add(scroll);
        var dialog = new Window
        {
            Title = "Frames around the playhead", Owner = this, Width = 980, Height = 320,
            MinWidth = 350, MinHeight = 220, Content = panel, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        ApplyDialogTheme(dialog);
        TimeSpan? selected = null;
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
                dialog.Close();
        };
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                var times = timestamps ?? await Ffmpeg.ReadFrameTimesAsync(source, token);
                token.ThrowIfCancellationRequested();
                frameTimes ??= times;
                times = frameTimes;

                const int count = 7;
                int center = Math.Clamp(FrameIndex(position.TotalSeconds), 0, times.Length - 1);
                int first = Math.Clamp(center - count / 2, 0, Math.Max(0, times.Length - count));
                int end = Math.Min(times.Length, first + count);

                message.Text = "Loading thumbnails…";
                for (int index = first; index < end; index++)
                {
                    double seconds = times[index];
                    var time = TimeSpan.FromSeconds(seconds);
                    var preview = new Image { Width = 124, Height = 74 };
                    var label = new TextBlock
                    {
                        Text = index == center ? $"{Format(time)} · Current" : Format(time),
                        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0)
                    };
                    var card = new StackPanel();
                    card.Children.Add(preview);
                    card.Children.Add(label);
                    var button = new Button { Content = card, IsEnabled = false, ToolTip = $"Jump to {Format(time)}" };
                    button.Click += (_, _) => { selected = time; dialog.DialogResult = true; };
                    frames.Children.Add(button);
                }

                int loaded = 0;
                for (int index = first; index < end; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var button = (Button)frames.Children[index - first];
                    var card = (StackPanel)button.Content;
                    try
                    {
                        var bytes = await Ffmpeg.ReadPreviewAsync(source, times[index], token, indexedFrame: true);
                        token.ThrowIfCancellationRequested();
                        using var stream = new MemoryStream(bytes);
                        ((Image)card.Children[0]).Source = BitmapFrame.Create(stream,
                            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        button.IsEnabled = true;
                        loaded++;
                    }
                    catch (Exception error) when (!token.IsCancellationRequested &&
                        (error is IOException or OperationCanceledException or NotSupportedException))
                    {
                        button.ToolTip = "Thumbnail unavailable.";
                    }
                }

                message.Text = loaded > 0 ? "Select a frame to jump to it." : "Could not load any thumbnails.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or
                JsonException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested)
                    message.Text = error is Win32Exception ? "The frame strip needs FFmpeg and FFprobe."
                        : error is OperationCanceledException ? "Reading the frame timestamps timed out."
                        : "Could not read the frame timestamps.";
            }
        };

        if (dialog.ShowDialog() == true && selected is TimeSpan target && !mediaToken.IsCancellationRequested && ready)
            JumpToPausedPosition(target, alignToFrame: true);
        else if (!closing)
            VideoOverlay.Focus();
    }
}
