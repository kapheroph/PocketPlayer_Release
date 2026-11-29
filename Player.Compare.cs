using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private string lastUpscalePath;
    private bool comparingUpscale;

    private bool CanCompareUpscale => !closing && !comparingUpscale && ready && Video.HasVideo && mediaAnalysis != null;

    private void CompareUpscaleClick(object sender, RoutedEventArgs e) => CompareUpscale();

    private async void CompareUpscale()
    {
        if (!CanCompareUpscale)
            return;

        comparingUpscale = true;
        string source = mediaPath;
        var token = mediaAnalysis.Token;
        SetPlaying(false);
        var position = DisplayPosition;
        var currentCrop = zoomCrop;
        Video.TryGetVideoSize(out uint width, out uint height);
        var picker = new OpenFileDialog
        {
            Title = "Choose the upscaled version",
            Filter = "Video files (*.mp4;*.mkv;*.mov;*.webm;*.avi)|*.mp4;*.mkv;*.mov;*.webm;*.avi|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(lastUpscalePath ?? source),
            FileName = File.Exists(lastUpscalePath) ? Path.GetFileName(lastUpscalePath) : ""
        };
        try
        {
            if (picker.ShowDialog(this) != true || token.IsCancellationRequested)
                return;
            if (string.Equals(picker.FileName, source, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Choose the exported version of the current video.", "Compare upscale");
                return;
            }

            var alignment = await LoadComparisonAlignmentAsync(picker.FileName, token);
            if (token.IsCancellationRequested)
                return;
            if (alignment == null)
                alignment = AskComparisonAlignment(position, currentCrop);
            if (alignment == null || token.IsCancellationRequested)
                return;

            if (position.TotalMilliseconds < alignment.StartMs || position.TotalMilliseconds >= alignment.EndMs)
            {
                MessageBox.Show(this, "Pause within the exported section and try Compare upscale again.", "Compare upscale");
                return;
            }

            lastUpscalePath = picker.FileName;
            var view = ComparisonView(currentCrop, alignment.Crop, width, height);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            var comparisonToken = lifetime.Token;
            var dialog = new UpscaleCompareWindow { Owner = this };
            ApplyDialogTheme(dialog);
            dialog.SaveFrame = (frame, crop) => SaveComparisonFrameAsync(dialog, source, picker.FileName, frame, crop, comparisonToken);
            dialog.ReadText = frame =>
            {
                if (comparisonToken.IsCancellationRequested)
                    return;
                var ocr = new SpanOcrWindow(frame.Image, frame.Position, comparisonToken) { Owner = dialog };
                ApplyDialogTheme(ocr);
                ocr.ShowDialog();
            };
            double[] comparisonTimes = frameTimes;
            dialog.ReadStep = async (current, direction) =>
            {
                comparisonTimes ??= await Ffmpeg.ReadFrameTimesAsync(source, comparisonToken);
                comparisonToken.ThrowIfCancellationRequested();
                var target = ComparisonStepTarget(comparisonTimes, current, direction, alignment);
                return target.HasValue
                    ? await ReadComparisonPairAsync(source, picker.FileName, target.Value, alignment, comparisonToken, stepping: true)
                    : null;
            };
            Task loading = Task.CompletedTask;
            dialog.Loaded += (_, _) => loading = LoadComparisonFramesAsync(
                dialog, source, picker.FileName, position, alignment, view, comparisonToken);
            dialog.ShowDialog();
            lifetime.Cancel();
            await loading;
            if (dialog.JumpPosition is TimeSpan jump && !token.IsCancellationRequested && ready)
                JumpToPausedPosition(jump, alignToFrame: true);
        }
        finally
        {
            comparingUpscale = false;
            if (!closing)
                VideoOverlay.Focus();
        }
    }

    private async Task SaveComparisonFrameAsync(UpscaleCompareWindow owner, string source, string export,
        UpscaleCompareWindow.SelectedFrame frame, bool crop, CancellationToken token)
    {
        string version = frame.IsUpscale ? "upscale" : "original";
        var dialog = new SaveFileDialog
        {
            Filter = "PNG image (*.png)|*.png", DefaultExt = ".png", AddExtension = true,
            FileName = $"{version}-{FileTimestamp(frame.Position)}{(crop ? "-crop" : "")}.png"
        };
        try
        {
            if (token.IsCancellationRequested ||
                !ShowMediaSaveDialog(dialog, source, Path.Combine(AnnotationStore.MediaFolder(source), "snapshots"), owner) ||
                token.IsCancellationRequested)
                return;

            string destination = Path.GetFullPath(dialog.FileName);
            if (string.Equals(destination, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(destination, export, StringComparison.OrdinalIgnoreCase))
            {
                owner.SetMessage("Choose a different filename from either video.");
                return;
            }

            await Task.Run(() =>
            {
                string temporary = Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.png");
                try
                {
                    FrameImage.WritePng(frame.Image, temporary);
                    token.ThrowIfCancellationRequested();
                    File.Move(temporary, destination, overwrite: true);
                }
                finally
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }, token);
            if (token.IsCancellationRequested)
                return;

            lastExportPath = destination;
            RevealExport.Visibility = Visibility.Visible;
            Status.Text = $"Saved {Path.GetFileName(destination)}";
            owner.SetMessage(Status.Text);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
                owner.SetMessage($"Could not save the frame. {error.Message}");
        }
    }

    private static async Task<Ffmpeg.UpscaleAlignment> LoadComparisonAlignmentAsync(string file, CancellationToken token)
    {
        try
        {
            return await Ffmpeg.ReadUpscaleAlignmentAsync(file, token);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }

    private Ffmpeg.UpscaleAlignment AskComparisonAlignment(TimeSpan position, Int32Rect currentCrop)
    {
        var offset = new TextBox
        {
            Text = Format(TimeSpan.FromMilliseconds(loopSpan?.PositionMs ?? 0)),
            Margin = new Thickness(0, 6, 0, 8), MinWidth = 180
        };
        var crop = new CheckBox
        {
            Content = "Export uses the current zoomed crop",
            Visibility = currentCrop.IsEmpty ? Visibility.Collapsed : Visibility.Visible,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var button = new Button
        {
            Content = "Compare", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 88
        };
        var caption = new Label { Content = "Where does the export start in the original?", Target = offset, Padding = new Thickness(0) };
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.LightSalmon, Margin = new Thickness(0, 0, 0, 6) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(caption);
        panel.Children.Add(offset);
        panel.Children.Add(crop);
        panel.Children.Add(error);
        panel.Children.Add(button);
        var dialog = new Window
        {
            Title = "Align export", Owner = this, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize
        };
        ApplyDialogTheme(dialog);
        dialog.Loaded += (_, _) => { offset.Focus(); offset.SelectAll(); };
        Ffmpeg.UpscaleAlignment alignment = null;
        button.Click += (_, _) =>
        {
            if (!TryParseTimestamp(offset.Text, out double seconds) || seconds > position.TotalSeconds)
            {
                error.Text = $"Enter a time from 0:00.000 to {Format(position)}.";
                return;
            }
            alignment = new Ffmpeg.UpscaleAlignment((long)Math.Round(seconds * 1000), null,
                crop.IsChecked == true ? currentCrop : Int32Rect.Empty);
            dialog.DialogResult = true;
        };
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Escape)
                dialog.Close();
        };
        return dialog.ShowDialog() == true ? alignment : null;
    }

    private static Rect ComparisonView(Int32Rect current, Int32Rect exported, uint width, uint height)
    {
        if (current.IsEmpty || (exported.IsEmpty && (width == 0 || height == 0)))
            return Rect.Empty;
        var bounds = exported.IsEmpty
            ? new Rect(0, 0, width, height)
            : new Rect(exported.X, exported.Y, exported.Width, exported.Height);
        var visible = Rect.Intersect(bounds, new Rect(current.X, current.Y, current.Width, current.Height));
        return visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0 ? Rect.Empty : new Rect(
            (visible.X - bounds.X) / bounds.Width, (visible.Y - bounds.Y) / bounds.Height,
            visible.Width / bounds.Width, visible.Height / bounds.Height);
    }

    private static async Task LoadComparisonFramesAsync(UpscaleCompareWindow dialog, string source,
        string export, TimeSpan target, Ffmpeg.UpscaleAlignment alignment, Rect view, CancellationToken token)
    {
        try
        {
            var pair = await ReadComparisonPairAsync(source, export, target, alignment, token);
            if (!token.IsCancellationRequested)
                dialog.ShowFrames(pair, view);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                dialog.SetMessage(error switch
                {
                    Win32Exception => "FFmpeg is required to read comparison frames.",
                    OperationCanceledException => "Reading the frames timed out.",
                    _ => error.Message
                });
        }
    }

    private static TimeSpan? ComparisonStepTarget(double[] times, TimeSpan current, int direction,
        Ffmpeg.UpscaleAlignment alignment)
    {
        // FFprobe rounds timestamps to microseconds. Match that rounding to the decoded frame.
        double seconds = current.TotalSeconds;
        int index = Array.BinarySearch(times, seconds);
        if (index < 0)
        {
            int next = ~index;
            index = next < times.Length && times[next] - seconds <= 0.000002 ? next : next - 1;
        }
        int target = index + direction;
        if (target < 0 || target >= times.Length)
            return null;

        double targetMs = times[target] * 1000;
        if (targetMs < alignment.StartMs - 0.002 || targetMs >= alignment.EndMs)
            return null;

        return TimeSpan.FromSeconds(times[target]);
    }

    private static async Task<UpscaleCompareWindow.FramePair> ReadComparisonPairAsync(string source, string export,
        TimeSpan target, Ffmpeg.UpscaleAlignment alignment, CancellationToken token, bool stepping = false)
    {
        var seek = stepping ? TimeSpan.FromSeconds(Math.Max(0, target.TotalSeconds - 0.000002)) : target;
        var original = await Ffmpeg.ReadComparisonFrameAsync(source, seek, token, alignment.Crop, atOrBefore: !stepping);
        if (original.Position.TotalMilliseconds < alignment.StartMs)
            original = await Ffmpeg.ReadComparisonFrameAsync(source, TimeSpan.FromMilliseconds(alignment.StartMs),
                token, alignment.Crop);
        if (original.Position.TotalMilliseconds >= alignment.EndMs)
            throw new IOException("There is no matching source frame before the end of this export.");
        if (stepping && Math.Abs((original.Position - target).Ticks) > 20)
            throw new IOException("Could not read the adjacent source frame.");

        // Round down slightly so a fractional frame timestamp does not select the following frame.
        var relative = TimeSpan.FromMilliseconds(Math.Max(0, original.Position.TotalMilliseconds - alignment.StartMs - 0.5));
        var upscale = await Ffmpeg.ReadComparisonFrameAsync(export, relative, token);
        return new UpscaleCompareWindow.FramePair(original.Image, upscale.Image, original.Position, Format(original.Position));
    }
}
