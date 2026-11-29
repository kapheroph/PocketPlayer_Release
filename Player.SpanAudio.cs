using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private async void ListenToSpanClick(object sender, RoutedEventArgs e)
    {
        if (closing || !ready || loopSpan?.EndMs is not long end)
            return;

        long start = loopSpan.PositionMs;
        end = Math.Min(end, (long)Math.Round(MediaDurationSeconds * 1000));
        if (end <= start)
            return;

        string source = mediaPath;
        SetPlaying(false);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(mediaAnalysis.Token);
        var preview = new MediaPlayer { Volume = Volume.Value };
        string folder = Path.Combine(Path.GetTempPath(), $"PocketPlayer-listen-{Guid.NewGuid():N}");
        var panel = new StackPanel { Margin = new Thickness(16) };
        var gain = AddAudioSlider(panel, "Boost (dB)", 0, 36, 12);
        var bass = AddAudioSlider(panel, "Bass (dB)", -18, 6, -6);
        var presence = AddAudioSlider(panel, "Speech clarity (dB)", 0, 12, 3);
        var outputVolume = AddAudioSlider(panel, "Playback volume (%)", 0, 100, Volume.Value * 100, "0");
        outputVolume.ValueChanged += (_, args) => preview.Volume = args.NewValue / 100;
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Height = 44, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(feedback);

        var play = new Button { Content = "Apply and listen", Padding = new Thickness(10, 4, 10, 4), IsDefault = true };
        var stop = new Button { Content = "Stop", Padding = play.Padding, Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        var export = new Button { Content = "Export WAV", Padding = play.Padding, Margin = stop.Margin };
        var close = new Button { Content = "Close", Padding = play.Padding, Margin = stop.Margin, IsCancel = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(play);
        actions.Children.Add(stop);
        actions.Children.Add(export);
        actions.Children.Add(close);
        panel.Children.Add(actions);

        var speechActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6) };
        var transcribe = new Button { Content = "Transcribe", Padding = play.Padding };
        var translate = new Button { Content = "Translate to English", Padding = play.Padding, Margin = stop.Margin };
        var setup = new Button { Content = "Whisper setup.", Padding = play.Padding, Margin = stop.Margin };
        speechActions.Children.Add(transcribe);
        speechActions.Children.Add(translate);
        speechActions.Children.Add(setup);
        panel.Children.Add(speechActions);

        var transcriptLabel = new Label { Content = "Speech result", Padding = new Thickness(0, 2, 0, 2) };
        var transcript = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6)
        };
        transcriptLabel.Target = transcript;
        panel.Children.Add(transcriptLabel);
        panel.Children.Add(transcript);

        var dialog = new Window
        {
            Owner = this, Title = "Listen to span", Content = panel, Width = 440,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        Task rendering = Task.CompletedTask;
        CancellationTokenSource preparation = null;
        SpanSpeech speechEngine = SpanSpeech.Load();
        string currentFile = null;
        play.Click += (_, _) => rendering = ApplyAsync();
        setup.Click += (_, _) => ConfigureWhisper();
        transcribe.Click += (_, _) => StartSpeech(translateToEnglish: false);
        translate.Click += (_, _) => StartSpeech(translateToEnglish: true);
        export.Click += (_, _) =>
        {
            var save = new SaveFileDialog
            {
                Filter = "WAV audio (*.wav)|*.wav",
                DefaultExt = ".wav",
                AddExtension = true,
                FileName = "span-audio.wav"
            };
            if (!ShowMediaSaveDialog(save, source, SpanExportFolder(source, start, end), owner: dialog) ||
                lifetime.IsCancellationRequested)
                return;

            if (string.Equals(Path.GetFullPath(save.FileName), source, StringComparison.OrdinalIgnoreCase))
            {
                feedback.Text = "Choose a different filename from the source media.";
                return;
            }

            rendering = ApplyAsync(save.FileName);
        };
        stop.Click += (_, _) =>
        {
            preparation?.Cancel();
            preview.Close();
            stop.IsEnabled = false;
            feedback.Text = "Stopped.";
        };
        preview.MediaEnded += (_, _) =>
        {
            stop.IsEnabled = false;
            feedback.Text = "Finished. Adjust the sliders and listen again.";
        };
        preview.MediaFailed += (_, _) =>
        {
            stop.IsEnabled = false;
            feedback.Text = "Windows could not play the preview audio.";
        };

        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            lifetime.Cancel();
            preview.Close();
            await rendering;
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!closing)
                VideoOverlay.Focus();
        }

        void ConfigureWhisper()
        {
            feedback.Text = "Select whisper-cli.exe from an extracted whisper.cpp release.";
            var executable = new OpenFileDialog
            {
                Title = "Select whisper-cli.exe",
                Filter = "Whisper CLI (whisper-cli.exe)|whisper-cli.exe",
                CheckFileExists = true
            };
            var model = new OpenFileDialog
            {
                Title = "Select a multilingual Whisper model (such as ggml-small.bin)",
                Filter = "Whisper GGML model (*.bin)|*.bin",
                CheckFileExists = true
            };
            if (speechEngine?.IsAvailable == true)
            {
                executable.InitialDirectory = Path.GetDirectoryName(speechEngine.Executable);
                model.InitialDirectory = Path.GetDirectoryName(speechEngine.Model);
            }
            if (executable.ShowDialog(dialog) != true || model.ShowDialog(dialog) != true)
            {
                feedback.Text = "Whisper setup cancelled.";
                return;
            }
            if (Path.GetFileName(model.FileName).Contains(".en", StringComparison.OrdinalIgnoreCase))
            {
                feedback.Text = "Choose a multilingual model, such as ggml-small.bin.";
                return;
            }

            speechEngine = new SpanSpeech(executable.FileName, model.FileName);
            try
            {
                speechEngine.Save();
                feedback.Text = "Whisper is ready.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                feedback.Text = "Whisper is ready for this window. PocketPlayer could not save its paths.";
            }
        }

        void StartSpeech(bool translateToEnglish)
        {
            if (speechEngine?.IsAvailable != true)
            {
                feedback.Text = "Use Whisper setup to select whisper-cli.exe and a multilingual model.";
                return;
            }
            rendering = ApplyAsync(speech: speechEngine, translateToEnglish: translateToEnglish);
        }

        async Task ApplyAsync(string destination = null, SpanSpeech speech = null, bool translateToEnglish = false)
        {
            play.IsEnabled = export.IsEnabled = transcribe.IsEnabled = translate.IsEnabled = setup.IsEnabled = false;
            stop.IsEnabled = true;
            preview.Close();
            if (speech != null)
            {
                transcript.Clear();
                transcriptLabel.Content = translateToEnglish ? "English translation" : "Transcript";
            }
            feedback.Text = destination == null ? "Preparing audio." : "Exporting audio.";
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            preparation = request;
            var token = request.Token;
            string output = Path.Combine(destination == null ? folder : Path.GetDirectoryName(destination),
                $"PocketPlayer-audio-{Guid.NewGuid():N}.wav");
            string filters = FormattableString.Invariant(
                $"bass=g={bass.Value}:f=180,equalizer=f=2300:t=q:w=0.8:g={presence.Value},volume={gain.Value}dB,alimiter=limit=0.89125:level=0:latency=1");
            try
            {
                if (destination == null)
                    Directory.CreateDirectory(folder);
                if (currentFile != null)
                {
                    try { File.Delete(currentFile); }
                    catch (IOException) { }
                }
                currentFile = null;
                string offset = FormattableString.Invariant($"{start / 1000m:0.000}");
                string duration = FormattableString.Invariant($"{(end - start) / 1000m:0.000}");
                var arguments = new List<string>
                {
                    "-v", "error", "-ss", offset, "-i", source, "-t", duration, "-map", "0:a:0",
                    "-vn", "-af", filters, "-c:a", "pcm_s16le"
                };
                if (speech != null)
                    arguments.AddRange(new[] { "-ac", "1", "-ar", "16000" });
                arguments.Add(output);
                var result = await Task.Run(() => Ffmpeg.RunAsync(token, arguments.ToArray()), token);
                token.ThrowIfCancellationRequested();
                if (result.ExitCode != 0 || !File.Exists(output))
                {
                    stop.IsEnabled = false;
                    feedback.Text = "Could not prepare the audio. Check that the video has an audio track.";
                    return;
                }

                if (speech != null)
                {
                    feedback.Text = translateToEnglish ? "Whisper is translating the span." : "Whisper is transcribing the span.";
                    string words = await Task.Run(() => speech.RunAsync(output, translateToEnglish, token), token);
                    token.ThrowIfCancellationRequested();
                    transcript.Text = words;
                    feedback.Text = words.Length == 0 ? "Whisper returned an empty result." : "Finished. Select the text to copy it.";
                    stop.IsEnabled = false;
                }
                else if (destination != null)
                {
                    File.Move(output, destination, overwrite: true);
                    lastExportPath = destination;
                    RevealExport.Visibility = Visibility.Visible;
                    Status.Text = feedback.Text = $"Saved {Path.GetFileName(destination)}";
                    ShowBar();
                    stop.IsEnabled = false;
                }
                else
                {
                    preview.Open(new Uri(output));
                    currentFile = output;
                    preview.Play();
                    feedback.Text = "Playing the processed span.";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                stop.IsEnabled = false;
                feedback.Text = error is Win32Exception ? "FFmpeg is needed to prepare the audio." : error.Message;
            }
            finally
            {
                if (currentFile != output)
                {
                    try { File.Delete(output); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                preparation = null;
                play.IsEnabled = export.IsEnabled = transcribe.IsEnabled = translate.IsEnabled = setup.IsEnabled = true;
            }
        }
    }

    private static Slider AddAudioSlider(Panel panel, string label, double minimum, double maximum, double value,
        string format = "+0;-0;0")
    {
        var slider = new Slider
        {
            Minimum = minimum, Maximum = maximum, Value = value, TickFrequency = 1,
            SmallChange = 1, LargeChange = 3, IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center
        };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var caption = new Label { Content = label, Target = slider, Width = 128 };
        DockPanel.SetDock(caption, Dock.Left);
        row.Children.Add(caption);
        var level = new TextBlock { Width = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        level.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = slider, StringFormat = format });
        DockPanel.SetDock(level, Dock.Right);
        row.Children.Add(level);
        row.Children.Add(slider);
        panel.Children.Add(row);
        return slider;
    }
}

