using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private const string SFaceFilename = "face_recognition_sface_2021dec.onnx";
    private const double MinimumFaceSimilarity = 0.36;
    private const int MaximumFaceMatches = 80;
    private string recognitionModelPath;
    private FaceMatch[] faceSearchMatches = [];
    private FaceMatchMark[] faceMatchMarks = [];
    private sealed record FaceMatchMark(double StartMs, double EndMs, int FrameCount);

    private sealed record FaceMatch(double TimeMs, double Score, BitmapSource Thumbnail);

    private void FindThisFaceClick(object sender, RoutedEventArgs e) => StartFaceSearch(null);

    private void FindFaceFromPhotoClick(object sender, RoutedEventArgs e)
    {
        if (!ready || videoFaceCancellation != null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choose a face reference photo",
            Filter = "Photos|*.jpg;*.jpeg;*.png;*.bmp"
        };
        if (dialog.ShowDialog(this) == true)
            StartFaceSearch(dialog.FileName);
    }

    private void StartFaceSearch(string photo)
    {
        if (closing || !ready || !Seek.IsEnabled || !Video.HasVideo || videoFaceCancellation != null)
            return;

        var mediaToken = mediaAnalysis.Token;
        if (!ChooseFaceDetector(mediaToken))
            return;

        if (!File.Exists(recognitionModelPath))
        {
            recognitionModelPath = new[]
            {
                Path.Combine(Path.GetDirectoryName(faceModelPath), SFaceFilename),
                Path.Combine(AppContext.BaseDirectory, SFaceFilename)
            }.FirstOrDefault(File.Exists);
            if (recognitionModelPath == null)
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Choose the SFace recognition model",
                    Filter = "ONNX models|*.onnx",
                    FileName = SFaceFilename
                };
                if (dialog.ShowDialog(this) != true || mediaToken.IsCancellationRequested)
                    return;
                recognitionModelPath = dialog.FileName;
            }
        }

        SetPlaying(false);
        var frame = spanFrames != null ? spanFrames[spanFrameIndex] : null;
        long duration = (long)Math.Ceiling(MediaDurationSeconds * 1000);
        videoFaceTask = SearchFacesAsync(mediaPath, photo, frame, PlayheadMilliseconds(), duration,
            faceModelPath, recognitionModelPath, (float)FaceConfidence.Value, mediaToken);
    }

    private async Task SearchFacesAsync(string source, string photo, BitmapSource reference, long position,
        long duration, string detector, string recognizer, float confidence, CancellationToken mediaToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        videoFaceCancellation = cancellation;
        var token = cancellation.Token;
        StartVideoFaceScan.IsEnabled = false;
        CancelVideoFaceScan.IsEnabled = true;
        VideoFaceProgress.Value = 0;
        VideoFaceStatus.Text = "Reading reference faces…";
        try
        {
            var references = await Task.Run(async () =>
            {
                if (photo != null)
                {
                    using var stream = File.OpenRead(photo);
                    reference = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    reference.Freeze();
                }
                else if (reference == null)
                {
                    long start = Math.Clamp(position, 0, Math.Max(0, duration - 100));
                    var batch = await Ffmpeg.BufferSpanAsync(source, start, Math.Min(duration, start + 250), token,
                        sampleForDetection: true);
                    reference = batch.Frames[0];
                }

                using var model = new FaceEmbeddingModel(recognizer);
                var faces = new List<(float[] Feature, BitmapSource Thumbnail)>();
                SpanFaceDetector.Detect([reference], detector, confidence, token, (_, image, landmarks, row) =>
                {
                    var face = model.Read(image, landmarks, row);
                    if (face.Feature != null)
                        faces.Add(face);
                });
                return faces;
            }, token);
            token.ThrowIfCancellationRequested();
            if (references.Count == 0)
            {
                VideoFaceStatus.Text = "No face found in the reference. Try a clearer frame or lower the confidence threshold.";
                return;
            }

            int chosen = ShowFaceChoices("Choose a reference face", references.Select((face, index) =>
                (face.Thumbnail, $"Face {index + 1}")).ToArray(), "Search");
            token.ThrowIfCancellationRequested();
            if (chosen < 0)
            {
                VideoFaceStatus.Text = "Face search cancelled.";
                return;
            }

            var progress = new Progress<long>(completed =>
            {
                if (ReferenceEquals(videoFaceCancellation, cancellation) && !token.IsCancellationRequested)
                {
                    VideoFaceProgress.Value = completed * 100.0 / duration;
                    VideoFaceStatus.Text = $"Searching faces · {Format(TimeSpan.FromMilliseconds(completed))} / " +
                        Format(TimeSpan.FromMilliseconds(duration));
                }
            });
            VideoFaceStatus.Text = "Searching faces…";
            var result = await Task.Run(() => ScanForFaceAsync(source, duration, detector, recognizer,
                confidence, references[chosen].Feature, progress, token), token);
            token.ThrowIfCancellationRequested();
            FaceMatch[] matches = result.Matches;
            faceMatchMarks = result.Marks;
            RenderFaceMatchLane();
            VideoFaceProgress.Value = 100;
            VideoFaceStatus.Text = matches.Length == 0 ? "No likely matches found." : $"{result.Marks.Length} timeline markers or spans · {matches.Length} ranked results.";
            faceSearchMatches = matches;
            ShowFaceMatches.IsEnabled = matches.Length > 0;
            if (matches.Length > 0)
                ShowFaceSearchMatches();
        }
        catch (OperationCanceledException)
        {
            if (!mediaToken.IsCancellationRequested && !closing)
                VideoFaceStatus.Text = token.IsCancellationRequested ? "Face search cancelled." : "Face search timed out decoding video.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or
            OpenCvSharp.OpenCVException or DllNotFoundException or EntryPointNotFoundException or
            TypeInitializationException or BadImageFormatException or NotSupportedException or FileFormatException)
        {
            if (!token.IsCancellationRequested && !closing)
                VideoFaceStatus.Text = $"Face search failed: {error.Message}";
        }
        finally
        {
            videoFaceCancellation = null;
            StartVideoFaceScan.IsEnabled = true;
            CancelVideoFaceScan.IsEnabled = false;
        }
    }

    private static async Task<(FaceMatch[] Matches, FaceMatchMark[] Marks)> ScanForFaceAsync(string source, long duration, string detector,
        string recognizer, float confidence, float[] reference, IProgress<long> progress, CancellationToken token)
    {
        using var model = new FaceEmbeddingModel(recognizer);
        var matches = new Dictionary<long, FaceMatch>();
        var marks = new List<FaceMatchMark>();
        var run = new List<double>();
        for (long start = 0; start < duration; )
        {
            token.ThrowIfCancellationRequested();
            long end = Math.Min(duration, start + Ffmpeg.MaxBufferedSpanMs);
            var batch = await Ffmpeg.BufferSpanAsync(source, start, end, token,
                sampleForDetection: true, allowEmpty: true).ConfigureAwait(false);
            var matchedFrames = new bool[batch.Frames.Length];
            if (batch.Frames.Length > 0)
                SpanFaceDetector.Detect(batch.Frames, detector, confidence, token, (index, image, landmarks, row) =>
                {
                    double position = start + batch.Times[index];
                    long second = (long)(position / 1000);
                    double score = 0;
                    var match = model.Read(image, landmarks, row, feature =>
                    {
                        score = FaceEmbeddingModel.Similarity(reference, feature);
                        matchedFrames[index] |= score >= MinimumFaceSimilarity;
                        return score >= MinimumFaceSimilarity &&
                            (!matches.TryGetValue(second, out var previous) || score > previous.Score);
                    });
                    if (match.Thumbnail != null)
                        matches[second] = new FaceMatch(position, score, match.Thumbnail);
                });

            if (matchedFrames.Length == 0)
                FinishRun(start);
            for (int index = 0; index < matchedFrames.Length; index++)
            {
                double time = start + batch.Times[index];
                if (!matchedFrames[index] || (run.Count > 0 && time - run[^1] > 200))
                    FinishRun(time);
                if (matchedFrames[index])
                    run.Add(time);
            }

            foreach (var key in matches.OrderByDescending(pair => pair.Value.Score).Skip(MaximumFaceMatches)
                .Select(pair => pair.Key).ToArray())
                matches.Remove(key);

            progress.Report(end);
            start = end;
        }
        FinishRun(duration);
        return (matches.Values.OrderByDescending(match => match.Score).ThenBy(match => match.TimeMs).ToArray(),
            marks.ToArray());

        void FinishRun(double boundary)
        {
            if (run.Count > 10)
                marks.Add(new FaceMatchMark(run[0], Math.Min(boundary, run[^1] + 100), run.Count));
            else
                foreach (double time in run)
                    marks.Add(new FaceMatchMark(time, time, 1));
            run.Clear();
        }
    }

    private void FaceMatchLaneSizeChanged(object sender, SizeChangedEventArgs e) => RenderFaceMatchLane();
    private void ShowFaceMatchLaneClick(object sender, RoutedEventArgs e) => RenderFaceMatchLane();

    private void RenderFaceMatchLane()
    {
        if (FaceMatchLane == null || Seek == null || ShowFaceMatchLane == null)
            return;

        FaceMatchLane.Children.Clear();
        bool visible = faceMatchMarks.Length > 0 && ShowFaceMatchLane.IsChecked == true;
        FaceMatchLane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        double min = Seek.Minimum * 1000;
        double max = Seek.Maximum * 1000;
        double width = FaceMatchLane.ActualWidth;
        if (!visible || max <= min || width <= 0)
            return;

        foreach (var match in faceMatchMarks)
        {
            if (match.EndMs < min || match.StartMs > max)
                continue;

            double start = TimelinePoint((Math.Max(min, match.StartMs) - min) / (max - min), FaceMatchLane).X;
            double end = TimelinePoint((Math.Min(max, match.EndMs) - min) / (max - min), FaceMatchLane).X;
            bool span = match.FrameCount > 1;
            double size = Math.Clamp(end - start, Math.Min(3, width), width);
            var marker = new Border
            {
                Width = size,
                Height = span ? 7 : 11,
                Background = Brushes.MediumPurple,
                Cursor = Cursors.Hand,
                ToolTip = $"Face match {Format(TimeSpan.FromMilliseconds(match.StartMs))}" +
                    (span ? $" · {match.FrameCount} consecutive scanned frames" : "")
            };
            Canvas.SetLeft(marker, Math.Clamp(span ? start : start - size / 2, 0, width - size));
            Canvas.SetTop(marker, span ? 2 : 0);
            marker.MouseLeftButtonDown += (_, args) =>
            {
                JumpToVideoFace(match.StartMs);
                args.Handled = true;
            };
            FaceMatchLane.Children.Add(marker);
        }
    }

    private void ShowFaceMatchesClick(object sender, RoutedEventArgs e) => ShowFaceSearchMatches();

    private void ShowFaceSearchMatches()
    {
        var matches = faceSearchMatches;
        if (matches.Length == 0)
            return;

        int selected = ShowFaceChoices("Likely face matches", matches.Select(match =>
            (match.Thumbnail, $"{Format(TimeSpan.FromMilliseconds(match.TimeMs))}   ·   Similarity {match.Score:0.00}")).ToArray(), "Jump to match");
        if (selected >= 0 && ReferenceEquals(matches, faceSearchMatches) && !closing)
            JumpToVideoFace(matches[selected].TimeMs);
    }

    private int ShowFaceChoices(string title, (BitmapSource Thumbnail, string Label)[] choices, string action)
    {
        var list = new ListBox { SelectedIndex = -1 };
        foreach (var choice in choices)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = choice.Thumbnail, Width = 72, Height = 72, Margin = new Thickness(0, 2, 10, 2) });
            row.Children.Add(new TextBlock { Text = choice.Label, VerticalAlignment = VerticalAlignment.Center });
            list.Items.Add(row);
        }
        list.SelectedIndex = 0;
        var accept = new Button { Content = action, IsDefault = true, Padding = new Thickness(10, 4, 10, 4) };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(accept, Dock.Bottom);
        panel.Children.Add(accept);
        panel.Children.Add(list);
        var dialog = new Window
        {
            Owner = this, Title = title, Content = panel, Width = 420, Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        accept.Click += (_, _) => dialog.DialogResult = true;
        ApplyDialogTheme(dialog);
        list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem)
                dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? list.SelectedIndex : -1;
    }
}

