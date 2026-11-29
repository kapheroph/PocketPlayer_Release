using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace PocketPlayer;

public partial class UpscaleCompareWindow : Window
{
    internal sealed record FramePair(BitmapSource Original, BitmapSource Upscale, TimeSpan Position, string TimeLabel);
    internal sealed record SelectedFrame(BitmapSource Image, TimeSpan Position, bool IsUpscale);
    internal Func<TimeSpan, int, Task<FramePair>> ReadStep { get; set; }
    internal Func<SelectedFrame, bool, Task> SaveFrame { get; set; }
    internal Action<SelectedFrame> ReadText { get; set; }
    internal TimeSpan? JumpPosition { get; private set; }

    private const string ControlsHint = "A / D to step. C to switch. Scroll to zoom. Drag to pan.";
    private FramePair frames;
    private bool stepping;
    private bool savingSelection;
    private bool closed;
    private bool showingUpscale;
    private double scale = 1;
    private Point center = new(0.5, 0.5);
    private Point lastPointer;

    public UpscaleCompareWindow() => InitializeComponent();

    internal void ShowFrames(FramePair pair, Rect initialView)
    {
        frames = pair;
        if (!initialView.IsEmpty)
        {
            scale = Math.Clamp(1 / Math.Max(initialView.Width, initialView.Height), 1, 20);
            center = new Point(initialView.X + initialView.Width / 2, initialView.Y + initialView.Height / 2);
        }
        Flip.IsEnabled = Reset.IsEnabled = UseFrame.IsEnabled = true;
        Previous.IsEnabled = Next.IsEnabled = ReadStep != null;
        Message.Text = ControlsHint;
        UpdateFrame();
    }

    internal void SetMessage(string message) => Message.Text = message;

    private void UseFrameClick(object sender, RoutedEventArgs e)
    {
        UseFrame.ContextMenu.PlacementTarget = UseFrame;
        UseFrame.ContextMenu.IsOpen = true;
    }

    private async void SaveFrameClick(object sender, RoutedEventArgs e) => await SaveSelectionAsync(crop: false);

    private async void SaveCropClick(object sender, RoutedEventArgs e) => await SaveSelectionAsync(crop: true);

    private async Task SaveSelectionAsync(bool crop)
    {
        savingSelection = true;
        UseFrame.IsEnabled = false;
        try
        {
            await SaveFrame(SelectFrame(crop), crop);
        }
        finally
        {
            savingSelection = false;
            if (!closed)
                UseFrame.IsEnabled = !stepping;
        }
    }

    private void ReadCropClick(object sender, RoutedEventArgs e) => ReadText(SelectFrame(crop: true));

    private void JumpHereClick(object sender, RoutedEventArgs e)
    {
        JumpPosition = frames.Position;
        Close();
    }

