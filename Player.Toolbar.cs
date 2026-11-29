using System.Windows;
using System.Windows.Media;

namespace PocketPlayer;

public partial class Player
{
    private void InitializeToolbarIcons()
    {
        ToolbarIcons.Set(OpenButton, ToolbarIcons.FolderOpen, "Open file", "Open file (Ctrl+O)");
        ToolbarIcons.Set(PlaylistButton, ToolbarIcons.List, "Playlist", "Playlist (show or hide the folder list)");
        ToolbarIcons.Set(OpenLinkButton, ToolbarIcons.Link, "Open link", "Open link (Ctrl+V to paste a media link)");
        ToolbarIcons.Set(Loop, ToolbarIcons.Repeat, "Loop", "Loop (repeat the current file)");
        ToolbarIcons.Set(Snapshot, ToolbarIcons.Camera, "Snapshot", "Snapshot (save the current frame as a PNG)");
        UpdatePlayIcon();
        UpdateMuteIcon(false);
        UpdateWaveformIcon();
        UpdateFullscreenIcon();
    }

    private void ToolsClick(object sender, RoutedEventArgs e)
    {
        bool show = ToolsButton.IsChecked == true;
        ToolsTray.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToolsButton.ToolTip = show ? "Hide advanced tools" : "Show annotations, exports, and analysis tools";
    }

    private void ApplyDialogTheme(Window dialog)
    {
        UseNativeCaption(dialog);
        dialog.Resources.MergedDictionaries.Add(VideoOverlay.Resources);
        var surface = (Brush)VideoOverlay.Resources["PanelSurface"];
        var foreground = (Brush)VideoOverlay.Resources["ToolbarForeground"];
        var field = (Brush)VideoOverlay.Resources["FieldSurface"];
        dialog.Background = surface;
        dialog.Foreground = foreground;
        dialog.FontFamily = FontFamily;
        dialog.Resources[SystemColors.WindowBrushKey] = field;
        dialog.Resources[SystemColors.WindowTextBrushKey] = foreground;
        dialog.Resources[SystemColors.ControlTextBrushKey] = foreground;
        dialog.Resources[SystemColors.HighlightBrushKey] = Brushes.DarkSlateGray;
        dialog.Resources[SystemColors.HighlightTextBrushKey] = foreground;
        dialog.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Brushes.DarkSlateGray;
        dialog.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = foreground;
    }

    private void UpdatePlayIcon()
    {
        string action = playing ? "Pause" : "Play";
        ToolbarIcons.Set(Play, playing ? ToolbarIcons.Pause : ToolbarIcons.Play, action,
            ToolbarIcons.WithShortcut(action, shortcuts.PlayPause));
        ToolbarIcons.Set(CompactPlay, playing ? ToolbarIcons.Pause : ToolbarIcons.Play, action,
            ToolbarIcons.WithShortcut(action, shortcuts.PlayPause));
    }

    private void UpdateMuteIcon(bool muted, string reason = null)
    {
        string action = muted ? "Unmute" : "Mute";
        string tooltip = ToolbarIcons.WithShortcut(action, shortcuts.Mute);
        ToolbarIcons.Set(Mute, muted ? ToolbarIcons.VolumeX : ToolbarIcons.Volume2, action,
            reason == null ? tooltip : $"{tooltip}\n{reason}");
    }

    private void UpdateWaveformIcon(string tooltip = null)
    {
        bool visible = Waveform.Visibility == Visibility.Visible;
        string action = visible ? "Hide waveform" : "Show waveform";
        ToolbarIcons.Set(WaveformButton, ToolbarIcons.AudioWaveform, action, tooltip);
        WaveformButton.SetResourceReference(ForegroundProperty, visible ? "Accent" : "ToolbarForeground");
    }

    private void UpdateFullscreenIcon()
    {
        string action = fullscreen ? "Exit fullscreen" : "Fullscreen";
        ToolbarIcons.Set(FullscreenButton, fullscreen ? ToolbarIcons.Minimize : ToolbarIcons.Maximize, action,
            ToolbarIcons.WithShortcut(action, shortcuts.Fullscreen));
    }
}
