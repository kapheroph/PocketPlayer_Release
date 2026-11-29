using System;
using System.Windows;

namespace PocketPlayer;

public partial class Player
{
    private void ReadSpanTextClick(object sender, RoutedEventArgs e)
    {
        if (closing || !ready || loopSpan?.EndMs is not long spanEnd)
            return;

        long start = loopSpan.PositionMs;
        long end = Math.Min(spanEnd, (long)Math.Round(MediaDurationSeconds * 1000));
        if (end <= start)
            return;

        long position = Math.Clamp(PlayheadMilliseconds(), start, end - 1);
        SetPlaying(false);
        var dialog = new SpanOcrWindow(mediaPath, start, end, position, mediaAnalysis.Token) { Owner = this };
        ApplyDialogTheme(dialog);
        dialog.ShowDialog();
        if (!closing)
            VideoOverlay.Focus();
    }
}