    private SelectedFrame SelectFrame(bool crop)
    {
        var image = showingUpscale ? frames.Upscale : frames.Original;
        if (crop)
        {
            var bounds = new Rect(Canvas.GetLeft(Frame), Canvas.GetTop(Frame), Frame.Width, Frame.Height);
            var visible = Rect.Intersect(bounds, new Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight));
            image = FrameImage.Crop(image, new Rect(
                (visible.X - bounds.X) / bounds.Width, (visible.Y - bounds.Y) / bounds.Height,
                visible.Width / bounds.Width, visible.Height / bounds.Height));
        }
        return new SelectedFrame(image, frames.Position, showingUpscale);
    }

    private void FlipVersion(object sender, RoutedEventArgs e)
    {
        if (frames == null)
            return;

        showingUpscale = !showingUpscale;
        UpdateFrame();
    }

    private async void HandleCompareKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (e.Key == Key.C)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                FlipVersion(sender, e);
        }
        else if (e.Key is Key.A or Key.D)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                await StepAsync(e.Key == Key.A ? -1 : 1);
        }
    }

    private async void PreviousClick(object sender, RoutedEventArgs e) => await StepAsync(-1);

    private async void NextClick(object sender, RoutedEventArgs e) => await StepAsync(1);

    private async Task StepAsync(int direction)
    {
        if (closed || stepping || frames == null || ReadStep == null)
            return;

        stepping = true;
        Previous.IsEnabled = Next.IsEnabled = UseFrame.IsEnabled = false;
        Message.Text = "Reading frames…";
        try
        {
            var next = await ReadStep(frames.Position, direction);
            if (closed)
                return;
            if (next == null)
            {
                Message.Text = direction < 0 ? "At the first comparison frame." : "At the last comparison frame.";
                return;
            }
            frames = next;
            UpdateFrame();
            Message.Text = ControlsHint;
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or
            JsonException or OperationCanceledException)
        {
            if (!closed)
                Message.Text = error switch
                {
                    Win32Exception => "Comparison stepping needs FFmpeg and FFprobe.",
                    OperationCanceledException => "Reading frame timestamps or images timed out.",
                    JsonException => "Could not read the source frame timestamps.",
                    _ => error.Message
                };
        }
        finally
        {
            stepping = false;
            if (!closed)
            {
                Previous.IsEnabled = Next.IsEnabled = true;
                UseFrame.IsEnabled = !savingSelection;
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        base.OnClosed(e);
    }

    private void UpdateFrame()
    {
        Frame.Source = showingUpscale ? frames.Upscale : frames.Original;
        Version.Text = $"{(showingUpscale ? "Upscale" : "Original")} · {frames.TimeLabel}";
        Flip.Content = showingUpscale ? "Show original" : "Show upscale";
        LayoutFrame();
    }

    private void ViewportResized(object sender, SizeChangedEventArgs e) => LayoutFrame();

    private void LayoutFrame()
    {
        if (frames == null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0)
            return;

        double fit = Math.Min(Viewport.ActualWidth / frames.Original.PixelWidth, Viewport.ActualHeight / frames.Original.PixelHeight);
        Frame.Width = frames.Original.PixelWidth * fit * scale;
        Frame.Height = frames.Original.PixelHeight * fit * scale;
        double marginX = Math.Min(0.5, Viewport.ActualWidth / (2 * Frame.Width));
        double marginY = Math.Min(0.5, Viewport.ActualHeight / (2 * Frame.Height));
        center = new Point(Math.Clamp(center.X, marginX, 1 - marginX), Math.Clamp(center.Y, marginY, 1 - marginY));
        Canvas.SetLeft(Frame, Viewport.ActualWidth / 2 - Frame.Width * center.X);
        Canvas.SetTop(Frame, Viewport.ActualHeight / 2 - Frame.Height * center.Y);
    }

    private void ZoomPicture(object sender, MouseWheelEventArgs e)
    {
        if (frames == null || Frame.Width <= 0 || Frame.Height <= 0)
            return;

        double newScale = Math.Clamp(scale * Math.Pow(1.2, e.Delta / 120d), 1, 20);
        double shift = 1 - scale / newScale;
        var pointer = e.GetPosition(Viewport);
        center.X += shift * (pointer.X - Viewport.ActualWidth / 2) / Frame.Width;
        center.Y += shift * (pointer.Y - Viewport.ActualHeight / 2) / Frame.Height;
        scale = newScale;
        LayoutFrame();
        e.Handled = true;
    }

    private void BeginPan(object sender, MouseButtonEventArgs e)
    {
        if (frames != null && scale > 1 && Viewport.CaptureMouse())
            lastPointer = e.GetPosition(Viewport);
    }

    private void PanPicture(object sender, MouseEventArgs e)
    {
        if (!Viewport.IsMouseCaptured)
            return;

        var pointer = e.GetPosition(Viewport);
        center.X -= (pointer.X - lastPointer.X) / Frame.Width;
        center.Y -= (pointer.Y - lastPointer.Y) / Frame.Height;
        lastPointer = pointer;
        LayoutFrame();
    }

    private void EndPan(object sender, MouseButtonEventArgs e) => Viewport.ReleaseMouseCapture();

    private void ResetView(object sender, RoutedEventArgs e)
    {
        scale = 1;
        center = new Point(0.5, 0.5);
        LayoutFrame();
    }
}
