using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private const string RealEsrganPathSetting = "realEsrganPath";
    private string upscalerPath;
    private CancellationTokenSource upscaleCancellation;
    private Task upscaleTask;

    private void AddUpscaleOptions(ContextMenu menu, Int32Rect crop)
    {
        string area = crop.IsEmpty ? "" : " zoomed area";
        var fast = new MenuItem { Header = $"Fast resize{area}… (.mp4)" };
        fast.Click += (_, _) => upscaleTask = ExportUpscaleAsync(crop, useAi: false);
        var ai = new MenuItem { Header = $"AI upscale{area}… (.mp4)" };
        ai.Click += (_, _) => upscaleTask = ExportUpscaleAsync(crop, useAi: true);
        menu.Items.Add(fast);
        menu.Items.Add(ai);
    }

    private async Task ExportUpscaleAsync(Int32Rect crop, bool useAi)
    {
        if (closing || !ready || exportingSpan || mediaAnalysis == null)
            return;

        long start = loopSpan?.PositionMs ?? 0;
        long mediaEnd = (long)Math.Round(MediaDurationSeconds * 1000);
        long end = Math.Min(loopSpan?.EndMs ?? mediaEnd, mediaEnd);
        if (end <= start)
            return;

        string source = mediaPath;
        var mediaToken = mediaAnalysis.Token;
        var options = ChooseUpscaleOptions(crop, useAi);
        if (options == null || mediaToken.IsCancellationRequested)
            return;

        string engine = useAi ? ChooseUpscaler(options) : null;
        if ((useAi && engine == null) || mediaToken.IsCancellationRequested)
            return;

        string name = $"{(useAi ? "ai-upscale" : "resize")}-{options.SizeLabel}";
        var dialog = new SaveFileDialog
        {
            Filter = "MP4 video (*.mp4)|*.mp4", DefaultExt = ".mp4", AddExtension = true,
            FileName = $"{name}{(crop.IsEmpty ? "" : "-crop")}.mp4"
        };
        if (!ShowMediaSaveDialog(dialog, source, SpanExportFolder(source, start, end)) || mediaToken.IsCancellationRequested)
            return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), source, StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "Choose a different filename from the source video.";
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        var token = cancellation.Token;
        upscaleCancellation = cancellation;
        exportingSpan = true;
        ExportSpan.IsEnabled = false;
        CancelUpscale.IsEnabled = true;
        CancelUpscale.Visibility = Visibility.Visible;
        Status.Text = "Preparing upscale export…";
        ShowBar();
        try
        {
            var progress = new Progress<string>(message =>
            {
                if (upscaleCancellation == cancellation && !token.IsCancellationRequested)
                    Status.Text = message;
            });
            await Task.Run(() => Ffmpeg.ExportUpscaledAsync(source, start, end, dialog.FileName,
                crop, engine, options, progress, token), token);
            if (!mediaToken.IsCancellationRequested)
            {
                lastUpscalePath = dialog.FileName;
                lastExportPath = dialog.FileName;
                RevealExport.Visibility = Visibility.Visible;
                Status.Text = $"Saved {Path.GetFileName(lastExportPath)}";
                ShowBar();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!mediaToken.IsCancellationRequested)
                Status.Text = "Upscale export cancelled.";
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            if (!mediaToken.IsCancellationRequested)
                Status.Text = error is Win32Exception ? "Could not start an export tool. Check FFmpeg, FFprobe, and Real-ESRGAN." : error.Message;
        }
        finally
        {
            upscaleCancellation = null;
            exportingSpan = false;
            ExportSpan.IsEnabled = true;
            CancelUpscale.Visibility = Visibility.Collapsed;
        }
    }

    private Ffmpeg.UpscaleOptions ChooseUpscaleOptions(Int32Rect crop, bool useAi)
    {
        var size = new ComboBox();
        size.Items.Add("1080p (fit to frame)");
        size.Items.Add("2× source size");
        size.Items.Add("4× source size");
        size.SelectedIndex = 0;

        var model = new ComboBox();
        model.Items.Add("General footage (slower)");
        model.Items.Add("Animation (faster)");
        model.SelectedIndex = 0;

        var sharpen = new CheckBox { Content = "Light sharpening", Margin = new Thickness(0, 12, 0, 0) };
        var next = new Button { Content = "Continue", IsDefault = true, MinWidth = 82, Padding = new Thickness(8, 4, 8, 4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        buttons.Children.Add(next);
        buttons.Children.Add(cancel);

        var content = new StackPanel { Margin = new Thickness(14) };
        content.Children.Add(new Label { Content = "Output size", Target = size });
        content.Children.Add(size);
        if (useAi)
        {
            content.Children.Add(new Label { Content = "AI model", Target = model, Margin = new Thickness(0, 6, 0, 0) });
            content.Children.Add(model);
        }
        content.Children.Add(sharpen);
        content.Children.Add(buttons);

        string title = useAi ? "AI upscale" : "Fast resize";
        var dialog = new Window
        {
            Owner = this, Title = crop.IsEmpty ? title : $"{title} zoomed area", Width = 340,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = content
        };
        next.Click += (_, _) => dialog.DialogResult = true;
        ApplyDialogTheme(dialog);
        if (dialog.ShowDialog() != true)
            return null;

        return new Ffmpeg.UpscaleOptions((Ffmpeg.UpscaleSize)size.SelectedIndex,
            (Ffmpeg.UpscaleModel)model.SelectedIndex, sharpen.IsChecked == true);
    }

    private string ChooseUpscaler(Ffmpeg.UpscaleOptions options)
    {
        if (Ffmpeg.HasUpscaleModel(upscalerPath, options))
            return upscalerPath;

        foreach (string folder in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "upscale") })
        {
            string candidate = Path.Combine(folder, Ffmpeg.UpscalerExecutable);
            if (Ffmpeg.HasUpscaleModel(candidate, options))
                return upscalerPath = candidate;
        }

        var picker = new OpenFileDialog
        {
            Title = "Choose Real-ESRGAN from its extracted Windows folder",
            FileName = Ffmpeg.UpscalerExecutable,
            Filter = $"Real-ESRGAN ({Ffmpeg.UpscalerExecutable})|{Ffmpeg.UpscalerExecutable}"
        };
        if (picker.ShowDialog(this) != true)
            return null;
        if (Ffmpeg.HasUpscaleModel(picker.FileName, options))
        {
            upscalerPath = picker.FileName;
            try
            {
                SaveUpscalerPath(SettingsPath, upscalerPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                MessageBox.Show(this, "Real-ESRGAN is ready for this window. PocketPlayer could not save its path in settings.json.",
                    "AI upscale", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return upscalerPath;
        }

        Status.Text = $"Extract the whole Real-ESRGAN Windows ZIP, including {options.ModelFile} in the models folder.";
        ShowBar();
        return null;
    }

    private static void SaveUpscalerPath(string settingsFile, string executable)
    {
        JsonObject settings;
        try
        {
            settings = JsonNode.Parse(File.ReadAllText(settingsFile)) as JsonObject
                ?? throw new JsonException("Expected a settings object.");
        }
        catch (FileNotFoundException)
        {
            settings = new JsonObject();
        }
        settings[RealEsrganPathSetting] = executable;

        string temporary = settingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, settings.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
            }) + Environment.NewLine);
            File.Move(temporary, settingsFile, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void CancelUpscaleClick(object sender, RoutedEventArgs e)
    {
        CancelUpscale.IsEnabled = false;
        upscaleCancellation?.Cancel();
        Status.Text = "Cancelling upscale export…";
    }
}
