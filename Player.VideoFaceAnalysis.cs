using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private CancellationTokenSource videoFaceCancellation;
    private Task videoFaceTask;
    private double[] videoFaceTimes = [];
    private Rect[][] videoFaceBoxes = [];
    private (double Start, double End, int FirstFrame)[] videoFaceRuns = [];

    private void AnalyseFacesClick(object sender, RoutedEventArgs e) =>
        VideoFacePanel.Visibility = Visibility.Visible;

    private void HideVideoFacePanel(object sender, RoutedEventArgs e)
    {
        VideoFacePanel.Visibility = Visibility.Collapsed;
        VideoOverlay.Focus();
    }

    private void ResetVideoFaceAnalysis()
    {
        videoFaceCancellation?.Cancel();
        faceSearchMatches = [];
        faceMatchMarks = [];
        ShowFaceMatches.IsEnabled = false;
        videoFaceRuns = [];
        videoFaceTimes = [];
        videoFaceBoxes = [];
        DrawSpanFaces(force: true);
        VideoFacePanel.Visibility = Visibility.Collapsed;
        VideoFaceProgress.Value = 0;
        VideoFaceStatus.Text = "";
        RefreshVideoFaceResults();
    }

    private void StartVideoFaceScanClick(object sender, RoutedEventArgs e)
    {
        if (closing || !ready || !Seek.IsEnabled || !Video.HasVideo || videoFaceCancellation != null)
            return;

        string source = mediaPath;
        var mediaToken = mediaAnalysis.Token;
        if (!ChooseFaceDetector(mediaToken))
            return;

        long end = (long)Math.Round(MediaDurationSeconds * 1000);
        videoFaceTask = AnalyseVideoFacesAsync(source, faceModelPath, end, (float)FaceConfidence.Value, mediaToken);
    }

    private bool ChooseFaceDetector(CancellationToken mediaToken)
    {
        if (!File.Exists(faceModelPath))
        {
            var picker = new OpenFileDialog
            {
                Title = "Choose the YuNet face detection model",
                Filter = "YuNet ONNX model (*.onnx)|*.onnx",
                FileName = "face_detection_yunet_2023mar.onnx"
            };
            if (picker.ShowDialog(this) != true || mediaToken.IsCancellationRequested)
                return false;
            faceModelPath = picker.FileName;
        }

        return !mediaToken.IsCancellationRequested;
    }

    private void CancelVideoFaceScanClick(object sender, RoutedEventArgs e)
    {
        videoFaceCancellation?.Cancel();
        CancelVideoFaceScan.IsEnabled = false;
        VideoFaceStatus.Text = "Cancelling…";
    }

    private async Task AnalyseVideoFacesAsync(string source, string model, long duration, float scoreThreshold, CancellationToken mediaToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        videoFaceCancellation = cancellation;
        var token = cancellation.Token;
        StartVideoFaceScan.IsEnabled = false;
        CancelVideoFaceScan.IsEnabled = true;
        VideoFaceProgress.Value = 0;
        var elapsed = Stopwatch.StartNew();
        var stageClock = Stopwatch.StartNew();
        string stage = "Preparing scan";
        long completed = 0;
        int batches = 0;

        void UpdateProgress()
        {
            if (token.IsCancellationRequested)
                return;
            double percent = duration > 0 ? completed * 100.0 / duration : 0;
            string eta = batches >= 3 && completed > 0
                ? $" · about {TimeSpan.FromSeconds(Math.Min(TimeSpan.MaxValue.TotalSeconds / 2,
                    elapsed.Elapsed.TotalSeconds * (duration - completed) / completed)):g} remaining" : "";
            VideoFaceProgress.Value = percent;
            VideoFaceStatus.Text = $"{Format(TimeSpan.FromMilliseconds(completed))} / " +
                $"{Format(TimeSpan.FromMilliseconds(duration))} scanned · {percent:0}%{eta}\n" +
                $"{stage} · {stageClock.Elapsed.TotalSeconds:0}s";
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateProgress();
        timer.Start();
        UpdateProgress();

        var times = new List<double>();
        var boxes = new List<Rect[]>();
        try
        {
            for (long start = 0; start < duration;)
            {
                token.ThrowIfCancellationRequested();
                long end = Math.Min(duration, start + Ffmpeg.MaxBufferedSpanMs);
                string range = $"{Format(TimeSpan.FromMilliseconds(start))}–{Format(TimeSpan.FromMilliseconds(end))}";
                stage = $"Decoding frames at {range}";
                stageClock.Restart();
                UpdateProgress();
                var batch = await Task.Run(() => Ffmpeg.BufferSpanAsync(source, start, end, token,
                    sampleForDetection: true, allowEmpty: true), token);

                stage = $"Detecting faces at {range}";
                stageClock.Restart();
                UpdateProgress();
                if (batch.Frames.Length > 0)
                {
                    Rect[][] detections = await Task.Run(() => SpanFaceDetector.Detect(batch.Frames, model, scoreThreshold, token), token);
                    times.AddRange(batch.Times.Select(time => start + time));
                    boxes.AddRange(detections);
                }
                else
                {
                    times.Add(start);
                    boxes.Add([]);
                }

                completed = end;
                batches++;
                start = end;
            }

            var result = await Task.Run(() =>
                (Runs: FindFaceRuns(times, boxes.Select(frame => frame.Length > 0).ToArray(), duration),
                 Times: times.ToArray(), Boxes: boxes.ToArray()), token);
            token.ThrowIfCancellationRequested();
            videoFaceTimes = result.Times;
            videoFaceBoxes = result.Boxes;
            videoFaceRuns = result.Runs;
            DrawSpanFaces(force: true);
            VideoFaceProgress.Value = 100;
            VideoFaceStatus.Text = $"{videoFaceRuns.Length} face detection spans found · {elapsed.Elapsed:g} · threshold {scoreThreshold:0.00}";
            RefreshVideoFaceResults();
        }
        catch (OperationCanceledException)
        {
            if (!mediaToken.IsCancellationRequested && !closing)
                VideoFaceStatus.Text = token.IsCancellationRequested ? "Scan cancelled." : $"Scan timed out while {stage.ToLowerInvariant()}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or
            OpenCvSharp.OpenCVException or DllNotFoundException or EntryPointNotFoundException or
            TypeInitializationException or BadImageFormatException or NotSupportedException or FileFormatException)
        {
            if (!token.IsCancellationRequested && !closing)
                VideoFaceStatus.Text = $"{stage} failed.\n{error.Message}";
        }
        finally
        {
            timer.Stop();
            videoFaceCancellation = null;
            StartVideoFaceScan.IsEnabled = true;
            CancelVideoFaceScan.IsEnabled = false;
        }
    }

    private void RefreshVideoFaceResults()
    {
        bool any = videoFaceRuns.Length > 0;
        FirstVideoFace.IsEnabled = PreviousVideoFace.IsEnabled = NextVideoFace.IsEnabled = any;
        RenderVideoFaceLane();
    }

    private void ShowVideoFaceBoxesClick(object sender, RoutedEventArgs e) => DrawSpanFaces(force: true);

    private void ShowVideoFaceLaneClick(object sender, RoutedEventArgs e) => RenderVideoFaceLane();
    private void VideoFaceLaneSizeChanged(object sender, SizeChangedEventArgs e) => RenderVideoFaceLane();

    private void RenderVideoFaceLane()
    {
        RenderFaceMatchLane();
        VideoFaceLane.Children.Clear();
        bool visible = videoFaceRuns.Length > 0 && ShowVideoFaceLane.IsChecked == true;
        VideoFaceLaneRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        double min = Seek.Minimum * 1000;
        double max = Seek.Maximum * 1000;
        double width = VideoFaceLane.ActualWidth;
        if (!visible || max <= min || width <= 0)
            return;

        foreach (var run in videoFaceRuns)
        {
            if (run.End <= min || run.Start >= max)
                continue;
            double left = TimelinePoint((Math.Max(min, run.Start) - min) / (max - min), VideoFaceLane).X;
            double right = TimelinePoint((Math.Min(max, run.End) - min) / (max - min), VideoFaceLane).X;
            double size = Math.Clamp(right - left, Math.Min(4, width), width);
            var mark = new Border
            {
                Width = size, Height = 8, Background = Brushes.Goldenrod, Cursor = Cursors.Hand,
                ToolTip = $"Face detection {Format(TimeSpan.FromMilliseconds(run.Start))}–{Format(TimeSpan.FromMilliseconds(run.End))}"
            };
            Canvas.SetLeft(mark, Math.Clamp(left, 0, width - size));
            Canvas.SetTop(mark, 2);
            mark.MouseLeftButtonDown += (_, args) =>
            {
                JumpToVideoFace(run.Start);
                args.Handled = true;
            };
            var copy = new MenuItem { Header = "Copy to manual spans" };
            copy.Click += (_, _) => CopyVideoFaceSpan(run.Start, run.End);
            mark.ContextMenu = new ContextMenu();
            mark.ContextMenu.Items.Add(copy);
            VideoFaceLane.Children.Add(mark);
        }
    }

    private void FirstVideoFaceClick(object sender, RoutedEventArgs e)
    {
        if (videoFaceRuns.Length > 0)
            JumpToVideoFace(videoFaceRuns[0].Start);
    }

    private void PreviousVideoFaceClick(object sender, RoutedEventArgs e)
    {
        double position = DisplayPosition.TotalMilliseconds;
        int index = Array.FindLastIndex(videoFaceRuns, run => Math.Ceiling(run.Start) < position - 1);
        if (index >= 0)
            JumpToVideoFace(videoFaceRuns[index].Start);
    }

    private void NextVideoFaceClick(object sender, RoutedEventArgs e)
    {
        double position = DisplayPosition.TotalMilliseconds;
        int index = Array.FindIndex(videoFaceRuns, run => Math.Ceiling(run.Start) > position + 1);
        if (index >= 0)
            JumpToVideoFace(videoFaceRuns[index].Start);
    }

    private void JumpToVideoFace(double start)
    {
        if (!ready || !Seek.IsEnabled)
            return;

        SetPlaying(false);
        var target = TimeSpan.FromMilliseconds(Math.Ceiling(start));
        if (loopSpan != null)
            StopSpanLoop(destination: target);
        else
            Video.Position = target;
        VideoOverlay.Focus();
        ShowBar();
    }

    private void CopyVideoFaceSpan(double start, double end)
    {
        long first = (long)Math.Ceiling(start);
        long last = (long)Math.Ceiling(end);
        if (last <= first)
            return;

        try
        {
            var store = new AnnotationStore(mediaPath);
            var items = store.Load();
            if (items.Any(item => item.Type == "span" && item.PositionMs == first && item.EndMs == last))
            {
                VideoFaceStatus.Text = "A manual span already has those boundaries.";
            }
            else
            {
                items.Add(new TimelineAnnotation(Guid.NewGuid(), "span", "Face detection", StartMs: first, EndMs: last));
                store.Save(items);
                RefreshAnnotationCount();
                VideoFaceStatus.Text = "Copied detection to manual spans.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            VideoFaceStatus.Text = error.Message;
        }

        VideoFacePanel.Visibility = Visibility.Visible;
    }
}
