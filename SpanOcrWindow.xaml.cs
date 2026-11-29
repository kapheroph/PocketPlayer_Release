using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

public partial class SpanOcrWindow : Window
{
    private readonly string source;
    private readonly long start;
    private readonly long end;
    private readonly long position;
    private readonly CancellationToken mediaToken;
    private readonly BitmapSource stillFrame;
    private readonly TimeSpan stillPosition;
    private CancellationTokenSource scan;
    private bool closed;
    private Rect crop = new(0.50, 0.65, 0.50, 0.35);
    private Point? dragStart;

    private SpanOcrWindow(CancellationToken mediaToken)
    {
        this.mediaToken = mediaToken;
        InitializeComponent();
    }

    internal SpanOcrWindow(string source, long start, long end, long position, CancellationToken mediaToken) : this(mediaToken)
    {
        this.source = source;
        this.start = start;
        this.end = end;
        this.position = position;
        Loaded += LoadFrame;
    }

    internal SpanOcrWindow(BitmapSource frame, TimeSpan position, CancellationToken mediaToken) : this(mediaToken)
    {
        stillFrame = frame;
        stillPosition = position;
        Title = "Read text in frame";
        Frame.Source = frame;
        SetCrop(new Rect(0, 0, 1, 1));
        Scan.IsEnabled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        scan?.Cancel();
        base.OnClosed(e);
    }

    private async void LoadFrame(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadFrame;
        Feedback.Text = "Loading the video frame…";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        scan = request;
        var token = request.Token;
        try
        {
            var preview = await Task.Run(async () =>
            {
                try { return await SpanOcr.PreviewAsync(source, position, end, token); }
                catch (IOException) when (position != start) { return await SpanOcr.PreviewAsync(source, start, end, token); }
            }, token);
            if (closed || token.IsCancellationRequested)
                return;
            Frame.Source = preview;
            UpdateOutline();
            Feedback.Text = "";
            Scan.IsEnabled = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            if (!closed)
                Feedback.Text = error is Win32Exception ? "FFmpeg is needed to load the preview." :
                    "Could not load a video frame for this span.";
        }
        finally
        {
            scan = null;
        }
    }

    private async void ScanClick(object sender, RoutedEventArgs e)
    {
        Feedback.ToolTip = null;
        string language = LanguageCode.Text.Trim().ToLowerInvariant();
        if (!language.Split('+').All(code => code.Length > 0 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
        {
            Feedback.Text = "Enter a language code such as eng or ita.";
            return;
        }

        string engine = SpanOcr.FindEngine();
        if (engine == null)
        {
            Feedback.Text = "Tesseract was not found. See OCR setup in the usage guide.";
            return;
        }

        Scan.IsEnabled = false;
        CancelScan.IsEnabled = true;
        Views.SelectedIndex = 0;
        ResultsTab.IsEnabled = false;
        Results.ItemsSource = null;
        Feedback.Text = "Preparing OCR…";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(mediaToken);
        scan = request;
        var token = request.Token;
        Rect selection = crop;
        var progress = new Progress<(int Current, int Total)>(step =>
        {
            if (!closed && scan == request && !token.IsCancellationRequested)
                Feedback.Text = $"Reading frame {step.Current} of {step.Total}…";
        });

        try
        {
            SpanOcr.Reading[] readings = stillFrame != null
                ? [await Task.Run(() => SpanOcr.ReadFrameAsync(engine, stillFrame, selection, stillPosition, language, token), token)]
                : await Task.Run(() => SpanOcr.ScanAsync(engine, source, start, end, selection, language, progress, token), token);
            if (closed)
                return;
            token.ThrowIfCancellationRequested();
            Results.ItemsSource = readings;
            ResultsTab.IsEnabled = true;
            Views.SelectedItem = ResultsTab;
            int matches = readings.Count(reading => reading.Text.Length > 0);
            Feedback.Text = matches == 0 ? "No text recognized." : stillFrame != null ? "Text found."
                : $"Text found in {matches} of {readings.Length} sampled frames.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!closed)
                Feedback.Text = "Scan cancelled.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            if (!closed)
            {
                Feedback.ToolTip = error.Message;
                Feedback.Text = error is Win32Exception ? "FFmpeg is needed to extract the crops." :
                    error is OperationCanceledException ? "Frame extraction timed out." : error.Message.Split('\n')[0];
            }
        }
        finally
        {
            scan = null;
            if (!closed)
            {
                Scan.IsEnabled = true;
                CancelScan.IsEnabled = false;
            }
        }
    }

    private void CancelScanClick(object sender, RoutedEventArgs e) => scan?.Cancel();

    private void LowerLeftClick(object sender, RoutedEventArgs e) => SetCrop(new Rect(0, 0.65, 0.50, 0.35));
    private void LowerRightClick(object sender, RoutedEventArgs e) => SetCrop(new Rect(0.50, 0.65, 0.50, 0.35));
    private void UpperRightClick(object sender, RoutedEventArgs e) => SetCrop(new Rect(0.50, 0, 0.50, 0.35));

    private void SetCrop(Rect region)
    {
        crop = region;
        UpdateOutline();
    }

    private Rect FrameBounds()
    {
        if (Frame?.Source is not BitmapSource image || Picker.ActualWidth <= 0 || Picker.ActualHeight <= 0)
            return Rect.Empty;
        double scale = Math.Min(Picker.ActualWidth / image.Width, Picker.ActualHeight / image.Height);
        double width = image.Width * scale;
        double height = image.Height * scale;
        return new Rect((Picker.ActualWidth - width) / 2, (Picker.ActualHeight - height) / 2, width, height);
    }

    private void PickerSizeChanged(object sender, SizeChangedEventArgs e) => UpdateOutline();

    private void UpdateOutline(Rect? selection = null)
    {
        Rect frame = FrameBounds();
        if (Outline == null || frame.IsEmpty)
            return;
        Rect region = selection ?? crop;
        Outline.Visibility = Visibility.Visible;
        Canvas.SetLeft(Outline, frame.X + frame.Width * region.X);
        Canvas.SetTop(Outline, frame.Y + frame.Height * region.Y);
        Outline.Width = frame.Width * region.Width;
        Outline.Height = frame.Height * region.Height;
    }

    private void StartSelection(object sender, MouseButtonEventArgs e)
    {
        Rect frame = FrameBounds();
        Point point = e.GetPosition(Picker);
        if (!frame.Contains(point) || !Picker.CaptureMouse())
            return;
        dragStart = Normalize(point, frame);
        UpdateOutline(new Rect(dragStart.Value, dragStart.Value));
    }

    private void MoveSelection(object sender, MouseEventArgs e)
    {
        if (dragStart is Point startPoint)
            UpdateOutline(new Rect(startPoint, Normalize(e.GetPosition(Picker), FrameBounds())));
    }

    private void EndSelection(object sender, MouseButtonEventArgs e)
    {
        if (dragStart is not Point startPoint)
            return;
        Rect frame = FrameBounds();
        var region = new Rect(startPoint, Normalize(e.GetPosition(Picker), frame));
        if (region.Width * frame.Width >= 4 && region.Height * frame.Height >= 4)
            crop = region;
        Picker.ReleaseMouseCapture();
    }

    private void SelectionCaptureLost(object sender, MouseEventArgs e)
    {
        dragStart = null;
        UpdateOutline();
    }

    private static Point Normalize(Point point, Rect frame) => new(
        Math.Clamp((point.X - frame.X) / frame.Width, 0, 1),
        Math.Clamp((point.Y - frame.Y) / frame.Height, 0, 1));
}
