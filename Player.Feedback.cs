using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PocketPlayer;

public partial class Player
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private readonly DispatcherTimer playbackFeedbackTimer = new() { Interval = TimeSpan.FromMilliseconds(850) };

    private static void UseNativeCaption(Window window) =>
        window.SourceInitialized += (_, _) => ApplyNativeCaption(new WindowInteropHelper(window).Handle);

    private static void ApplyNativeCaption(IntPtr window)
    {
        if (window == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || SystemParameters.HighContrast)
            return;

        uint dark = 1;
        uint navy = 0x00231A12;
        uint text = 0x00FAF5F2;
        DwmSetWindowAttribute(window, DwmUseImmersiveDarkMode, ref dark, sizeof(uint));
        DwmSetWindowAttribute(window, DwmCaptionColor, ref navy, sizeof(uint));
        DwmSetWindowAttribute(window, DwmTextColor, ref text, sizeof(uint));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

    private void ShowVolumeFeedback(double level)
    {
        string label = $"Volume {level:0%}";
        if (Video.IsMuted)
            label += " · Muted";
        ShowPlaybackFeedback(label, level);
    }

    private void ShowPlaybackFeedback(string text, double? level = null)
    {
        PlaybackFeedback.BeginAnimation(OpacityProperty, null);
        PlaybackFeedback.Opacity = 1;
        PlaybackFeedbackText.Text = text;
        PlaybackFeedbackVolume.Value = level ?? 0;
        PlaybackFeedbackVolume.Visibility = level.HasValue ? Visibility.Visible : Visibility.Collapsed;
        PlaybackFeedback.Visibility = Visibility.Visible;
        playbackFeedbackTimer.Stop();
        playbackFeedbackTimer.Start();
    }

    private void FadePlaybackFeedback(object sender, EventArgs e)
    {
        playbackFeedbackTimer.Stop();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (!playbackFeedbackTimer.IsEnabled)
                HidePlaybackFeedback();
        };
        PlaybackFeedback.BeginAnimation(OpacityProperty, fade);
    }

    private void HidePlaybackFeedback()
    {
        playbackFeedbackTimer.Stop();
        PlaybackFeedback.Visibility = Visibility.Collapsed;
        PlaybackFeedback.BeginAnimation(OpacityProperty, null);
    }
}
