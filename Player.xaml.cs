using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player : Window
{
    private const int SeekPreviewCacheCapacity = 128;
    private readonly LibVlcPlayback Video = new();
    private readonly DispatcherTimer faceOverlayTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Stopwatch idle = Stopwatch.StartNew();
    private readonly TimeSpan fullscreenFadeDelay;
    private readonly PlayerShortcuts shortcuts;
    private readonly DispatcherTimer cropTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(50)
    };
    private string pendingCrop = string.Empty;
    private string appliedCrop = string.Empty;
    private bool zoomEnabled;
    private double zoomFactor = 1;
    private Int32Rect zoomCrop;
    private Point panStart;
    private Int32Rect panStartCrop;
    private Rect panPicture;
    private bool isPanning;
    private readonly bool useFrameTimestampLookup;
    private readonly double fallbackFrameRate;
    private IReadOnlyList<TimelineAnnotation> annotations = Array.Empty<TimelineAnnotation>();
    private TimelineAnnotation loopSpan;
    private BitmapSource fullWaveform;
    private bool exportingSpan;
    private string lastExportPath;
    private int spanEdgeDirection;
    private bool steppingSpan;
    private int spanFrameIndex;
    private double spanClockOffset;
    private CancellationTokenSource spanDecode;
    private readonly Stopwatch spanClock = new();
    private double[] spanFrameTimes;
    private BitmapSource[] spanFrames;
    private long spanPlaybackEnd;
    private TimeSpan spanPosition;
    private readonly Canvas spanFaceOverlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private Rect[][] spanFaceBoxes;
    private double[] faceSampleTimes;
    private (double Start, double End, int FirstFrame)[] faceRuns = [];
    private Rect[] displayedFaceBoxes;
    private Rect displayedFacePicture;
    private Rect displayedFaceSource;
    private CancellationTokenSource spanFaceScan;
    private string faceModelPath;
    private readonly Image spanPicture = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private long? spanStartMs;
    private double[] frameTimes;
    private bool indexingFrames;
    private CancellationTokenSource mediaAnalysis;
    private string mediaPath;
    private HwndSource dropSource;
    private HwndSource overlayDropSource;
    private bool closing;
    private bool shutdownComplete;
    private bool savingFrame;
    private bool scrubbing;
    private bool previewRunning;
    private bool previewUnavailable;
    private double? pendingPreview;
    private double? activePreview;
    private readonly Dictionary<double, BitmapSource> previewFrames = new();
    private CancellationTokenSource previewCancellation;
    private bool fading;
    private bool controlsManuallyHidden;
    private bool playing;
    private bool ready;
    private bool updatingSeek;
    private bool fullscreen;
    private WindowState previousState;

    private static string startupLog;

    private static void TraceStartup(string stage)
    {
        if (startupLog == null)
            return;

        try
        {
            File.AppendAllText(startupLog, $"{DateTimeOffset.Now:O} {stage}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            startupLog = null;
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "startup.trace")))
            startupLog = Path.Combine(Path.GetTempPath(), $"PocketPlayer-startup-{Environment.ProcessId}.log");

        TraceStartup("Entered Main");
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            var app = new Application();
            TraceStartup("WPF Application created");
            var player = new Player();
            TraceStartup("Player constructed");
            player.Loaded += (_, _) => TraceStartup("Window loaded");
            player.ContentRendered += (_, _) => TraceStartup("Window content rendered");
            if (args.Length > 0)
                player.Loaded += (_, _) => player.Open(args[0]);
            TraceStartup("Calling Application.Run");
            app.Run(player);
            TraceStartup("Application.Run exited");
        }
        catch (Exception error)
        {
            TraceStartup($"Startup or dispatcher exception: {error}");
            throw;
        }
    }

    public Player()
    {
        var settings = LoadSettings();
        fullscreenFadeDelay = settings.FadeDelay;
        shortcuts = settings.Shortcuts;
        useFrameTimestampLookup = settings.UseFrameTimestampLookup;
        fallbackFrameRate = settings.FallbackFrameRate;
        faceModelPath = settings.FaceModelPath;
        upscalerPath = settings.RealEsrganPath;
        TraceStartup("Initialising player XAML");
        InitializeComponent();
        Loaded += RestoreWindowLayout;
        InitializeToolbarIcons();
        playbackFeedbackTimer.Tick += FadePlaybackFeedback;
        spanFaceOverlay.SizeChanged += (_, _) => DrawSpanFaces(force: true);
        var spanSurface = new Border { Background = Brushes.Black, Child = spanPicture, IsHitTestVisible = false };
        spanSurface.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = spanPicture });
        VideoOverlay.Children.Insert(VideoOverlay.Children.IndexOf(PauseCover), spanSurface);
        VideoOverlay.Children.Insert(VideoOverlay.Children.IndexOf(PauseCover), spanFaceOverlay);
        PresentationSource.AddSourceChangedHandler(VideoOverlay, OverlaySourceChanged);
        TraceStartup("Player XAML initialised");
        Volume.Value = settings.StartupVolume;
        Video.Volume = settings.StartupVolume;
        Loop.Unchecked += (_, _) => StopSpanLoop();
        cropTimer.Tick += (_, _) => ApplyPendingCrop();
        faceOverlayTimer.Tick += (_, _) => DrawSpanFaces();
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || shutdownComplete)
            return;

        e.Cancel = true;
        if (closing)
            return;

        closing = true;
        SaveWindowLayout(WindowLayoutPath);
        HidePlaybackFeedback();
        ClosePlaylist();
        videoFaceCancellation?.Cancel();
        linkCancellation?.Cancel();
        ready = false;
        timer.Stop();
        faceOverlayTimer.Stop();
        cropTimer.Stop();
        spanClock.Stop();
        CompositionTarget.Rendering -= DrawSpanFrame;
        spanDecode?.Cancel();
        spanDecode = null;
        spanFaceScan?.Cancel();
        spanFaceScan = null;
        mediaAnalysis?.Cancel();
        mediaAnalysis?.Dispose();
        HideSeekPreview();
        VideoOverlay.IsEnabled = false;
        PresentationSource.RemoveSourceChangedHandler(VideoOverlay, OverlaySourceChanged);
        DetachFileDrops(overlayDropSource);
        DetachFileDrops(dropSource);
        FinishClosingAsync();
    }

    private async void FinishClosingAsync()
    {
        // Let the first Closing event unwind, even if there is no active media.
        await Task.Yield();
        if (downloadQueue != null)
            await downloadQueue.ShutdownAsync();
        if (linkDownload != null)
            await linkDownload;
        if (videoFaceTask != null)
            await videoFaceTask;
        if (upscaleTask != null)
            await upscaleTask;
        TraceStartup("Stopping LibVLC for window close");
        await Video.StopForCloseAsync();
        TraceStartup("LibVLC stopped; disposing video host");
        Video.Dispose();
        TraceStartup("Video host disposed");
        shutdownComplete = true;
        Close();
    }

    private async void Open(string path)
    {
        if (closing)
            return;

        if (!File.Exists(path))
        {
            Status.Text = "File could not be opened.";
            return;
        }

        ResetVideoFaceAnalysis();
        HidePlaybackFeedback();
        HideSeekPreview();
        previewFrames.Clear();
        scrubbing = false;
        Seek.ReleaseMouseCapture();
        Waveform.ReleaseMouseCapture();
        previewUnavailable = false;
        mediaAnalysis?.Cancel();
        mediaAnalysis?.Dispose();
        mediaAnalysis = new CancellationTokenSource();
        var token = mediaAnalysis.Token;
        StopSpanLoop(restorePlayback: false);
        string previousPath = mediaPath;
        mediaPath = Path.GetFullPath(path);
        if (!string.Equals(previousPath, mediaPath, StringComparison.OrdinalIgnoreCase))
            lastUpscalePath = null;
        OpenMediaPanel.Visibility = Visibility.Collapsed;
        MediaName.Text = Path.GetFileName(mediaPath);
        MediaName.Visibility = Visibility.Visible;
        playlistPanel?.SetCurrentFile(mediaPath);
        lastExportPath = null;
        RevealExport.Visibility = Visibility.Collapsed;
        spanStartMs = null;
        SpanCaptureStatus.Text = "";
        frameTimes = null;
        indexingFrames = false;
        AnnotationButton.IsEnabled = false;
        TraceStartup("Stopping current input");
        ResetZoom();
        Video.StopCurrent();
        ApplyPendingCrop();
        TraceStartup("Current input stopped");
        Video.IsMuted = true;
        UpdateMuteIcon(true);
        MuteNotice.Visibility = Visibility.Collapsed;
        playing = false;
        ready = false;
        playlistPanel?.SetPlaybackState(ready, playing);
        UpdateVideoCover();
        UpdatePlayIcon();
        Mute.IsEnabled = false;
        WaveformButton.IsEnabled = false;
        fullWaveform = null;
        Waveform.Source = null;
        Waveform.Visibility = Visibility.Collapsed;
        UpdateWaveformIcon();
        Seek.IsEnabled = false;
        Seek.Value = 0;
        RefreshAnnotationCount();
        Time.Text = DurationTime.Text = "0:00.000";
        FrameReadout.Visibility = Visibility.Collapsed;
        Status.Text = "Checking opening audio...";
        Title = $"{MediaName.Text} — PocketPlayer";
        ShowBar();

        AudioAnalysis.Opening opening;
        try
        {
            opening = await AudioAnalysis.CheckOpeningAsync(mediaPath, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        if (token.IsCancellationRequested)
            return;

        SetMuted(opening != AudioAnalysis.Opening.Normal, opening switch
        {
            AudioAnalysis.Opening.Clipping => "Started muted: opening audio reached full scale.",
            AudioAnalysis.Opening.Loud => "Started muted: opening audio was loud.",
            AudioAnalysis.Opening.Unchecked => "Started muted: audio check unavailable. Add ffmpeg.exe or unmute manually.",
            _ => null
        });
        Mute.IsEnabled = true;
        Status.Text = "Opening...";
        TraceStartup("Starting LibVLC input");
        AttachVideoSurface();
        Video.Open(mediaPath);
        SetPlaying(true);
        TraceStartup("LibVLC play request returned");
    }

    private void AttachVideoSurface()
    {
        if (PlaybackArea.Children.Contains(Video))
            return;

        // Keep the empty player on the WPF surface until LibVLC needs a native video window.
        PlaybackArea.Children.Remove(VideoOverlay);
        Video.Content = VideoOverlay;
        PlaybackArea.Children.Add(Video);
        PlaybackArea.UpdateLayout();
    }

    private void MediaReady()
    {
        TraceStartup("LibVLC input ready");
        ready = true;
        playlistPanel?.SetPlaybackState(ready, playing);
        if (!VideoOverlay.IsKeyboardFocusWithin && playlistPanel?.IsKeyboardFocusWithin != true &&
            (IsActive || Window.GetWindow(VideoOverlay)?.IsActive == true))
            VideoOverlay.Focus();
        UpdateVideoCover();
        Status.Text = "";
        if (Video.NaturalDuration.HasTimeSpan)
        {
            RefreshTimelineRange();
            Seek.IsEnabled = Seek.Maximum > 0;
            WaveformButton.IsEnabled = Seek.IsEnabled;
            AnnotationButton.IsEnabled = Seek.IsEnabled;
        }
        RenderAnnotationLane();
    }

    private void MediaFinished()
    {
        if (spanDecode != null || spanFrames != null)
            return;

        if (playing && loopSpan != null)
        {
            SetPlaying(true);
            return;
        }

        if (ready && Loop.IsChecked == true)
        {
            Video.Position = TimeSpan.Zero;
            SetPlaying(true);
            return;
        }

        if (playing && playlistPanel?.TryAutoAdvance() == true)
            return;

        SetPlaying(false);
        Video.Position = TimeSpan.Zero;
        ShowBar();
    }

    private void MediaError()
    {
        TraceStartup("LibVLC reported playback error");
        HidePlaybackFeedback();
        StopSpanLoop(restorePlayback: false);
        cropTimer.Stop();
        ready = false;
        Seek.IsEnabled = false;
        WaveformButton.IsEnabled = false;
        AnnotationButton.IsEnabled = false;
        SetPlaying(false);
        HideSeekPreview();
        RenderAnnotationLane();
        Status.Text = "LibVLC could not play this file.";
        ShowBar();
    }

    private void SetPlaying(bool value)
    {
        playing = value;
        playlistPanel?.SetPlaybackState(ready, playing);
        if (value)
            steppingSpan = false;
        if (value && spanEdgeDirection != 0)
        {
            spanEdgeDirection = 0;
            Status.Text = "";
        }
        UpdateVideoCover();
        UpdatePlayIcon();
        if (spanFrames != null)
        {
            if (value) spanClock.Start();
            else spanClock.Stop();
        }
        else if (value && spanDecode == null) Video.Play();
        else Video.Pause();
    }

    private void RefreshAnnotationCount()
    {
        try
        {
            annotations = new AnnotationStore(mediaPath).Load();
            int count = annotations.Count;
            AnnotationButton.Content = count == 0 ? "Annotations" : $"Annotations ({count})";
            AnnotationButton.ToolTip = "View and edit timeline annotations";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            AnnotationButton.Content = "Annotations";
            AnnotationButton.ToolTip = error.Message;
            annotations = Array.Empty<TimelineAnnotation>();
        }
        if (loopSpan != null && !annotations.Contains(loopSpan))
            StopSpanLoop();
        RenderAnnotationLane();
    }

    private void AnnotationLaneSizeChanged(object sender, SizeChangedEventArgs e) => RenderAnnotationLane();

    private void RenderAnnotationLane()
    {
        RenderVideoFaceLane();
        AnnotationLane.Children.Clear();
        double startMs = Seek.Minimum * 1000;
        double endMs = Seek.Maximum * 1000;
        double durationMs = endMs - startMs;
        bool show = ready && Seek.IsEnabled && durationMs > 0 && annotations.Count > 0;
        AnnotationLane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        double width = AnnotationLane.ActualWidth;
        if (!show || width <= 0)
            return;

        double inset = TimelinePoint(0, AnnotationLane).X;
        double railWidth = Math.Max(0, TimelinePoint(1, AnnotationLane).X - inset);
        foreach (var annotation in annotations.OrderByDescending(item => item.EndMs - item.PositionMs ?? 0))
        {
            double end = Math.Min(annotation.EndMs ?? annotation.PositionMs, endMs);
            double start = Math.Max(annotation.PositionMs, startMs);
            if (end < start)
                continue;

            double left = inset + railWidth * (start - startMs) / durationMs;
            bool isSpan = annotation.EndMs is long;
            double itemWidth = Math.Min(width, Math.Max(8, railWidth * (end - start) / durationMs));
            if (!isSpan)
                left -= itemWidth / 2;

            var mark = new Border
            {
                Width = itemWidth,
                Height = isSpan ? 8 : 12,
                Background = isSpan ? Brushes.MediumPurple : Brushes.LightSteelBlue,
                CornerRadius = new CornerRadius(2),
                Cursor = Cursors.Hand,
                ToolTip = annotation.ToString()
            };
            Canvas.SetLeft(mark, Math.Clamp(left, 0, width - itemWidth));
            Canvas.SetTop(mark, isSpan ? 2 : 0);
            mark.MouseLeftButtonDown += (_, e) =>
            {
                if (!ready || !Seek.IsEnabled || scrubbing)
                    return;

                if (FocusSpan.IsChecked != true && (spanFrames != null || spanDecode != null))
                    StopSpanLoop();
                SeekTimelinePosition(start / 1000.0);
                VideoOverlay.Focus();
                ShowBar();
                e.Handled = true;
            };
            long loopEnd = Math.Min(annotation.EndMs ?? 0, (long)Math.Round(MediaDurationSeconds * 1000));
            if (isSpan && end > start && loopEnd > annotation.PositionMs)
            {
                mark.ToolTip = $"{annotation}\nRight-click to loop this span";
                mark.MouseRightButtonUp += (_, e) =>
                {
                    if (!ready || !Seek.IsEnabled || scrubbing)
                        return;

                    StartSpanLoop(annotation, loopEnd);
                    VideoOverlay.Focus();
                    ShowBar();
                    e.Handled = true;
                };
            }

            AnnotationLane.Children.Add(mark);
        }
    }

    private enum SpanExport { Frames, Video, ContactSheet }

    private void ExportSpanClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ExportSpan, Placement = PlacementMode.Top };
        if (loopSpan != null)
        {
            AddExportOption(menu, "PNG sequence (.zip)", SpanExport.Frames, Int32Rect.Empty);
            AddExportOption(menu, "Video (.mp4)", SpanExport.Video, Int32Rect.Empty);
            AddExportOption(menu, "Contact sheet (.png)", SpanExport.ContactSheet, Int32Rect.Empty);
            if (!zoomCrop.IsEmpty)
            {
                AddExportOption(menu, "Zoomed PNG sequence (.zip)", SpanExport.Frames, zoomCrop);
                AddExportOption(menu, "Zoomed video (.mp4)", SpanExport.Video, zoomCrop);
                AddExportOption(menu, "Zoomed contact sheet (.png)", SpanExport.ContactSheet, zoomCrop);
            }
            menu.Items.Add(new Separator());
        }
        AddUpscaleOptions(menu, Int32Rect.Empty);
        if (!zoomCrop.IsEmpty)
            AddUpscaleOptions(menu, zoomCrop);
        ExportSpan.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void AddExportOption(ContextMenu menu, string label, SpanExport format, Int32Rect crop)
    {
        var item = new MenuItem { Header = label };
        item.Click += async (_, _) => await ExportSpanAsync(format, crop);
        menu.Items.Add(item);
    }

    private async Task ExportSpanAsync(SpanExport format, Int32Rect crop)
    {
        if (!ready || exportingSpan || mediaAnalysis == null || loopSpan?.EndMs is not long end)
            return;

        long start = loopSpan.PositionMs;
        end = Math.Min(end, (long)Math.Round(MediaDurationSeconds * 1000));
        if (end <= start)
            return;

        string source = mediaPath;
        var token = mediaAnalysis.Token;
        var (extension, name, filter) = format switch
        {
            SpanExport.Video => (".mp4", "span", "MP4 video (*.mp4)|*.mp4"),
            SpanExport.ContactSheet => (".png", "contact-sheet", "PNG contact sheet (*.png)|*.png"),
            _ => (".zip", "frames", "PNG sequence archive (*.zip)|*.zip")
        };
        string folder = SpanExportFolder(source, start, end);
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = extension,
            AddExtension = true,
            FileName = $"{name}{(crop.IsEmpty ? "" : "-crop")}{extension}"
        };
        if (!ShowMediaSaveDialog(dialog, source, folder) || token.IsCancellationRequested)
            return;

        if (string.Equals(Path.GetFullPath(dialog.FileName), source, StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "Choose a different filename from the source video.";
            return;
        }

        exportingSpan = true;
        ExportSpan.IsEnabled = false;
        Status.Text = "Exporting span…";
        try
        {
            if (format == SpanExport.ContactSheet)
                await Ffmpeg.ExportContactSheetAsync(source, start, end, dialog.FileName, crop, token);
            else
                await Ffmpeg.ExportSpanAsync(source, start, end, dialog.FileName, format == SpanExport.Video, crop, token);
            if (!token.IsCancellationRequested)
            {
                lastExportPath = dialog.FileName;
                RevealExport.Visibility = Visibility.Visible;
                Status.Text = $"Saved {Path.GetFileName(lastExportPath)}";
                ShowBar();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The media changed or the player closed.
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
                Status.Text = error is Win32Exception ? "Span export needs ffmpeg.exe on PATH or beside PocketPlayer.exe." : error.Message;
        }
        finally
        {
            exportingSpan = false;
            ExportSpan.IsEnabled = true;
        }
    }

    private void EditSpanBoundaryClick(object sender, RoutedEventArgs e)
    {
        if (!ready || loopSpan == null || spanDecode != null)
            return;

        SetPlaying(false);
        var span = loopSpan;
        long position = PlayheadMilliseconds();
        var menu = new ContextMenu { PlacementTarget = EditSpanBoundary, Placement = PlacementMode.Top };
        var start = new MenuItem { Header = "Set start here" };
        var end = new MenuItem { Header = "Set end here", ToolTip = "Playback and exports stop before this frame" };
        start.Click += (_, _) => SaveSpanBoundary(span, position, setStart: true);
        end.Click += (_, _) => SaveSpanBoundary(span, position, setStart: false);
        menu.Items.Add(start);
        menu.Items.Add(end);
        EditSpanBoundary.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void SaveSpanBoundary(TimelineAnnotation span, long position, bool setStart)
    {
        if (!ready || !ReferenceEquals(span, loopSpan))
            return;

        var updated = setStart ? span with { StartMs = position } : span with { EndMs = position };
        if (updated.EndMs <= updated.StartMs)
        {
            Status.Text = "The span start must be before its end.";
            return;
        }
        if (updated == span)
            return;

        try
        {
            var store = new AnnotationStore(mediaPath);
            var items = store.Load();
            int index = items.FindIndex(item => item.Id == span.Id);
            if (index < 0 || items[index] != span)
            {
                Status.Text = "The span changed in another window. Reopen Annotations to reload it.";
                return;
            }

            items[index] = updated;
            store.Save(items);
            bool focused = FocusSpan.IsChecked == true;
            StartSpanLoop(updated, Math.Min(updated.EndMs.Value, (long)Math.Round(MediaDurationSeconds * 1000)),
                play: false, focus: focused);
            RefreshAnnotationCount();
            VideoOverlay.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Status.Text = error.Message;
        }
    }

    private async void StartSpanLoop(TimelineAnnotation annotation, long end, bool play = true, bool focus = false)
    {
        StopSpanLoop();
        loopSpan = annotation;
        Loop.IsChecked = true;
        ToolbarIcons.Set(Loop, ToolbarIcons.Repeat, "Loop span");
        ExportSpan.Visibility = Visibility.Visible;
        ListenToSpan.Visibility = Visibility.Visible;
        FocusSpan.Visibility = Visibility.Visible;
        FocusSpan.IsChecked = focus;
        EditSpanBoundary.Visibility = Visibility.Visible;
        RefreshTimelineRange();
        DetectFaces.Visibility = Visibility.Visible;
        Loop.ToolTip = $"Loop span: {annotation}. Click to stop.";
        if (zoomFactor > 1 || end - annotation.PositionMs > Ffmpeg.MaxBufferedSpanMs)
        {
            Video.ChangeSpan(annotation.PositionMs, end, play);
            SetPlaying(play);
            return;
        }

        using var decode = new CancellationTokenSource();
        spanDecode = decode;
        SetPlaying(play);
        Status.Text = "Buffering span…";
        try
        {
            var buffer = await Ffmpeg.BufferSpanAsync(mediaPath, annotation.PositionMs, end, decode.Token);
            if (spanDecode != decode)
                return;

            spanPlaybackEnd = end;
            spanFrameTimes = buffer.Times;
            spanFrames = buffer.Frames;
            spanPosition = TimeSpan.FromMilliseconds(annotation.PositionMs);
            spanClockOffset = 0;
            spanClock.Reset();
            if (playing)
                spanClock.Start();
            DrawSpanFrame(null, EventArgs.Empty);
            spanPicture.Visibility = Visibility.Visible;
            CompositionTarget.Rendering += DrawSpanFrame;
            Status.Text = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or
            OperationCanceledException or NotSupportedException or FileFormatException)
        {
            if (spanDecode != decode)
                return;

            Video.ChangeSpan(annotation.PositionMs, end, play: playing);
            Status.Text = "Span could not be buffered. Using normal loop.";
        }
        finally
        {
            if (spanDecode == decode)
                spanDecode = null;
        }
    }

    private void DrawSpanFrame(object sender, EventArgs e)
    {
        double elapsed = (spanClockOffset + spanClock.Elapsed.TotalMilliseconds) % (spanPlaybackEnd - loopSpan.PositionMs);
        int index = Array.BinarySearch(spanFrameTimes, elapsed);
        if (index < 0)
            index = Math.Max(0, ~index - 1);

        ShowSpanFrame(index);
    }

    private void ShowSpanFrame(int index)
    {
        bool changed = spanFrameIndex != index || spanPicture.Source != spanFrames[index];
        spanFrameIndex = index;
        spanPosition = TimeSpan.FromMilliseconds(loopSpan.PositionMs + spanFrameTimes[index]);
        spanPicture.Source = spanFrames[index];
        if (changed && (spanFaceBoxes != null || videoFaceBoxes.Length > 0))
            DrawSpanFaces();
    }

    private async void DetectFacesClick(object sender, RoutedEventArgs e)
    {
        var span = loopSpan;
        if (span?.EndMs is not long end || spanFaceScan != null || spanDecode != null)
            return;

        if (!File.Exists(faceModelPath))
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose the YuNet face detection model",
                Filter = "YuNet ONNX model (*.onnx)|*.onnx",
                FileName = "face_detection_yunet_2023mar.onnx"
            };
            if (dialog.ShowDialog(this) != true || !ReferenceEquals(span, loopSpan))
                return;
            faceModelPath = dialog.FileName;
        }

        var frames = spanFrames;
        var bufferedTimes = spanFrameTimes;
        float scoreThreshold = (float)FaceConfidence.Value;
        string source = mediaPath;
        string model = faceModelPath;
        end = Math.Min(end, (long)Math.Round(MediaDurationSeconds * 1000));
        using var scan = new CancellationTokenSource();
        spanFaceScan = scan;
        DetectFaces.IsEnabled = false;
        Status.Text = "Detecting faces…";
        var elapsed = Stopwatch.StartNew();
        try
        {
            (double[] Times, Rect[][] Boxes) result = await Task.Run(async () =>
            {
                if (frames != null)
                    return (null, SpanFaceDetector.Detect(frames, model, scoreThreshold, scan.Token));

                var times = new List<double>();
                var boxes = new List<Rect[]>();
                for (long start = span.PositionMs; start < end;)
                {
                    long next = Math.Min(end, start + Ffmpeg.MaxBufferedSpanMs);
                    var batch = await Ffmpeg.BufferSpanAsync(source, start, next, scan.Token,
                        sampleForDetection: true).ConfigureAwait(false);
                    boxes.AddRange(SpanFaceDetector.Detect(batch.Frames, model, scoreThreshold, scan.Token));
                    times.AddRange(batch.Times.Select(time => start + time));
                    start = next;
                }

                return (times.ToArray(), boxes.ToArray());
            }, scan.Token);

            if (spanFaceScan != scan)
                return;

            faceSampleTimes = result.Times;
            spanFaceBoxes = result.Boxes;
            double[] times = result.Times ?? bufferedTimes.Select(time => span.PositionMs + time).ToArray();
            faceRuns = FindFaceRuns(times, result.Boxes.Select(frame => frame.Length > 0).ToArray(), end);
            FaceResults.Visibility = faceRuns.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            DrawSpanFaces(force: true);
            int framesWithFaces = result.Boxes.Count(frame => frame.Length > 0);
            Status.Text = $"Faces in {framesWithFaces}/{result.Boxes.Length} frames · {faceRuns.Length} runs · {elapsed.Elapsed.TotalSeconds:0.0}s";
        }
        catch (OperationCanceledException)
        {
            if (spanFaceScan == scan)
                Status.Text = "Face detection timed out while reading a batch of frames.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OpenCvSharp.OpenCVException
            or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException
            or Win32Exception or NotSupportedException or FileFormatException)
        {
            if (spanFaceScan == scan)
            {
                faceModelPath = null;
                Status.Text = $"Face detection failed: {error.Message}";
            }
        }
        finally
        {
            if (spanFaceScan == scan)
            {
                spanFaceScan = null;
                DetectFaces.IsEnabled = true;
                VideoOverlay.Focus();
            }
        }
    }

    private static (double Start, double End, int FirstFrame)[] FindFaceRuns(
        IReadOnlyList<double> times, IReadOnlyList<bool> detected, long scanEnd)
    {
        var runs = new List<(double Start, double End, int FirstFrame)>();
        int first = -1;
        for (int i = 0; i <= detected.Count; i++)
        {
            if (i < detected.Count && detected[i])
            {
                if (first < 0)
                    first = i;
            }
            else if (first >= 0)
            {
                double end = i < times.Count ? Math.Min(times[i], scanEnd) : scanEnd;
                if (end > times[first])
                    runs.Add((times[first], end, first));
                first = -1;
            }
        }
        return runs.ToArray();
    }

    private void FaceResultsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FaceResults, Placement = PlacementMode.Top };
        var save = new MenuItem { Header = "Save detections as spans" };
        save.Click += (_, _) => SaveFaceRuns();
        menu.Items.Add(save);
        menu.Items.Add(new Separator());
        var span = loopSpan;
        for (int i = 0; i < faceRuns.Length; i++)
        {
            var run = faceRuns[i];
            var item = new MenuItem { Header = $"Face {i + 1} · {Format(TimeSpan.FromMilliseconds(run.Start))}" };
            item.Click += (_, _) =>
            {
                if (!ReferenceEquals(span, loopSpan) || spanDecode != null)
                    return;
                SetPlaying(false);
                spanEdgeDirection = 0;
                if (spanFrames != null)
                {
                    spanClockOffset = spanFrameTimes[run.FirstFrame];
                    spanClock.Reset();
                    ShowSpanFrame(run.FirstFrame);
                }
                else
                    SeekTimelinePosition(Math.Ceiling(run.Start) / 1000, withinSpan: true);
                VideoOverlay.Focus();
            };
            menu.Items.Add(item);
        }
        FaceResults.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void SaveFaceRuns()
    {
        if (loopSpan == null || faceRuns.Length == 0)
            return;

        try
        {
            var store = new AnnotationStore(mediaPath);
            var items = store.Load();
            int added = 0;
            var existing = items.Where(item => item.Type == "span" && item.Label.StartsWith("Face detection · ", StringComparison.Ordinal))
                .Select(item => (item.PositionMs, item.EndMs.GetValueOrDefault())).ToHashSet();
            for (int i = 0; i < faceRuns.Length; i++)
            {
                var run = faceRuns[i];
                long start = (long)Math.Ceiling(run.Start);
                long end = (long)Math.Ceiling(run.End);
                if (end <= start || !existing.Add((start, end)))
                    continue;

                items.Add(new TimelineAnnotation(Guid.NewGuid(), "span", $"Face detection · {loopSpan.Label} · {i + 1}",
                    StartMs: start, EndMs: end));
                added++;
            }

            if (added > 0)
            {
                store.Save(items);
                RefreshAnnotationCount();
            }
            Status.Text = added > 0 ? $"Saved {added} face detection spans." : "These detection spans are already saved.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Status.Text = error.Message;
        }
        VideoOverlay.Focus();
    }

    private static Rect[] NearestFaceBoxes(double[] times, Rect[][] boxes, double position)
    {
        int index = Array.BinarySearch(times, position);
        if (index < 0)
        {
            index = ~index;
            if (index == times.Length ||
                (index > 0 && position - times[index - 1] <= times[index] - position))
                index--;
        }

        return index >= 0 && Math.Abs(times[index] - position) <= 150 ? boxes[index] : null;
    }

    private void DrawSpanFaces(bool force = false)
    {
        if (closing)
            return;

        Rect[] detections = null;
        double position = DisplayPosition.TotalMilliseconds;
        if (ready && !PauseCover.IsVisible)
        {
            if (spanFaceBoxes != null && loopSpan?.EndMs is long end &&
                position >= loopSpan.PositionMs && position < end)
            {
                detections = faceSampleTimes == null
                    ? spanFaceBoxes[spanFrameIndex]
                    : NearestFaceBoxes(faceSampleTimes, spanFaceBoxes, position);
            }
            else if (ShowVideoFaceBoxes.IsChecked == true && videoFaceTimes.Length > 0)
            {
                detections = NearestFaceBoxes(videoFaceTimes, videoFaceBoxes, position);
            }
        }

        Rect picture = Rect.Empty;
        Rect visibleSource = new Rect(0, 0, 1, 1);
        if (detections is { Length: > 0 })
        {
            if (spanFrames != null && spanPicture.Source is BitmapSource frame)
            {
                double availableWidth = spanFaceOverlay.ActualWidth;
                double availableHeight = spanFaceOverlay.ActualHeight;
                double scale = Math.Min(availableWidth / frame.Width, availableHeight / frame.Height);
                double width = frame.Width * scale;
                double height = frame.Height * scale;
                picture = new Rect((availableWidth - width) / 2, (availableHeight - height) / 2, width, height);
            }
            else if (Video.TryGetVideoSize(out uint width, out uint height))
            {
                picture = PictureBounds(width, height);
                if (!zoomCrop.IsEmpty)
                    visibleSource = new Rect((double)zoomCrop.X / width, (double)zoomCrop.Y / height,
                        (double)zoomCrop.Width / width, (double)zoomCrop.Height / height);
            }
        }

        if (!force && ReferenceEquals(detections, displayedFaceBoxes) &&
            picture.Equals(displayedFacePicture) && visibleSource.Equals(displayedFaceSource))
            return;

        displayedFaceBoxes = detections;
        displayedFacePicture = picture;
        displayedFaceSource = visibleSource;
        spanFaceOverlay.Children.Clear();
        if (detections == null || picture.IsEmpty || picture.Width <= 0 || picture.Height <= 0)
            return;

        foreach (Rect detection in detections)
        {
            Rect box = Rect.Intersect(detection, visibleSource);
            if (box.IsEmpty || box.Width <= 0 || box.Height <= 0)
                continue;

            var border = new Border
            {
                Width = box.Width / visibleSource.Width * picture.Width,
                Height = box.Height / visibleSource.Height * picture.Height,
                BorderBrush = Brushes.Turquoise,
                BorderThickness = new Thickness(2)
            };
            Canvas.SetLeft(border, picture.X + (box.X - visibleSource.X) / visibleSource.Width * picture.Width);
            Canvas.SetTop(border, picture.Y + (box.Y - visibleSource.Y) / visibleSource.Height * picture.Height);
            spanFaceOverlay.Children.Add(border);
        }
    }

    private TimeSpan DisplayPosition => spanFrames != null ? spanPosition : Video.Position;

    private void StopSpanLoop(bool restorePlayback = true, TimeSpan? destination = null)
    {
        if (loopSpan == null)
            return;

        bool buffered = spanDecode != null || spanFrames != null;
        TimeSpan position = destination ?? DisplayPosition;
        spanEdgeDirection = 0;
        steppingSpan = false;
        spanDecode?.Cancel();
        spanDecode = null;
        CompositionTarget.Rendering -= DrawSpanFrame;
        spanClock.Reset();
        spanFaceScan?.Cancel();
        spanFaceScan = null;
        spanFaceBoxes = null;
        faceSampleTimes = null;
        faceRuns = [];
        FaceResults.Visibility = Visibility.Collapsed;
        displayedFaceBoxes = null;
        DetectFaces.Visibility = Visibility.Collapsed;
        DetectFaces.IsEnabled = true;
        spanFrames = null;
        spanFrameTimes = null;
        spanFaceOverlay.Children.Clear();
        spanPicture.Source = null;
        spanPicture.Visibility = Visibility.Collapsed;
        Status.Text = "";
        loopSpan = null;
        ToolbarIcons.Set(Loop, ToolbarIcons.Repeat, "Loop");
        ExportSpan.Visibility = Visibility.Collapsed;
        ListenToSpan.Visibility = Visibility.Collapsed;
        FocusSpan.Visibility = Visibility.Collapsed;
        EditSpanBoundary.Visibility = Visibility.Collapsed;
        FocusSpan.IsChecked = false;
        RefreshTimelineRange();
        Loop.ToolTip = "Loop (repeat the current file)";
        Loop.IsChecked = false;
        if (!restorePlayback)
            return;

        if (buffered)
        {
            Video.Position = position;
            SetPlaying(playing);
        }
        else
            Video.ChangeSpan((long)position.TotalMilliseconds, end: null, play: playing);
    }

    private void EditAnnotations(object sender, RoutedEventArgs e) => OpenAnnotationEditor();

    private long PlayheadMilliseconds() => Math.Clamp((long)DisplayPosition.TotalMilliseconds,
        0, (long)Video.NaturalDuration.TimeSpan.TotalMilliseconds);

    private void CaptureAnnotation(Key key)
    {
        if (!ready || !Seek.IsEnabled)
            return;

        long position = PlayheadMilliseconds();
        if (key == shortcuts.SpanStart)
        {
            spanStartMs = position;
            SpanCaptureStatus.Text = "Span start: " + TimeSpan.FromMilliseconds(position).ToString(@"hh\:mm\:ss\.fff");
        }
        else if (key == shortcuts.Marker)
        {
            OpenAnnotationEditor(position);
        }
        else if (spanStartMs is long start && position > start)
        {
            OpenAnnotationEditor(start, position);
        }
        else
        {
            SpanCaptureStatus.Text = spanStartMs.HasValue
                ? "Move past the span start, then mark the end."
                : "Mark a span start first.";
        }
    }

    private void OpenAnnotationEditor(long? capturedStart = null, long? capturedEnd = null)
    {
        if (!ready || !Seek.IsEnabled)
            return;

        var token = mediaAnalysis.Token;
        string path = mediaPath;
        var store = new AnnotationStore(path);
        try
        {
            var items = store.Load();
            SetPlaying(false);
            var editor = new AnnotationEditor(store, items, capturedStart ?? PlayheadMilliseconds(),
                (long)Video.NaturalDuration.TimeSpan.TotalMilliseconds, capturedStart.HasValue, capturedEnd)
                { Owner = this };
            ApplyDialogTheme(editor);
            editor.ShowDialog();
            if (ready && !token.IsCancellationRequested)
            {
                if (capturedEnd.HasValue && editor.CaptureSaved)
                {
                    spanStartMs = null;
                    SpanCaptureStatus.Text = "";
                }
                if (editor.JumpToMs is long milliseconds)
                    Video.Position = TimeSpan.FromMilliseconds(milliseconds);
                RefreshAnnotationCount();
                ShowBar();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            MessageBox.Show(this, error.Message, "Annotations");
        }
    }

    private void CoverChanged(object sender, RoutedEventArgs e) => UpdateVideoCover();

    private void UpdateVideoCover()
    {
        PauseCover.Visibility = ready && !playing && CoverWhenPaused.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        AnalyseFaces.IsEnabled = ready && Seek.IsEnabled && Video.HasVideo;
        Snapshot.IsEnabled = ready && Video.HasVideo && !savingFrame;
        ExportSpan.Content = loopSpan != null ? "Export span" : "Export video";
        ExportSpan.Visibility = loopSpan != null || (ready && Video.HasVideo && Seek.IsEnabled)
            ? Visibility.Visible : Visibility.Collapsed;
        ZoomSnapshot.Visibility = Snapshot.IsEnabled && !zoomCrop.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SnapshotClick(object sender, RoutedEventArgs e) =>
        await SaveSnapshotAsync(Int32Rect.Empty);

    private async void ZoomSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (!zoomCrop.IsEmpty)
            await SaveSnapshotAsync(zoomCrop);
    }

    private static string FileTimestamp(TimeSpan position) => FormattableString.Invariant(
        $"{(long)position.TotalHours:D2}-{position.Minutes:D2}-{position.Seconds:D2}.{position.Milliseconds:D3}");

    private static string SpanExportFolder(string source, long start, long end) =>
        Path.Combine(AnnotationStore.MediaFolder(source), "exports",
            $"{FileTimestamp(TimeSpan.FromMilliseconds(start))}--{FileTimestamp(TimeSpan.FromMilliseconds(end))}");

    private bool ShowMediaSaveDialog(SaveFileDialog dialog, string source, string folder, Window owner = null)
    {
        string mediaDirectory = Path.GetDirectoryName(source);
        var temporaryFolders = new List<string>();
        for (string path = folder; path != mediaDirectory && !Directory.Exists(path); path = Path.GetDirectoryName(path))
            temporaryFolders.Add(path);

        string selectedDirectory = null;
        try
        {
            try
            {
                Directory.CreateDirectory(folder);
                dialog.InitialDirectory = folder;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                dialog.InitialDirectory = mediaDirectory;
                Status.Text = "Could not create the PocketPlayer folder. Choose another save location.";
            }

            if (dialog.ShowDialog(owner ?? this) != true)
                return false;

            selectedDirectory = Path.GetDirectoryName(dialog.FileName);
            return true;
        }
        finally
        {
            foreach (string path in temporaryFolders)
            {
                if (selectedDirectory != null &&
                    (string.Equals(selectedDirectory, path, StringComparison.OrdinalIgnoreCase) ||
                     selectedDirectory.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;

                try { Directory.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private async Task SaveSnapshotAsync(Int32Rect crop)
    {
        if (!ready || !Video.HasVideo || mediaAnalysis == null || savingFrame)
            return;

        var token = mediaAnalysis.Token;
        string source = mediaPath;
        TimeSpan position = DisplayPosition;
        string timestamp = FileTimestamp(position);
        var dialog = new SaveFileDialog
        {
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = $"frame-{timestamp}{(crop.IsEmpty ? "" : "-crop")}.png"
        };
        string folder = Path.Combine(AnnotationStore.MediaFolder(source), "snapshots");
        if (!ShowMediaSaveDialog(dialog, source, folder) || token.IsCancellationRequested)
            return;

        if (string.Equals(Path.GetFullPath(dialog.FileName), source, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose a different filename from the source video.", "Snapshot");
            return;
        }

        savingFrame = true;
        UpdateVideoCover();
        try
        {
            await Ffmpeg.SaveFrameAsync(source, position, dialog.FileName, token, crop);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The source was replaced or this player closed.
        }
        catch (Exception error) when (error is Win32Exception or IOException or
            UnauthorizedAccessException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
            {
                string message = error switch
                {
                    Win32Exception => "Could not start FFmpeg. Put ffmpeg.exe next to PocketPlayer.exe or on PATH.",
                    OperationCanceledException => "Frame extraction timed out.",
                    _ => error.Message
                };
                MessageBox.Show(this, message, "Snapshot");
            }
        }
        finally
        {
            savingFrame = false;
            if (!token.IsCancellationRequested || ready)
                UpdateVideoCover();
        }
    }

    private void Tick()
    {
        switch (Video.Poll())
        {
            case PlaybackNotice.Ready: MediaReady(); break;
            case PlaybackNotice.Ended: MediaFinished(); break;
            case PlaybackNotice.Error: MediaError(); break;
        }
        Snapshot.IsEnabled = ready && Video.HasVideo && !savingFrame;
        ZoomSnapshot.Visibility = Snapshot.IsEnabled && !zoomCrop.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (ready && Seek.IsEnabled)
        {
            updatingSeek = true;
            if (!scrubbing && !Seek.IsMouseCaptureWithin)
                Seek.Value = DisplayPosition.TotalSeconds;
            updatingSeek = false;
            var position = scrubbing ? TimeSpan.FromSeconds(Seek.Value) : DisplayPosition;
            Time.Text = Format(position);
            DurationTime.Text = Format(Video.NaturalDuration.TimeSpan);
        }

        UpdateFrameReadout();
        bool showFaces = spanFaceBoxes != null ||
            (ShowVideoFaceBoxes.IsChecked == true && videoFaceBoxes.Length > 0);
        // Buffered spans already update boxes as each displayed frame changes.
        if (ready && showFaces && spanFrames == null)
            faceOverlayTimer.Start();
        else if (faceOverlayTimer.IsEnabled)
        {
            faceOverlayTimer.Stop();
            DrawSpanFaces();
        }
        if (compact || !playing || !ready || upscaleCancellation != null || Controls.IsMouseOver || Controls.IsMouseCaptureWithin)
            return;

        if (fullscreen)
        {
            if (fullscreenFadeDelay > TimeSpan.Zero && idle.Elapsed >= fullscreenFadeDelay)
                FadeBar();
        }
        else if (!Controls.IsKeyboardFocusWithin && idle.Elapsed >= TimeSpan.FromSeconds(2))
        {
            Controls.Visibility = Visibility.Hidden;
        }
    }

    private static string Format(TimeSpan time) => time.TotalHours >= 1
        ? FormattableString.Invariant($"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}")
        : FormattableString.Invariant($"{time.Minutes}:{time.Seconds:00}.{time.Milliseconds:000}");

    private void UpdateFrameReadout()
    {
        string spanCount = null;
        if (steppingSpan && loopSpan != null)
        {
            if (spanFrames != null)
                spanCount = $"Span frame {spanFrameIndex + 1:N0} / {spanFrames.Length:N0}";
            else if (frameTimes != null && loopSpan.EndMs is long end)
            {
                int first = FrameAtOrAfter(loopSpan.PositionMs / 1000.0);
                int count = FrameAtOrAfter(Math.Min(MediaDurationSeconds, end / 1000.0)) - first;
                if (count > 0)
                    spanCount = $"Span frame {Math.Clamp(FrameIndex(DisplayPosition.TotalSeconds) - first + 1, 1, count):N0} / {count:N0}";
            }
        }

        bool show = ready && !playing && Video.HasVideo && (useFrameTimestampLookup || spanCount != null);
        FrameReadout.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            return;

        FrameReadout.IsEnabled = spanCount == null && frameTimes == null && !indexingFrames;
        FrameReadout.Content = spanCount ?? (frameTimes != null
            ? $"Frame {Math.Max(0, FrameIndex(DisplayPosition.TotalSeconds)) + 1:N0} / {frameTimes.Length:N0}"
            : indexingFrames ? "Reading frames…" : "Show frame count");
    }

    private int FrameAtOrAfter(double position)
    {
        int index = Array.BinarySearch(frameTimes, position);
        return index < 0 ? ~index : index;
    }

    private int FrameIndex(double position)
    {
        int index = Array.BinarySearch(frameTimes, position + 0.0005);
        return index < 0 ? ~index - 1 : index;
    }

    private async void ReadFrameCount(object sender, RoutedEventArgs e)
    {
        if (ready && !playing && useFrameTimestampLookup && mediaAnalysis != null &&
            frameTimes == null && !indexingFrames)
            await LoadFrameTimesAsync();
        VideoOverlay.Focus();
    }

    private double MediaDurationSeconds =>
        Video.NaturalDuration.HasTimeSpan ? Video.NaturalDuration.TimeSpan.TotalSeconds : 0;

    private void FocusSpanClick(object sender, RoutedEventArgs e)
    {
        HideSeekPreview();
        RefreshTimelineRange();
        VideoOverlay.Focus();
    }

    private void RefreshTimelineRange()
    {
        double start = 0;
        double end = MediaDurationSeconds;
        if (FocusSpan.IsChecked == true && loopSpan?.EndMs is long spanEnd)
        {
            start = loopSpan.PositionMs / 1000.0;
            end = Math.Min(end, spanEnd / 1000.0);
        }

        updatingSeek = true;
        Seek.Minimum = 0;
        Seek.Maximum = Math.Max(0, end);
        Seek.Minimum = Math.Min(start, Seek.Maximum);
        Seek.Value = DisplayPosition.TotalSeconds;
        updatingSeek = false;
        RefreshWaveformRange();
        UpdateWaveformPlayhead();
        RenderAnnotationLane();
    }

    private void RefreshWaveformRange()
    {
        Waveform.Source = fullWaveform;
        double duration = MediaDurationSeconds;
        if (fullWaveform == null || duration <= 0 || FocusSpan.IsChecked != true)
            return;

        int width = fullWaveform.PixelWidth;
        int left = Math.Clamp((int)Math.Floor(width * Seek.Minimum / duration), 0, width - 1);
        int right = Math.Clamp((int)Math.Ceiling(width * Seek.Maximum / duration), left + 1, width);
        Waveform.Source = new CroppedBitmap(fullWaveform,
            new Int32Rect(left, 0, right - left, fullWaveform.PixelHeight));
    }

    private void SeekTimelinePosition(double seconds, bool withinSpan = false)
    {
        if (FocusSpan.IsChecked == true || withinSpan)
        {
            if (spanDecode != null)
                return;
            if (spanFrames != null)
            {
                double offset = seconds * 1000 - loopSpan.PositionMs + (withinSpan ? 0.999 : 0);
                int index = Array.BinarySearch(spanFrameTimes, offset);
                if (index < 0)
                    index = Math.Max(0, ~index - 1);

                spanClockOffset = spanFrameTimes[index];
                spanClock.Reset();
                if (playing)
                    spanClock.Start();
                ShowSpanFrame(index);
                return;
            }

            // The right edge represents the exclusive loop end.
            if (FocusSpan.IsChecked == true)
                seconds = Math.Min(seconds, Math.Max(Seek.Minimum, Seek.Maximum - 0.001));
        }

        Video.Position = TimeSpan.FromSeconds(seconds);
    }

    private void WaveformTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateWaveformPlayhead();

    private void UpdateWaveformPlayhead()
    {
        if (WaveformPlayhead == null || Seek == null)
            return;

        double width = Waveform.ActualWidth;
        double duration = Seek.Maximum - Seek.Minimum;
        bool visible = duration > 0 && width > 0;
        WaveformPlayhead.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            double fraction = Math.Clamp((Seek.Value - Seek.Minimum) / duration, 0, 1);
            WaveformPlayheadOffset.X = Math.Clamp(width * fraction - 1, 0, Math.Max(0, width - 2));
        }
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateWaveformPlayhead();
        if (!ready || !Seek.IsEnabled || updatingSeek)
            return;

        if (scrubbing)
        {
            Time.Text = Format(TimeSpan.FromSeconds(e.NewValue));
            RequestSeekPreview(e.NewValue);
            if (!playing && FocusSpan.IsChecked == true && spanFrames != null)
                SeekTimelinePosition(e.NewValue);
            return;
        }
        CommitTimelineSeek();
    }

    private void CommitTimelineSeek()
    {
        HideSeekPreview();
        if (FocusSpan.IsChecked != true && (spanFrames != null || spanDecode != null))
        {
            StopSpanLoop(destination: TimeSpan.FromSeconds(Seek.Value));
            return;
        }
        SeekTimelinePosition(Seek.Value);
    }

    private void SeekPointerPressed(object sender, MouseButtonEventArgs e)
    {
        if (!ready || !Seek.IsEnabled || !Seek.CaptureMouse())
            return;

        scrubbing = true;
        Seek.Focus();
        Seek.Value = TimelinePointerValue(e);
        RequestSeekPreview(Seek.Value);
        e.Handled = true;
    }

    private void SeekPointerMoved(object sender, MouseEventArgs e)
    {
        if (Seek.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            Seek.Value = TimelinePointerValue(e);
        else if (!scrubbing)
            RequestSeekPreview(TimelinePointerValue(e));
    }

    private void SeekPointerReleased(object sender, MouseButtonEventArgs e)
    {
        if (!Seek.IsMouseCaptured)
            return;

        Seek.Value = TimelinePointerValue(e);
        scrubbing = false;
        Seek.ReleaseMouseCapture();
        if (ready && Seek.IsEnabled)
            CommitTimelineSeek();
        e.Handled = true;
    }

    private void SeekCaptureLost(object sender, MouseEventArgs e)
    {
        if (scrubbing && !Waveform.IsMouseCaptured)
        {
            scrubbing = false;
            HideSeekPreview();
        }
    }

    private double TimelinePointerValue(MouseEventArgs e)
    {
        if (Seek.Template?.FindName("PART_Track", Seek) is not Track track ||
            track.Thumb is not Thumb thumb || track.ActualWidth <= thumb.ActualWidth)
            return Seek.Value;

        double inset = thumb.ActualWidth / 2;
        double fraction = Math.Clamp((e.GetPosition(track).X - inset) / (track.ActualWidth - 2 * inset), 0, 1);
        return Seek.Minimum + fraction * (Seek.Maximum - Seek.Minimum);
    }

    private void WaveformPressed(object sender, MouseButtonEventArgs e)
    {
        if (!ready || !Seek.IsEnabled || Waveform.ActualWidth <= 0 || !Waveform.CaptureMouse())
            return;

        scrubbing = true;
        VideoOverlay.Focus();
        SetWaveformPosition(e.GetPosition(Waveform).X);
        e.Handled = true;
    }

    private void WaveformMoved(object sender, MouseEventArgs e)
    {
        if (Waveform.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            SetWaveformPosition(e.GetPosition(Waveform).X);
    }

    private void WaveformReleased(object sender, MouseButtonEventArgs e)
    {
        if (!Waveform.IsMouseCaptured)
            return;

        SetWaveformPosition(e.GetPosition(Waveform).X);
        Waveform.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void WaveformCaptureLost(object sender, MouseEventArgs e)
    {
        if (!scrubbing)
            return;

        scrubbing = false;
        if (ready && Seek.IsEnabled)
            CommitTimelineSeek();
        else
            HideSeekPreview();
    }

    private void SetWaveformPosition(double x)
    {
        if (Waveform.ActualWidth <= 0)
            return;

        double seconds = Seek.Minimum + Math.Clamp(x / Waveform.ActualWidth, 0, 1) * (Seek.Maximum - Seek.Minimum);
        Seek.Value = seconds;
        RequestSeekPreview(seconds);
    }

    private Point TimelinePoint(double fraction, UIElement relativeTo)
    {
        if (Seek.Template?.FindName("PART_Track", Seek) is Track track &&
            track.Thumb is Thumb thumb && track.ActualWidth > thumb.ActualWidth && thumb.ActualWidth > 0)
        {
            double inset = thumb.ActualWidth / 2;
            return track.TranslatePoint(new Point(inset + fraction * (track.ActualWidth - 2 * inset), 0), relativeTo);
        }

        return Seek.TranslatePoint(new Point(Seek.ActualWidth * fraction, 0), relativeTo);
    }

    private void SeekPointerLeft(object sender, MouseEventArgs e)
    {
        if (!scrubbing)
            HideSeekPreview();
    }

    private void RequestSeekPreview(double seconds)
    {
        if (!ready || !Seek.IsEnabled || !double.IsFinite(seconds))
            return;

        double position = Math.Clamp(seconds, Seek.Minimum, Seek.Maximum);
        if (spanFrames != null && loopSpan != null &&
            position * 1000 >= loopSpan.PositionMs && position * 1000 < spanPlaybackEnd)
        {
            double offset = position * 1000 - loopSpan.PositionMs;
            int index = Array.BinarySearch(spanFrameTimes, offset);
            if (index < 0)
                index = Math.Max(0, ~index - 1);
            CancelSeekPreviewDecode();
            ShowSeekPreview(spanFrames[index], position);
            return;
        }
        if (!Video.HasVideo || previewUnavailable)
            return;

        double step = Seek.Maximum - Seek.Minimum < 10 ? 0.05 : 0.2;
        double limit = Math.Max(Seek.Minimum, Math.Min(Seek.Maximum - 0.001, MediaDurationSeconds - 0.05));
        double sample = Math.Round(Math.Clamp(Math.Round(position / step) * step, Seek.Minimum, limit), 3);
        if (previewFrames.TryGetValue(sample, out var cached))
        {
            CancelSeekPreviewDecode();
            ShowSeekPreview(cached, sample);
            return;
        }
        if (activePreview == sample && previewCancellation?.IsCancellationRequested == false)
        {
            pendingPreview = null;
            return;
        }

        if (SeekPreview.Tag is double shown && !IsNearbyPreview(shown, sample))
            SeekPreview.Visibility = Visibility.Collapsed;
        pendingPreview = sample;
        previewCancellation ??= new CancellationTokenSource();
        if (!previewRunning)
            RunSeekPreview();
    }

    private async void RunSeekPreview()
    {
        previewRunning = true;
        var token = previewCancellation.Token;
        try
        {
            while (pendingPreview != null && !token.IsCancellationRequested)
            {
                await Task.Delay(35, token);
                if (pendingPreview is not double seconds)
                    break;

                pendingPreview = null;
                activePreview = seconds;
                string source = mediaPath;
                byte[] frame = await Task.Run(() => Ffmpeg.ReadPreviewAsync(source, seconds, token), token);
                token.ThrowIfCancellationRequested();

                using var stream = new MemoryStream(frame);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                if (previewFrames.Count >= SeekPreviewCacheCapacity)
                    previewFrames.Remove(previewFrames.Keys.First());
                previewFrames[seconds] = bitmap;
                activePreview = null;
                if (pendingPreview is not double newer || IsNearbyPreview(seconds, newer))
                    ShowSeekPreview(bitmap, seconds);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Win32Exception)
        {
            if (!token.IsCancellationRequested)
            {
                previewUnavailable = true;
                HideSeekPreview();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            OperationCanceledException or FormatException or NotSupportedException)
        {
            if (!token.IsCancellationRequested)
                SeekPreview.Visibility = Visibility.Collapsed;
        }
        finally
        {
            activePreview = null;
            previewRunning = false;
            if (pendingPreview != null && previewCancellation != null)
                RunSeekPreview();
        }
    }

    private void HideSeekPreview()
    {
        CancelSeekPreviewDecode();
        PreviewImage.Source = null;
        SeekPreview.Tag = null;
        SeekPreview.Visibility = Visibility.Collapsed;
    }

    private void CancelSeekPreviewDecode()
    {
        pendingPreview = null;
        previewCancellation?.Cancel();
        previewCancellation?.Dispose();
        previewCancellation = null;
    }

    private void ShowSeekPreview(BitmapSource bitmap, double seconds)
    {
        PreviewImage.Source = bitmap;
        SeekPreview.Tag = seconds;
        PreviewTime.Text = TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff");
        double range = Seek.Maximum - Seek.Minimum;
        double fraction = range > 0 ? Math.Clamp((seconds - Seek.Minimum) / range, 0, 1) : 0;
        var position = Waveform.IsMouseCaptured
            ? Waveform.TranslatePoint(new Point(Waveform.ActualWidth * fraction, 0), PreviewLayer)
            : TimelinePoint(fraction, PreviewLayer);
        Canvas.SetLeft(SeekPreview, Math.Clamp(position.X - 100, 0, Math.Max(0, PreviewLayer.ActualWidth - 200)));
        Canvas.SetTop(SeekPreview, Math.Max(0, position.Y - 144));
        SeekPreview.Visibility = Visibility.Visible;
    }

    private bool IsNearbyPreview(double first, double second)
    {
        double secondsPerPixel = (Seek.Maximum - Seek.Minimum) / Math.Max(1, Seek.ActualWidth);
        return Math.Abs(first - second) <= Math.Max(0.2, 16 * secondsPerPixel);
    }

    private void VolumeWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Volume.IsEnabled || e.Delta == 0)
            return;

        const double deltaPerNotch = 120;
        double change = Volume.SmallChange * e.Delta / deltaPerNotch;
        Volume.SetCurrentValue(Slider.ValueProperty, Math.Clamp(Volume.Value + change, Volume.Minimum, Volume.Maximum));
        e.Handled = true;
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        Video.Volume = e.NewValue;
        if (ready)
            ShowVolumeFeedback(e.NewValue);
    }

    private void SetMuted(bool muted, string reason = null)
    {
        Video.IsMuted = muted;
        UpdateMuteIcon(muted, reason);
        MuteNotice.Text = reason ?? "";
        MuteNotice.Visibility = muted && reason != null ? Visibility.Visible : Visibility.Collapsed;
        if (ready && reason == null)
        {
            if (muted)
                ShowPlaybackFeedback("Muted");
            else
                ShowVolumeFeedback(Volume.Value);
        }
    }

    private void MuteClick(object sender, RoutedEventArgs e) => SetMuted(!Video.IsMuted);

    private async void WaveformClick(object sender, RoutedEventArgs e)
    {
        if (!ready || !Seek.IsEnabled || mediaAnalysis == null)
            return;

        if (Waveform.Source != null)
        {
            bool visible = Waveform.Visibility == Visibility.Visible;
            Waveform.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            UpdateWaveformIcon();
            return;
        }

        var token = mediaAnalysis.Token;
        WaveformButton.IsEnabled = false;
        UpdateWaveformIcon("Analysing waveform…");
        try
        {
            byte[] bytes = await AudioAnalysis.ReadWaveformAsync(mediaPath, Video.NaturalDuration.TimeSpan, token);
            if (token.IsCancellationRequested || !ready)
                return;

            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            fullWaveform = bitmap;
            RefreshWaveformRange();
            Waveform.Visibility = Visibility.Visible;
            UpdateWaveformIcon();
        }
        catch (Exception error) when (error is IOException or Win32Exception or
            UnauthorizedAccessException or OperationCanceledException or FormatException or NotSupportedException)
        {
            if (!token.IsCancellationRequested)
            {
                UpdateWaveformIcon("Waveform unavailable. Check that FFmpeg is installed and the file has audio.");
            }
        }
        finally
        {
            if (!token.IsCancellationRequested && ready)
                WaveformButton.IsEnabled = true;
        }
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Media files|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mp3;*.mkv;*.webm|All files|*.*" };
        if (dialog.ShowDialog(this) == true) Open(dialog.FileName);
    }

    private const int WmDropFiles = 0x0233;
    private const uint QueryFileCount = uint.MaxValue;

    protected override void OnSourceInitialized(EventArgs e)
    {
        TraceStartup("Window source initialising");
        base.OnSourceInitialized(e);
        dropSource = PresentationSource.FromVisual(this) as HwndSource;
        if (dropSource == null)
            return;

        ApplyNativeCaption(dropSource.Handle);
        dropSource.AddHook(HandleShellDrop);
        TraceStartup("Registering Explorer drops");
        DragAcceptFiles(dropSource.Handle, true);
        TraceStartup("Explorer drops registered");
    }

    private void OverlaySourceChanged(object sender, SourceChangedEventArgs e)
    {
        DetachFileDrops(overlayDropSource);
        overlayDropSource = e.NewSource as HwndSource;
        if (overlayDropSource == null || overlayDropSource == dropSource ||
            overlayDropSource.RootVisual == this)
        {
            overlayDropSource = null;
            return;
        }

        overlayDropSource.AddHook(HandleShellDrop);
        DragAcceptFiles(overlayDropSource.Handle, true);
    }

    private void DetachFileDrops(HwndSource source)
    {
        if (source == null || source.IsDisposed)
            return;

        DragAcceptFiles(source.Handle, false);
        source.RemoveHook(HandleShellDrop);
    }

    private IntPtr HandleShellDrop(IntPtr window, int message, IntPtr drop, IntPtr lParam, ref bool handled)
    {
        if (message != WmDropFiles)
            return IntPtr.Zero;

        handled = true;
        string path = null;
        try
        {
            uint count = DragQueryFile(drop, QueryFileCount, null, 0);
            for (uint index = 0; index < count; index++)
            {
                uint length = DragQueryFile(drop, index, null, 0);
                if (length == 0)
                    continue;

                var buffer = new StringBuilder(checked((int)length + 1));
                if (DragQueryFile(drop, index, buffer, (uint)buffer.Capacity) == 0)
                    continue;

                string candidate = buffer.ToString();
                if (File.Exists(candidate))
                {
                    path = candidate;
                    break;
                }
            }
        }
        finally
        {
            DragFinish(drop);
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsLoaded)
                OpenDroppedFile(path);
        }));
        return IntPtr.Zero;
    }

    private void OpenDroppedFile(string path)
    {
        if (closing)
            return;

        if (path == null)
        {
            Status.Text = "Drop a local media file or choose Open.";
            ShowBar();
        }
        else if (string.Equals(Path.GetExtension(path), ".url", StringComparison.OrdinalIgnoreCase))
            OpenLinkShortcut(path);
        else
            Open(path);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void DragAcceptFiles(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder path, uint capacity);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void DragFinish(IntPtr drop);

    private void TogglePlaying()
    {
        if (ready) SetPlaying(!playing);
        ShowBar();
    }

    private void PlayClick(object sender, RoutedEventArgs e) => TogglePlaying();

    private void ResetZoom()
    {
        PictureInput.ReleaseMouseCapture();
        zoomEnabled = false;
        QueueCrop(string.Empty);
        zoomFactor = 1;
        zoomCrop = Int32Rect.Empty;
    }

    private void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (!zoomEnabled || !ready || spanFrames != null || spanDecode != null || PauseCover.IsVisible || e.Delta == 0 ||
            PictureInput.IsMouseCaptured || !Video.TryGetVideoSize(out uint width, out uint height))
            return;

        Rect picture = PictureBounds(width, height);
        Point cursor = e.GetPosition(PictureInput);
        if (picture.IsEmpty || !picture.Contains(cursor))
            return;

        double x = (cursor.X - picture.X) / picture.Width;
        double y = (cursor.Y - picture.Y) / picture.Height;

        e.Handled = true;
        double nextFactor = Math.Clamp(zoomFactor * Math.Pow(1.2, e.Delta / 120.0), 1, 4);
        if (nextFactor == zoomFactor)
            return;

        if (nextFactor == 1)
        {
            QueueCrop(string.Empty);
            zoomFactor = 1;
            zoomCrop = Int32Rect.Empty;
            return;
        }

        // Keep the source pixel under the cursor in place, subject to the frame edges.
        var current = zoomCrop.IsEmpty ? new Int32Rect(0, 0, (int)width, (int)height) : zoomCrop;
        int cropWidth = Math.Max(1, (int)Math.Round(width / nextFactor));
        int cropHeight = Math.Max(1, (int)Math.Round(height / nextFactor));
        ApplyZoomCrop(width, height, cropWidth, cropHeight,
            current.X + x * (current.Width - cropWidth), current.Y + y * (current.Height - cropHeight));
        zoomFactor = nextFactor;
    }

    private void ApplyZoomCrop(uint width, uint height, int cropWidth, int cropHeight, double x, double y)
    {
        int left = Math.Clamp((int)Math.Round(x), 0, (int)width - cropWidth);
        int top = Math.Clamp((int)Math.Round(y), 0, (int)height - cropHeight);
        var crop = new Int32Rect(left, top, cropWidth, cropHeight);
        if (crop.Equals(zoomCrop))
            return;

        // LibVLC 3 interprets the window crop's final values as edge coordinates.
        // Border insets keep the viewport size constant as the crop moves.
        int right = (int)width - left - cropWidth;
        int bottom = (int)height - top - cropHeight;
        QueueCrop(FormattableString.Invariant($"{left}+{top}+{right}+{bottom}"));
        zoomCrop = crop;
    }

    private void QueueCrop(string geometry)
    {
        // Keep the latest requested crop instead of queueing every input event in LibVLC.
        pendingCrop = geometry;
        if (!cropTimer.IsEnabled && pendingCrop != appliedCrop)
            cropTimer.Start();
    }

    private void ApplyPendingCrop()
    {
        cropTimer.Stop();
        if (pendingCrop == appliedCrop)
            return;

        Video.SetCrop(pendingCrop);
        appliedCrop = pendingCrop;
    }

    private Rect PictureBounds(uint width, uint height)
    {
        double scale = Math.Min(PictureInput.ActualWidth / width, PictureInput.ActualHeight / height);
        if (scale <= 0)
            return Rect.Empty;

        double pictureWidth = width * scale;
        double pictureHeight = height * scale;
        return new Rect((PictureInput.ActualWidth - pictureWidth) / 2,
            (PictureInput.ActualHeight - pictureHeight) / 2, pictureWidth, pictureHeight);
    }

    private void PanVideo(object sender, MouseEventArgs e)
    {
        if (!PictureInput.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed ||
            !Video.TryGetVideoSize(out uint width, out uint height))
            return;

        Vector movement = e.GetPosition(PictureInput) - panStart;
        if (!isPanning && Math.Abs(movement.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(movement.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        isPanning = true;
        ApplyZoomCrop(width, height, panStartCrop.Width, panStartCrop.Height,
            panStartCrop.X - movement.X * panStartCrop.Width / panPicture.Width,
            panStartCrop.Y - movement.Y * panStartCrop.Height / panPicture.Height);
    }

    private void FinishPan(object sender, MouseButtonEventArgs e)
    {
        if (!PictureInput.IsMouseCaptured)
            return;

        PictureInput.ReleaseMouseCapture();
        e.Handled = true;
        if (!isPanning)
            TogglePlaying();
    }

    private void VideoClick(object sender, MouseButtonEventArgs e)
    {
        VideoOverlay.Focus();
        if (e.ClickCount == 2) ToggleFullscreen();
        else if (e.ClickCount == 1)
        {
            if (!zoomCrop.IsEmpty && !PauseCover.IsVisible &&
                Video.TryGetVideoSize(out uint width, out uint height))
            {
                panPicture = PictureBounds(width, height);
                panStart = e.GetPosition(PictureInput);
                if (!panPicture.IsEmpty && panPicture.Contains(panStart) && PictureInput.CaptureMouse())
                {
                    panStartCrop = zoomCrop;
                    isPanning = false;
                    e.Handled = true;
                    return;
                }
            }

            TogglePlaying();
        }
    }

    private void FadeBar()
    {
        if (fading || Controls.Visibility != Visibility.Visible)
            return;

        fading = true;
        var animation = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(250)));
        animation.Completed += (_, _) =>
        {
            if (!fading)
                return;

            Controls.Visibility = Visibility.Hidden;
            fading = false;
            Controls.BeginAnimation(OpacityProperty, null);
        };
        Controls.BeginAnimation(OpacityProperty, animation);
    }

    private void ToggleControls()
    {
        if (compact)
            return;

        controlsManuallyHidden = !controlsManuallyHidden;
        if (!controlsManuallyHidden)
        {
            ShowBar();
            return;
        }

        fading = false;
        Controls.BeginAnimation(OpacityProperty, null);
        Controls.Visibility = Visibility.Hidden;
        HideSeekPreview();
        VideoOverlay.Focus();
    }

    private void ShowBar()
    {
        if (controlsManuallyHidden && !compact)
        {
            Controls.Visibility = Visibility.Hidden;
            return;
        }

        idle.Restart();
        fading = false;
        Controls.BeginAnimation(OpacityProperty, null);
        Controls.Visibility = Visibility.Visible;
    }

    private static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    private static (TimeSpan FadeDelay, double StartupVolume, PlayerShortcuts Shortcuts,
        bool UseFrameTimestampLookup, double FallbackFrameRate, string FaceModelPath, string RealEsrganPath) LoadSettings()
    {
        const double defaultFadeSeconds = 3;
        const double defaultVolumePercent = 10;
        const double defaultFrameRate = 30;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            var root = document.RootElement;
            double seconds = ReadNumber(root, "fullscreenFadeDelaySeconds", defaultFadeSeconds, 3600);
            double percent = ReadNumber(root, "startupVolumePercent", defaultVolumePercent, 100);
            bool lookup = root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("useFrameTimestampLookup", out var enabled) || enabled.ValueKind != JsonValueKind.False;
            double frameRate = ReadNumber(root, "fallbackFrameRate", defaultFrameRate, 1000);
            return (TimeSpan.FromSeconds(seconds), percent / 100, PlayerShortcuts.Read(root),
                lookup, frameRate >= 1 ? frameRate : defaultFrameRate, ReadSettingsPath(root, "faceModelPath"),
                ReadSettingsPath(root, RealEsrganPathSetting));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return (TimeSpan.FromSeconds(defaultFadeSeconds), defaultVolumePercent / 100,
                PlayerShortcuts.Read(default), true, defaultFrameRate, null, null);
        }
    }

    private static string ReadSettingsPath(JsonElement root, string name)
    {
        string path = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
        return string.IsNullOrEmpty(path) ? null :
            Path.Combine(AppContext.BaseDirectory, Environment.ExpandEnvironmentVariables(path));
    }

    private static double ReadNumber(JsonElement root, string name, double fallback, double max)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) &&
            number >= 0 && number <= max)
            return number;

        return fallback;
    }

    private void ShowControls(object sender, MouseEventArgs e) => ShowBar();

    private void LeaveVideo(object sender, MouseEventArgs e)
    {
        if (!compact && !fullscreen && playing && ready && upscaleCancellation == null && !Controls.IsKeyboardFocusWithin &&
            !Controls.IsMouseCaptureWithin)
            Controls.Visibility = Visibility.Hidden;
    }

    private void FullscreenClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (compact)
            ToggleCompact();

        if (!fullscreen)
        {
            windowedPlacement = CapturePlacement(this);
            previousState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = previousState;
            ApplyNativeCaption(dropSource?.Handle ?? IntPtr.Zero);
        }
        fullscreen = !fullscreen;
        UpdateFullscreenIcon();
        ShowBar();
    }

    private async void StepFrame(int direction)
    {
        if (!ready || !Video.HasVideo || mediaAnalysis == null || indexingFrames || spanDecode != null)
            return;

        SetPlaying(false);
        var span = loopSpan;
        steppingSpan = span != null;
        double position = DisplayPosition.TotalSeconds;
        double start = span == null ? 0 : span.PositionMs / 1000.0;
        double end = span?.EndMs is long endMs ? Math.Min(MediaDurationSeconds, endMs / 1000.0) : MediaDurationSeconds;
        if (spanFrames != null)
        {
            int nextFrame = spanFrameIndex + direction;
            if (nextFrame >= 0 && nextFrame < spanFrames.Length)
            {
                spanEdgeDirection = 0;
                Status.Text = "";
                spanClockOffset = spanFrameTimes[nextFrame];
                spanClock.Reset();
                ShowSpanFrame(nextFrame);
                return;
            }

            if (!CanPassSpanEdge(direction))
                return;
        }

        var token = mediaAnalysis.Token;
        if (useFrameTimestampLookup && frameTimes == null && !await LoadFrameTimesAsync())
            return;
        if (!ready || playing || token.IsCancellationRequested || !ReferenceEquals(span, loopSpan))
            return;

        double target = position + direction / fallbackFrameRate;
        if (useFrameTimestampLookup)
        {
            int next = Math.Clamp(FrameIndex(position) + direction, 0, frameTimes.Length - 1);
            if (spanFrames != null)
            {
                // Find the first frame outside the span even if the buffer starts or ends between source frames.
                int boundary = FrameAtOrAfter(direction < 0 ? start : end);
                next = Math.Clamp(boundary + (direction < 0 ? -1 : 0), 0, frameTimes.Length - 1);
            }
            target = frameTimes[next];
        }

        if (spanFrames != null)
        {
            if (!useFrameTimestampLookup)
                target = direction < 0 ? Math.Min(target, start - 0.001) : Math.Max(target, end);
            StopSpanLoop(destination: TimeSpan.FromSeconds(Math.Clamp(target, 0, MediaDurationSeconds)));
            return;
        }

        if (span != null && (target < start || target >= end ||
            (direction < 0 && target == position && start == 0) ||
            (direction > 0 && target == position && end == MediaDurationSeconds)))
        {
            if (!CanPassSpanEdge(direction))
                return;

            StopSpanLoop(destination: TimeSpan.FromSeconds(Math.Clamp(target, 0, MediaDurationSeconds)));
            return;
        }

        spanEdgeDirection = 0;
        var destination = TimeSpan.FromSeconds(Math.Clamp(target, 0, MediaDurationSeconds));
        // LibVLC seeks in whole milliseconds. Keep an indexed seek from landing before its frame.
        if (span == null && useFrameTimestampLookup)
            destination = TimeSpan.FromMilliseconds(Math.Ceiling(destination.TotalMilliseconds));
        Video.Position = destination;
        Status.Text = "";
    }

    private bool CanPassSpanEdge(int direction)
    {
        if (spanEdgeDirection == direction)
            return true;

        spanEdgeDirection = direction;
        string edge = direction < 0 ? "start" : "end";
        Status.Text = $"Span {edge}. Press the same key again to step out.";
        return false;
    }

    private async Task<bool> LoadFrameTimesAsync()
    {
        var token = mediaAnalysis.Token;
        indexingFrames = true;
        Status.Text = "Reading frame timestamps...";
        try
        {
            var times = await Ffmpeg.ReadFrameTimesAsync(mediaPath, token);
            if (token.IsCancellationRequested)
                return false;

            frameTimes = times;
            if (ready)
                Status.Text = "";
            return true;
        }
        catch (Exception error) when (error is IOException or Win32Exception or JsonException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested && ready)
                Status.Text = error is Win32Exception ? "Frame counts and frame stepping need ffprobe.exe on PATH or beside PocketPlayer.exe."
                    : error is OperationCanceledException ? "Reading frame timestamps timed out."
                    : "Could not read video frame timestamps.";
            return false;
        }
        finally
        {
            if (!token.IsCancellationRequested)
                indexingFrames = false;
        }
    }

    private void Skip(double seconds)
    {
        if (spanFrames != null || spanDecode != null)
            StopSpanLoop();
        if (ready && Seek.IsEnabled)
        {
            Video.Position = TimeSpan.FromSeconds(Math.Clamp(Video.Position.TotalSeconds + seconds, 0, MediaDurationSeconds));
            ShowPlaybackFeedback(seconds < 0 ? $"Back {-seconds:0.#} s" : $"Forward {seconds:0.#} s");
        }
    }

    private void JumpToSpanStart()
    {
        if (!ready || loopSpan == null || spanDecode != null)
            return;

        SetPlaying(false);
        spanEdgeDirection = 0;
        Status.Text = "";
        if (spanFrames != null)
        {
            spanClockOffset = spanFrameTimes[0];
            spanClock.Reset();
            ShowSpanFrame(0);
        }
        else
            Video.Position = TimeSpan.FromMilliseconds(loopSpan.PositionMs);
    }

    private void JumpToTimestamp()
    {
        if (!ready || !Seek.IsEnabled)
            return;

        var token = mediaAnalysis.Token;
        double duration = MediaDurationSeconds;
        var input = new TextBox { Text = Format(DisplayPosition), Margin = new Thickness(0, 8, 0, 4) };
        var error = new TextBlock { Foreground = Brushes.LightSalmon, TextWrapping = TextWrapping.Wrap };
        var jump = new Button { Content = "Jump", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(jump);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Enter a time such as 01:23.456 or 00:01:23.456." });
        panel.Children.Add(input);
        panel.Children.Add(error);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Jump to timestamp", Owner = this, Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        double seconds = 0;
        ApplyDialogTheme(dialog);
        jump.Click += (_, _) =>
        {
            if (!TryParseTimestamp(input.Text, out seconds) || seconds >= duration)
            {
                error.Text = $"Enter a timestamp from 0:00.000 up to (but before) {Format(TimeSpan.FromSeconds(duration))}.";
                return;
            }

            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        if (dialog.ShowDialog() != true || token.IsCancellationRequested || !ready)
            return;

        JumpToPausedPosition(TimeSpan.FromSeconds(seconds));
    }

    private void JumpToPausedPosition(TimeSpan position, bool alignToFrame = false)
    {
        HideSeekPreview();
        SetPlaying(false);
        spanEdgeDirection = 0;
        bool leaveSpan = loopSpan?.EndMs is long end &&
            (spanDecode != null || position.TotalMilliseconds < loopSpan.PositionMs || position.TotalMilliseconds >= end);
        var seek = alignToFrame && (spanFrames == null || leaveSpan)
            ? TimeSpan.FromMilliseconds(Math.Ceiling(position.TotalMilliseconds)) : position;
        if (leaveSpan)
            StopSpanLoop(destination: seek);
        else
            SeekTimelinePosition(seek.TotalSeconds, withinSpan: loopSpan != null);
        VideoOverlay.Focus();
    }

    private static bool TryParseTimestamp(string text, out double time)
    {
        time = 0;
        string[] parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3 ||
            !decimal.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal seconds) ||
            seconds < 0 || seconds >= 60 ||
            !int.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
            return false;

        int hours = 0;
        if (parts.Length == 3 &&
            (minutes >= 60 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours)))
            return false;

        time = (double)(hours * 3600m + minutes * 60m + seconds);
        return true;
    }

    private void RevealExportClick(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(lastExportPath))
        {
            LastExportUnavailable();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{lastExportPath}\"")
            {
                UseShellExecute = true
            })?.Dispose();
        }
        catch (Win32Exception error)
        {
            Status.Text = $"Could not open Explorer: {error.Message}";
        }
        VideoOverlay.Focus();
    }

    private void LastExportUnavailable()
    {
        lastExportPath = null;
        RevealExport.Visibility = Visibility.Collapsed;
        Status.Text = "The exported file was moved or deleted.";
        VideoOverlay.Focus();
    }

    private void CopyTimestamp()
    {
        if (!ready || !Seek.IsEnabled)
            return;

        string time = Format(DisplayPosition);
        try
        {
            Clipboard.SetText(time);
            Status.Text = $"Copied {time}";
        }
        catch (ExternalException)
        {
            Status.Text = "Could not copy the timestamp. Try again.";
        }
    }

    private void ShowShortcutGuide()
    {
        var active = new (Key Key, string Action)[]
        {
            (shortcuts.PlayPause, "Play or pause"),
            (shortcuts.PreviousFrame, "Previous frame"),
            (shortcuts.NextFrame, "Next frame"),
            (shortcuts.Back, "Back five seconds"),
            (shortcuts.Forward, "Forward five seconds"),
            (shortcuts.SpanStart, "Capture span start"),
            (shortcuts.SpanEnd, "Capture span end"),
            (shortcuts.Marker, "Add marker"),
            (shortcuts.JumpToSpanStart, "Jump to active span start"),
            (shortcuts.Zoom, "Toggle picture zoom"),
            (shortcuts.ToggleControls, "Hide or restore the controls"),
            (shortcuts.Mute, "Toggle mute"),
            (shortcuts.Fullscreen, "Toggle fullscreen"),
            (shortcuts.Exit, shortcuts.ExitClosesPlayer ? "Close PocketPlayer" : "Leave fullscreen")
        };
        string bindings = string.Join(Environment.NewLine, active.Where(binding => binding.Key != Key.None)
            .Select(binding => $"{new KeyConverter().ConvertToString(binding.Key)}   {binding.Action}"));
        string commands = "Ctrl+K   Search commands\nCtrl+M   Toggle compact player\nCtrl+Shift+U   Compare upscale\nCtrl+O   Open media\nCtrl+V   Paste media link\nCtrl+Shift+V   Download queue\nCtrl+G   Jump to timestamp\nCtrl+Shift+C   Copy timestamp\nF1   Shortcut guide";
        MessageBox.Show(this, bindings + Environment.NewLine + Environment.NewLine + commands,
            "Keyboard shortcuts", MessageBoxButton.OK);
        VideoOverlay.Focus();
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (closing)
        {
            e.Handled = true;
            return;
        }

        HandlePlayerToolKey(sender, e);
        if (e.Handled || playlistPanel?.IsKeyboardFocusWithin == true)
            return;

        ShowBar();
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
            OpenClick(this, e);
        else if (e.Key == Key.V && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) ShowDownloadQueue();
        }
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat) PasteVideoLink();
        }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat) JumpToTimestamp();
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) CopyTimestamp();
        }
        else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) ShowShortcutGuide();
        }
        else if (Keyboard.Modifiers != ModifierKeys.None)
            return;
        else if (e.Key == shortcuts.ToggleControls && e.Key != Key.None)
        {
            if (!e.IsRepeat) ToggleControls();
        }
        else if (e.Key != Key.None &&
            (e.Key == shortcuts.SpanStart || e.Key == shortcuts.SpanEnd || e.Key == shortcuts.Marker))
        {
            if (!e.IsRepeat) CaptureAnnotation(e.Key);
        }
        else if (e.Key == shortcuts.PreviousFrame || e.Key == shortcuts.NextFrame)
        {
            if (!e.IsRepeat || loopSpan == null)
                StepFrame(e.Key == shortcuts.PreviousFrame ? -1 : 1);
        }
        else if (e.Key == shortcuts.PlayPause)
        {
            if (!e.IsRepeat) TogglePlaying();
        }
        else if (e.Key == shortcuts.Mute)
        {
            if (!e.IsRepeat && Mute.IsEnabled) SetMuted(!Video.IsMuted);
        }
        else if (e.Key == shortcuts.Back)
            Skip(-5);
        else if (e.Key == shortcuts.Forward)
            Skip(5);
        else if (e.Key == shortcuts.Fullscreen)
        {
            if (!e.IsRepeat) ToggleFullscreen();
        }
        else if (e.Key == shortcuts.JumpToSpanStart && e.Key != Key.None)
        {
            if (!e.IsRepeat) JumpToSpanStart();
        }
        else if (e.Key == shortcuts.Zoom && e.Key != Key.None)
        {
            if (!e.IsRepeat && ready && Video.HasVideo)
            {
                if (zoomEnabled)
                    ResetZoom();
                else
                    zoomEnabled = true;
            }
        }
        else if (e.Key == shortcuts.Exit)
        {
            if (!e.IsRepeat)
            {
                if (shortcuts.ExitClosesPlayer) Close();
                else if (fullscreen) ToggleFullscreen();
            }
        }
        else
            return;

        e.Handled = true;
    }
}

